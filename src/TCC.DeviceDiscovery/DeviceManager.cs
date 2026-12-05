using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TCC.Core.Devices;
using TCC.Protocols.Led;
using TCC.Protocols.Simulation;
using TCC.Usb;

namespace TCC.DeviceDiscovery;

public sealed record DeviceManagerOptions
{
    /// <summary>Adds simulated devices (clearly labelled) for development and demos.</summary>
    public bool SimulatorEnabled { get; init; }
    public LedStyle SimulatedLedStyle { get; init; } = LedStyle.MagicQube;

    /// <summary>Allows the LCD protocol adapters, which are implemented from documentation but not hardware-verified.</summary>
    public bool ExperimentalLcdProtocols { get; init; }

    /// <summary>Returns a user-selected LED model code for a device key, used when the controller cannot identify itself.</summary>
    public Func<string, string?>? ManualLedModel { get; init; }

    /// <summary>With the simulator on, also adds a simulated LCD panel (F5 protocol firmware model).</summary>
    public bool SimulatedLcdEnabled { get; init; }

    /// <summary>"320x320" or "320x240" — the resolutions the simulated F5 firmware reports.</summary>
    public string SimulatedLcdResolution { get; init; } = "320x320";

    /// <summary>JPEG encoder for panels that take JPEG frames (supplied by the display layer).</summary>
    public Protocols.Lcd.ILcdJpegEncoder? JpegEncoder { get; init; }
}

/// <summary>Creates a controllable device for a discovered one. LCD families register factories here.</summary>
public interface IDeviceFactory
{
    bool CanCreate(DiscoveredDevice device, DeviceManagerOptions options);
    IThermalrightDevice Create(DiscoveredDevice device, DeviceManagerOptions options);
}

public enum ManagedDeviceStatus { Detected, Connecting, Connected, Disconnected, Error, Unsupported }

/// <summary>A device tracked by the manager (present or recently present).</summary>
public sealed class ManagedDevice
{
    internal ManagedDevice(string key) => Key = key;

    public string Key { get; }
    public DiscoveredDevice? Discovery { get; internal set; }
    public IThermalrightDevice? Device { get; internal set; }
    public bool IsSimulated { get; internal init; }
    public bool IsPresent { get; internal set; }
    public ManagedDeviceStatus Status { get; internal set; }
    public string StatusText { get; internal set; } = "";
    public string? Error { get; internal set; }
    public DateTimeOffset LastChange { get; internal set; } = DateTimeOffset.Now;
    internal int Failures;
    internal DateTimeOffset NextRetry;

    public DeviceFamily Family => Device?.Identity.Family ?? Discovery?.Family ?? DeviceFamily.Unknown;
    public string DisplayName => Device?.Identity.Describe() ?? Discovery?.DisplayName ?? Key;
    public ILedDevice? Led => Device as ILedDevice;
    public ILcdDevice? Lcd => Device as ILcdDevice;
}

/// <summary>
/// Owns the lifecycle of every Thermalright device: discovery, connection, hot-plug, reconnection with back-off,
/// sleep/resume and shutdown. Exactly one <see cref="IThermalrightDevice"/> instance exists per physical device, and
/// each device serializes its own I/O, so no two components can ever send conflicting commands.
/// </summary>
public sealed class DeviceManager : IAsyncDisposable
{
    private readonly IDeviceScanner _scanner;
    private readonly ILedProbeCache _probeCache;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _log;
    private readonly List<IDeviceFactory> _factories = [];
    private readonly Dictionary<string, ManagedDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _reconcile = new(1, 1);
    private readonly InMemoryLedProbeCache _simCache = new();
    private DeviceChangeWatcher? _watcher;
    private Timer? _retryTimer;
    private CancellationTokenSource? _debounce;
    private bool _suspended;
    private bool _disposed;

