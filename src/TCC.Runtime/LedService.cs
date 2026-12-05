using Microsoft.Extensions.Logging;
using TCC.Core.Devices;
using TCC.Core.Sensors;
using TCC.DeviceDiscovery;
using TCC.Lighting;
using TCC.Lighting.Segments;
using TCC.Protocols.Led;

namespace TCC.Runtime;

/// <summary>One LED device (or the layout preview of one) and its effect controller.</summary>
public sealed class LedDeviceSession
{
    internal LedDeviceSession(string key, string name, SegmentLayout layout, LedController controller, bool simulated)
    {
        Key = key;
        Name = name;
        Layout = layout;
        Controller = controller;
        IsSimulated = simulated;
    }

    public string Key { get; }
    public string Name { get; internal set; }
    public SegmentLayout Layout { get; }
    public LedController Controller { get; }
    public bool IsSimulated { get; }
    public bool IsConnected => Controller.Device is { State: DeviceConnectionState.Connected };
    public LedDeviceLayout? DeviceLayout => Controller.Device?.Layout;
}

/// <summary>
/// Runs an <see cref="LedController"/> for every identified LED device. Controllers survive reconnects: when the
/// device returns, the same controller (and settings) resumes. Lighting output can be suspended globally
/// ("lights off" automation, system sleep).
/// </summary>
public sealed class LedService : IAsyncDisposable
{
    private readonly DeviceManager _devices;
    private readonly IHardwareMonitor _monitor;
    private readonly SettingsService _settings;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _log;
    private readonly Dictionary<string, LedDeviceSession> _sessions = new();
    private readonly object _gate = new();
    private bool _lightsOff;
    private bool _suspended;

    public LedService(DeviceManager devices, IHardwareMonitor monitor, SettingsService settings, ILoggerFactory loggers)
    {
        _devices = devices;
        _monitor = monitor;
        _settings = settings;
        _loggers = loggers;
        _log = loggers.CreateLogger<LedService>();
    }

    public event Action? SessionsChanged;
    public event Action<string, LedFrame>? FrameRendered;

    public IReadOnlyList<LedDeviceSession> Sessions
    {
        get { lock (_gate) return _sessions.Values.ToList(); }
    }

    public bool LightsOff => _lightsOff;

    public void Start()
    {
        _devices.DevicesChanged += Sync;
        _devices.DeviceConnected += OnDeviceConnected;
        Sync();
    }

    /// <summary>Reconciles sessions with the device manager's current device list.</summary>
    public void Sync()
    {
        var changed = false;
        lock (_gate)
        {
            foreach (var managed in _devices.Devices)
            {
                if (managed.Led is not { Layout: { } devLayout } led) continue;
                if (!_sessions.TryGetValue(managed.Key, out var session))
                {
                    var layout = SegmentLayouts.For((LedStyle)devLayout.StyleId, devLayout.StyleSub);
                    var settings = _settings.Read(s => s.LedFor(managed.Key).Clone());
                    var controller = new LedController(layout, _monitor, Effective(settings), _loggers.CreateLogger<LedController>());
                    controller.FrameRendered += f => FrameRendered?.Invoke(managed.Key, f);
                    session = new LedDeviceSession(managed.Key, managed.DisplayName, layout, controller, managed.IsSimulated);
                    _sessions[managed.Key] = session;
                    controller.Paused = _suspended;
                    controller.Start();
                    _log.LogInformation("LED session started for {Device} ({Model}, {Leds} LEDs)", managed.DisplayName, devLayout.ModelCode, devLayout.LedCount);
                    changed = true;
                }
                if (!ReferenceEquals(session.Controller.Device, led))
                {
                    session.Controller.Device = led;
                    session.Controller.Invalidate();
                    changed = true;
                }
                session.Name = managed.DisplayName;
            }

            // Sessions whose device is gone keep their controller (preview keeps working) but stop sending.
            foreach (var session in _sessions.Values)
            {
                var managed = _devices.Devices.FirstOrDefault(d => d.Key == session.Key);
                if (managed?.Led is null && session.Controller.Device is not null)
                {
                    session.Controller.Device = null;
                    changed = true;
                }
            }

            // Simulated sessions are removed entirely when the simulator is switched off.
            foreach (var key in _sessions.Where(kv => kv.Value.IsSimulated && _devices.Devices.All(d => d.Key != kv.Key)).Select(kv => kv.Key).ToList())
            {
                _ = _sessions[key].Controller.DisposeAsync().AsTask();
                _sessions.Remove(key);
                changed = true;
            }
        }
        if (changed) SessionsChanged?.Invoke();
    }

    private LedDeviceSettings Effective(LedDeviceSettings settings)
    {
        if (!_lightsOff) return settings;
        var off = settings.Clone();
        off.Enabled = false;
        return off;
    }

    /// <summary>Saves and applies new settings for a device.</summary>
    public void Apply(string key, LedDeviceSettings settings)
    {
        var copy = settings.Clone();
        copy.Normalize();
        _settings.Update("led", s => s.Led[key] = copy);
        LedDeviceSession? session;
        lock (_gate) _sessions.TryGetValue(key, out session);
        session?.Controller.UpdateSettings(Effective(copy));
    }

    /// <summary>Re-applies stored settings to every session (after a profile switch).</summary>
    public void ReloadAll()
    {
        foreach (var session in Sessions)
            session.Controller.UpdateSettings(Effective(_settings.Read(s => s.LedFor(session.Key).Clone())));
    }

    public void SetLightsOff(bool off)
    {
        if (_lightsOff == off) return;
        _lightsOff = off;
        ReloadAll();
        _log.LogInformation("LED output {State}", off ? "turned off by automation" : "restored");
    }

    public void Identify(string key)
    {
        LedDeviceSession? session;
        lock (_gate) _sessions.TryGetValue(key, out session);
        session?.Controller.ShowOverride(Core.Color.Rgb.White, TimeSpan.FromSeconds(2));
    }

    public void Suspend()
    {
        _suspended = true;
        foreach (var s in Sessions) s.Controller.Paused = true;
    }

    public void Resume()
    {
        _suspended = false;
        foreach (var s in Sessions)
        {
            s.Controller.Paused = false;
            s.Controller.Invalidate();
        }
    }

    private void OnDeviceConnected(ManagedDevice _) => Sync();

    public async ValueTask DisposeAsync()
    {
        _devices.DevicesChanged -= Sync;
        _devices.DeviceConnected -= OnDeviceConnected;
        foreach (var s in Sessions) await s.Controller.DisposeAsync().ConfigureAwait(false);
        lock (_gate) _sessions.Clear();
    }
}