    public DeviceManager(IDeviceScanner scanner, ILedProbeCache probeCache, ILoggerFactory? loggers = null)
    {
        _scanner = scanner;
        _probeCache = probeCache;
        _loggers = loggers ?? NullLoggerFactory.Instance;
        _log = _loggers.CreateLogger<DeviceManager>();
        _factories.Add(new HidLedDeviceFactory(this));
        _factories.Add(new LcdDeviceFactory(this));
    }

    public DeviceManagerOptions Options { get; private set; } = new();

    public IReadOnlyList<ManagedDevice> Devices
    {
        get { lock (_devices) return _devices.Values.OrderBy(d => d.IsSimulated).ThenBy(d => d.Key, StringComparer.Ordinal).ToList(); }
    }

    /// <summary>Raised (on a background thread) whenever the device list or any device status changes.</summary>
    public event Action? DevicesChanged;

    /// <summary>Raised when a device becomes connected (initially, after hot-plug or after resume).</summary>
    public event Action<ManagedDevice>? DeviceConnected;

    public IReadOnlyList<string> ConflictingSoftware { get; private set; } = [];

    public void RegisterFactory(IDeviceFactory factory) => _factories.Insert(0, factory);

    public async Task StartAsync(DeviceManagerOptions options, CancellationToken ct = default)
    {
        Options = options;
        _watcher = new DeviceChangeWatcher();
        _watcher.Changed += (_, _) => ScheduleRescan();
        _retryTimer = new Timer(_ => _ = RetryAsync(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
        await RescanAsync(readDescriptors: true, ct).ConfigureAwait(false);
    }

    public async Task ApplyOptionsAsync(DeviceManagerOptions options)
    {
        var simChanged = options.SimulatorEnabled != Options.SimulatorEnabled || options.SimulatedLedStyle != Options.SimulatedLedStyle
                         || options.SimulatedLcdEnabled != Options.SimulatedLcdEnabled || options.SimulatedLcdResolution != Options.SimulatedLcdResolution;
        var lcdChanged = options.ExperimentalLcdProtocols != Options.ExperimentalLcdProtocols;
        Options = options;
        if (simChanged) await RemoveSimulatedAsync().ConfigureAwait(false);
        if (lcdChanged)
        {
            foreach (var d in Devices.Where(d => d.Discovery?.Catalog?.IsLcd == true && d.Device is not null))
                await DropDeviceAsync(d).ConfigureAwait(false);
        }
        await RescanAsync().ConfigureAwait(false);
    }

    private void ScheduleRescan()
    {
        if (_disposed) return;
        // Debounce bursts of arrival/removal notifications (one USB device produces several).
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _debounce, cts)?.Cancel();
        _ = Task.Delay(600, cts.Token).ContinueWith(t => { if (!t.IsCanceled) _ = RescanAsync(); }, TaskScheduler.Default);
    }

    /// <summary>Re-enumerates hardware and reconciles the tracked device list.</summary>
    public async Task RescanAsync(bool readDescriptors = false, CancellationToken ct = default)
    {
        if (_disposed || _suspended) return;
        await _reconcile.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ConflictingSoftware = HardwareReport.FindConflictingSoftware();
            var found = await Task.Run(() => _scanner.Scan(new ScanOptions { ReadDescriptors = readDescriptors }), ct).ConfigureAwait(false);
            var foundKeys = new HashSet<string>(found.Select(f => f.Key), StringComparer.OrdinalIgnoreCase);

            // Devices that disappeared.
            foreach (var gone in Devices.Where(d => !d.IsSimulated && d.IsPresent && !foundKeys.Contains(d.Key)))
            {
                _log.LogInformation("Device {Key} removed", gone.Key);
                gone.IsPresent = false;
                if (gone.Device is not null) await gone.Device.DisconnectAsync().ConfigureAwait(false);
                SetStatus(gone, ManagedDeviceStatus.Disconnected, "Unplugged");
            }

            // New or returning devices.
            foreach (var d in found)
            {
                ManagedDevice md;
                lock (_devices)
                {
                    if (!_devices.TryGetValue(d.Key, out md!)) _devices[d.Key] = md = new ManagedDevice(d.Key);
                }
                // Keep richer descriptor info from an earlier full scan.
                md.Discovery = d.Descriptors is null && md.Discovery?.Descriptors is not null
                    ? d with { Descriptors = md.Discovery.Descriptors, DescriptorError = md.Discovery.DescriptorError }
                    : d;
                var returning = !md.IsPresent;
                md.IsPresent = true;
                if (returning) { md.Failures = 0; md.NextRetry = DateTimeOffset.MinValue; }
                await EnsureConnectedAsync(md, ct).ConfigureAwait(false);
            }

            if (Options.SimulatorEnabled) await EnsureSimulatedAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Device rescan failed");
        }
        finally
        {
            _reconcile.Release();
            RaiseChanged();
        }
    }

    private async Task EnsureConnectedAsync(ManagedDevice md, CancellationToken ct)
    {
        var d = md.Discovery!;
        if (md.Device is { State: DeviceConnectionState.Connected }) return;

        if (md.Device is null)
        {
            var factory = _factories.FirstOrDefault(f => f.CanCreate(d, Options));
            if (factory is null)
            {
                SetStatus(md, ManagedDeviceStatus.Unsupported, UnsupportedReason(d));
                return;
            }
            md.Device = factory.Create(d, Options);
            md.Device.StateChanged += (_, state) => OnDeviceStateChanged(md, state);
        }

        if (DateTimeOffset.Now < md.NextRetry) return;
        SetStatus(md, ManagedDeviceStatus.Connecting, "Connecting…");
        try
        {
            await md.Device.ConnectAsync(ct).ConfigureAwait(false);
            md.Failures = 0;
            md.Error = null;
            SetStatus(md, ManagedDeviceStatus.Connected, ConnectedText(md));
            DeviceConnected?.Invoke(md);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            md.Failures++;
            md.Error = ex.Message;
            // Back-off: 3 s, 6 s, 12 s … capped at 60 s. Identification failures need user action: don't hammer.
            var delay = ex is LedIdentificationException ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(Math.Min(60, 3 * Math.Pow(2, md.Failures - 1)));
            md.NextRetry = DateTimeOffset.Now + delay;
            SetStatus(md, ManagedDeviceStatus.Error, ex.Message);
        }
    }

    private static string ConnectedText(ManagedDevice md) => md.Device switch
    {
        HidLedDevice { Layout: { } l } => l.FromCache
            ? $"Connected — {l.DisplayName}, {l.LedCount} LEDs (identity from cache)"
            : $"Connected — {l.DisplayName}, {l.LedCount} LEDs",
        ILcdDevice lcd => $"Connected — {lcd.Width}×{lcd.Height} LCD",
        _ => "Connected",
    };

    private string UnsupportedReason(DiscoveredDevice d)
    {
        if (d.Catalog is null) return "Unknown product — not controlled. No commands are sent.";
        if (d.Catalog.Support == SupportLevel.NotImplemented) return $"{d.Catalog.Family} protocol is not implemented.";
        if (d.Catalog.IsLcd && !Options.ExperimentalLcdProtocols)
            return "LCD detected. Its protocol is implemented from documentation but unverified — enable experimental LCD support in Settings to use it.";
        if (!d.DriverSuitable) return d.DriverNote;
        return d.Confidence < DetectionConfidence.High ? d.ConfidenceReason : "No driver for this device in this build.";
    }

    private void OnDeviceStateChanged(ManagedDevice md, DeviceConnectionState state)
    {
        switch (state)
        {
            case DeviceConnectionState.Disconnected when md.Status == ManagedDeviceStatus.Connected:
                md.Error = md.Device?.LastError;
                SetStatus(md, ManagedDeviceStatus.Disconnected, md.IsPresent ? "Connection lost — reconnecting…" : "Unplugged");
                md.NextRetry = DateTimeOffset.Now + TimeSpan.FromSeconds(2);
                RaiseChanged();
                break;
            case DeviceConnectionState.Faulted:
                md.Error = md.Device?.LastError;
                SetStatus(md, ManagedDeviceStatus.Error, md.Error ?? "Device error");
                md.NextRetry = DateTimeOffset.Now + TimeSpan.FromSeconds(3);
                RaiseChanged();
                break;
        }
    }

    private async Task RetryAsync()
    {
        if (_disposed || _suspended) return;
        var due = Devices.Where(d => d.IsPresent && !d.IsSimulated && d.Device is not null
                                     && d.Device.State != DeviceConnectionState.Connected && d.Device.State != DeviceConnectionState.Connecting
                                     && DateTimeOffset.Now >= d.NextRetry).ToList();
        if (due.Count == 0) return;
        if (!await _reconcile.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            foreach (var md in due) await EnsureConnectedAsync(md, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _reconcile.Release();
            RaiseChanged();
        }
    }

    // ── Simulator ───────────────────────────────────────────────────────────

    private async Task EnsureSimulatedAsync(CancellationToken ct)
    {
        await EnsureSimulatedLedAsync(ct).ConfigureAwait(false);
        if (Options.SimulatedLcdEnabled) await EnsureSimulatedLcdAsync(ct).ConfigureAwait(false);
    }

    private async Task EnsureSimulatedLcdAsync(CancellationToken ct)
    {
        const string key = "SIM-LCD";
        ManagedDevice md;
        lock (_devices)
        {
            if (_devices.ContainsKey(key)) return;
            _devices[key] = md = new ManagedDevice(key) { IsSimulated = true };
        }
        md.IsPresent = true;
        // The F5 firmware model reports identity 0x65 for 320x320 and 0x36 for 320x240.
        var firmware = new SimulatedF5LcdFirmware(Options.SimulatedLcdResolution == "320x240" ? (byte)0x36 : (byte)0x65);
        var identity = new DeviceIdentity(key, new UsbId(0x0416, 0x5406), DeviceFamily.HidLcdType3, "Simulated LCD panel", null, null, "simulator", true);
        var device = new Protocols.Lcd.F5LcdDevice(identity, firmware.Reopen,
            new Protocols.Lcd.LcdDeviceOptions { UseProtocolDelays = false, JpegEncoder = Options.JpegEncoder },
            _loggers.CreateLogger<Protocols.Lcd.F5LcdDevice>());
        md.Device = device;
        device.StateChanged += (_, s) => OnDeviceStateChanged(md, s);
        try
        {
            await device.ConnectAsync(ct).ConfigureAwait(false);
            SetStatus(md, ManagedDeviceStatus.Connected, $"Simulated — {device.Width}×{device.Height} LCD");
            DeviceConnected?.Invoke(md);
        }
        catch (Exception ex)
        {
            SetStatus(md, ManagedDeviceStatus.Error, ex.Message);
        }
    }

    private async Task EnsureSimulatedLedAsync(CancellationToken ct)
    {
        const string key = "SIM-LED";
        ManagedDevice md;
        lock (_devices)
        {
            if (_devices.ContainsKey(key)) return;
            _devices[key] = md = new ManagedDevice(key) { IsSimulated = true };
        }
        md.IsPresent = true;
        var firmware = SimulatedLedFirmware.ForStyle(Options.SimulatedLedStyle);
        var identity = new DeviceIdentity(key, new UsbId(0x0416, 0x8001), DeviceFamily.HidLed, "Simulated LED controller", null, null, "simulator", true);
        var device = new HidLedDevice(identity, firmware.Reopen, _simCache, $"sim-{Options.SimulatedLedStyle}",
            logger: _loggers.CreateLogger<HidLedDevice>());
        md.Device = device;
        device.StateChanged += (_, s) => OnDeviceStateChanged(md, s);
        try
        {
            await device.ConnectAsync(ct).ConfigureAwait(false);
            SetStatus(md, ManagedDeviceStatus.Connected, $"Simulated — {device.Layout!.DisplayName}, {device.Layout.LedCount} LEDs");
            DeviceConnected?.Invoke(md);
        }
        catch (Exception ex)
        {
            SetStatus(md, ManagedDeviceStatus.Error, ex.Message);
        }
    }

    private async Task RemoveSimulatedAsync()
    {
        foreach (var md in Devices.Where(d => d.IsSimulated))
        {
            if (md.Device is not null) await md.Device.DisposeAsync().ConfigureAwait(false);
            lock (_devices) _devices.Remove(md.Key);
        }
        RaiseChanged();
    }

    private async Task DropDeviceAsync(ManagedDevice md)
    {
        if (md.Device is not null) await md.Device.DisposeAsync().ConfigureAwait(false);
        md.Device = null;
    }

    /// <summary>User-requested reconnect: closes the device, clears its back-off and connects again.</summary>
    public async Task ReconnectAsync(string key)
    {
        ManagedDevice? md;
        lock (_devices) _devices.TryGetValue(key, out md);
        if (md is null) return;
        await _reconcile.WaitAsync().ConfigureAwait(false);
        try
        {
            if (md.IsSimulated)
            {
                if (md.Device is not null) await md.Device.DisposeAsync().ConfigureAwait(false);
                lock (_devices) _devices.Remove(md.Key);
            }
            else
            {
                await DropDeviceAsync(md).ConfigureAwait(false);
                md.Failures = 0;
                md.NextRetry = DateTimeOffset.MinValue;
                SetStatus(md, ManagedDeviceStatus.Detected, "Reconnecting…");
            }
        }
        finally
        {
            _reconcile.Release();
        }
        RaiseChanged();
        await RescanAsync().ConfigureAwait(false);
    }

    // ── Power ───────────────────────────────────────────────────────────────

    /// <summary>Called before system sleep: stops device I/O so no transfer is in flight while USB powers down.</summary>
    public async Task OnSuspendAsync()
    {
        _suspended = true;
        foreach (var md in Devices.Where(d => d.Device is not null && !d.IsSimulated))
        {
            try { await md.Device!.DisconnectAsync().ConfigureAwait(false); } catch { /* best effort */ }
            SetStatus(md, ManagedDeviceStatus.Disconnected, "System sleeping");
        }
        RaiseChanged();
    }

    /// <summary>Called after resume: USB may have re-enumerated, so rescan and reconnect everything.</summary>
    public async Task OnResumeAsync()
    {
        _suspended = false;
        foreach (var md in Devices) { md.Failures = 0; md.NextRetry = DateTimeOffset.MinValue; }
        await Task.Delay(1500).ConfigureAwait(false); // give USB enumeration a moment
        await RescanAsync().ConfigureAwait(false);
    }

    private void SetStatus(ManagedDevice md, ManagedDeviceStatus status, string text)
    {
        md.Status = status;
        md.StatusText = text;
        md.LastChange = DateTimeOffset.Now;
    }

    private void RaiseChanged()
    {
        try { DevicesChanged?.Invoke(); } catch (Exception ex) { _log.LogDebug(ex, "DevicesChanged handler threw"); }
    }

    /// <summary>Releases every device cleanly: pending frames are dropped, handles closed.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _watcher?.Dispose();
        if (_retryTimer is not null) await _retryTimer.DisposeAsync().ConfigureAwait(false);
        await _reconcile.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        foreach (var md in Devices)
        {
            try
            {
                if (md.Device is not null) await md.Device.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch (Exception ex) { _log.LogDebug(ex, "Device {Key} dispose failed", md.Key); }
        }
        lock (_devices) _devices.Clear();
    }

    /// <summary>
    /// Pixel LCD families. Only used when the user enabled experimental LCD support, the device was detected with High
    /// confidence (known id + suitable driver) and its family is implemented.
    /// </summary>
    private sealed class LcdDeviceFactory(DeviceManager owner) : IDeviceFactory
    {
        public bool CanCreate(DiscoveredDevice d, DeviceManagerOptions o) =>
            o.ExperimentalLcdProtocols && d.Catalog is { IsLcd: true, Support: not SupportLevel.NotImplemented }
            && d.Confidence >= DetectionConfidence.High && d.DriverSuitable
            && d.Family is DeviceFamily.ScsiLcd or DeviceFamily.HidLcdType2 or DeviceFamily.HidLcdType3 or DeviceFamily.LyBulkLcd;

        public IThermalrightDevice Create(DiscoveredDevice d, DeviceManagerOptions o)
        {
            var identity = new DeviceIdentity(d.Key, d.UsbId, d.Family, d.DisplayName, null, d.Descriptors?.SerialNumber, d.Location, false);
            var options = new Protocols.Lcd.LcdDeviceOptions { JpegEncoder = o.JpegEncoder };
            var loggers = owner._loggers;
            string FirstPath(IReadOnlyList<string> paths, string what) =>
                paths.FirstOrDefault() ?? throw new IOException($"No {what} interface found for {d.UsbId}.");
            return d.Family switch
            {
                DeviceFamily.ScsiLcd => new Protocols.Lcd.ScsiLcdDevice(identity,
                    () => ScsiPassThroughTransport.Open(FirstPath(ScsiPassThroughTransport.FindDiskPaths(d.UsbId), "disk")), options,
                    loggers.CreateLogger<Protocols.Lcd.ScsiLcdDevice>()),
                DeviceFamily.HidLcdType2 when d.ControlCollection is { } hid => new Protocols.Lcd.HidType2LcdDevice(identity,
                    () => new Protocols.Lcd.HidReportBulkAdapter(WinHidTransport.Open(hid.DevicePath)), options,
                    loggers.CreateLogger<Protocols.Lcd.HidType2LcdDevice>()),
                DeviceFamily.HidLcdType2 => new Protocols.Lcd.HidType2LcdDevice(identity,
                    () => WinUsbTransport.Open(FirstPath(WinUsbTransport.FindDevicePaths(d.UsbId), "WinUSB")), options,
                    loggers.CreateLogger<Protocols.Lcd.HidType2LcdDevice>()),
                DeviceFamily.HidLcdType3 => new Protocols.Lcd.F5LcdDevice(identity,
                    () => WinUsbTransport.Open(FirstPath(WinUsbTransport.FindDevicePaths(d.UsbId), "WinUSB")), options,
                    loggers.CreateLogger<Protocols.Lcd.F5LcdDevice>()),
                DeviceFamily.LyBulkLcd => new Protocols.Lcd.LyLcdDevice(identity,
                    () => WinUsbTransport.Open(FirstPath(WinUsbTransport.FindDevicePaths(d.UsbId), "WinUSB")), options,
                    loggers.CreateLogger<Protocols.Lcd.LyLcdDevice>()),
                _ => throw new NotSupportedException($"{d.Family} is not supported."),
            };
        }
    }

    private sealed class HidLedDeviceFactory(DeviceManager owner) : IDeviceFactory
    {
        public bool CanCreate(DiscoveredDevice d, DeviceManagerOptions o) =>
            d.Family == DeviceFamily.HidLed && d.MayHandshake && d.ControlCollection is not null;

        public IThermalrightDevice Create(DiscoveredDevice d, DeviceManagerOptions o)
        {
            var path = d.ControlCollection!.DevicePath;
            var manualCode = o.ManualLedModel?.Invoke(d.Key);
            var manual = manualCode is null ? null : LedModelRegistry.ResolveModelCode(manualCode);
            var identity = new DeviceIdentity(d.Key, d.UsbId, d.Family, d.DisplayName, null, d.Descriptors?.SerialNumber, d.Location, false);
            return new HidLedDevice(identity, () => WinHidTransport.Open(path), owner._probeCache, d.ProbeCacheKey,
                new HidLedDeviceOptions { ManualModel = manual }, owner._loggers.CreateLogger<HidLedDevice>());
        }
    }
}
