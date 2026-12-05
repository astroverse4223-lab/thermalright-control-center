using Microsoft.Extensions.Logging;
using TCC.Core;
using TCC.Core.Sensors;
using TCC.DeviceDiscovery;
using TCC.FanControl;
using TCC.HardwareMonitoring;
using TCC.Infrastructure;
using TCC.LcdStudio;
using TCC.Profiles;
using TCC.Protocols.Led;

namespace TCC.Runtime;

/// <summary>
/// Composition root and lifecycle of the application back end (no UI). Created once by the WinUI app; also used by
/// integration tests with the simulator.
/// </summary>
public sealed class AppCore : IAsyncDisposable
{
    private readonly ILogger _log;
    private readonly string _sessionMarker;
    private PowerEvents? _power;
    private bool _started;

    public AppCore(AppPaths paths, ILoggerFactory loggers, bool enableHardwareSensors = true)
    {
        Paths = paths;
        Loggers = loggers;
        _log = loggers.CreateLogger<AppCore>();
        paths.EnsureCreated();
        _sessionMarker = Path.Combine(paths.Local, "session.lock");
        PreviousSessionCrashed = File.Exists(_sessionMarker);

        Settings = new SettingsService(paths.SettingsFile, loggers.CreateLogger<SettingsService>());

        var sources = new List<ISensorSource>();
        if (enableHardwareSensors)
        {
            Lhm = new LibreHardwareMonitorSource(loggers.CreateLogger<LibreHardwareMonitorSource>());
            sources.Add(Lhm);
            sources.Add(new OsSensorSource());
        }
        else
        {
            sources.Add(new SimulatedSensorSource());
        }
        Monitor = new HardwareMonitor(sources, loggers.CreateLogger<HardwareMonitor>())
        {
            Interval = TimeSpan.FromMilliseconds(Settings.Current.MonitoringIntervalMs),
        };

        Devices = new DeviceManager(new DeviceScanner(), new FileLedProbeCache(paths.LedProbeCacheFile), loggers);
        Themes = new ThemeLibrary(paths.ThemesDirectory, loggers.CreateLogger<ThemeLibrary>());
        Led = new LedService(Devices, Monitor, Settings, loggers);
        Lcd = new LcdService(Devices, Monitor, Settings, Themes, loggers);
        if (Lhm is not null)
            Fans = new FanService(new LhmFanBackend(Lhm, loggers.CreateLogger<LhmFanBackend>()), Monitor, Settings,
                Path.Combine(paths.Local, "fan-control.active"), loggers);
        Profiles = new ProfileService(new ProfileStore(paths.ProfilesDirectory, loggers.CreateLogger<ProfileStore>()), Settings, Led, Lcd, Fans,
            new WindowsAutomationEnvironment(), loggers.CreateLogger<ProfileService>());

        Settings.Changed += OnSettingsChanged;
    }

    public AppPaths Paths { get; }
    public ILoggerFactory Loggers { get; }
    public SettingsService Settings { get; }
    public LibreHardwareMonitorSource? Lhm { get; }
    public HardwareMonitor Monitor { get; }
    public DeviceManager Devices { get; }
    public ThemeLibrary Themes { get; }
    public LedService Led { get; }
    public LcdService Lcd { get; }
    public FanService? Fans { get; }
    public ProfileService Profiles { get; }

    /// <summary>The previous run did not shut down cleanly (crash, forced kill or power loss).</summary>
    public bool PreviousSessionCrashed { get; }

    public bool IsSuspended { get; private set; }

    private static readonly Display.SkiaJpegEncoder JpegEncoder = new();

    public event Action? Suspended;
    public event Action? Resumed;

    public DeviceManagerOptions BuildDeviceOptions()
    {
        var s = Settings.Current;
        return new DeviceManagerOptions
        {
            SimulatorEnabled = s.SimulatorEnabled,
            SimulatedLedStyle = s.SimulatedLedStyle,
            ExperimentalLcdProtocols = s.ExperimentalLcdProtocols,
            ManualLedModel = key => Settings.Read(x => x.ManualLedModels.GetValueOrDefault(key)),
            SimulatedLcdEnabled = s.SimulatedLcdEnabled,
            SimulatedLcdResolution = s.SimulatedLcdResolution,
            JpegEncoder = JpegEncoder,
        };
    }

    public async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        try { File.WriteAllText(_sessionMarker, $"{ProductInfo.Version} {DateTimeOffset.Now:O}"); } catch { /* non-critical */ }
        _log.LogInformation("{Product} {Version} starting (elevated={Elevated}, portable={Portable})", ProductInfo.ProductName, ProductInfo.Version,
            Elevation.IsElevated, Paths.IsPortable);

        await Monitor.StartAsync().ConfigureAwait(false);
        Led.Start();
        Lcd.Start();
        await Devices.StartAsync(BuildDeviceOptions()).ConfigureAwait(false);
        Fans?.Start();
        Profiles.Start();

        try
        {
            _power = new PowerEvents();
            _power.Suspending += () => _ = SuspendAsync();
            _power.Resumed += () => _ = ResumeAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Power notifications unavailable; sleep/resume will be handled by device reconnection only");
        }
    }

    private void OnSettingsChanged(string area)
    {
        if (area is "devices")
            _ = Devices.ApplyOptionsAsync(BuildDeviceOptions());
        if (area is "monitoring")
            Monitor.Interval = TimeSpan.FromMilliseconds(Settings.Current.MonitoringIntervalMs);
    }

    public async Task SuspendAsync()
    {
        if (IsSuspended) return;
        IsSuspended = true;
        _log.LogInformation("System suspending: pausing output and releasing devices");
        Led.Suspend();
        Lcd.Suspend();
        if (Fans is not null) await Fans.Controller.StopAsync().ConfigureAwait(false);
        await Devices.OnSuspendAsync().ConfigureAwait(false);
        Settings.SaveNow();
        Suspended?.Invoke();
    }

    public async Task ResumeAsync()
    {
        if (!IsSuspended) return;
        IsSuspended = false;
        _log.LogInformation("System resumed: reconnecting devices");
        await Devices.OnResumeAsync().ConfigureAwait(false);
        Led.Resume();
        Lcd.Resume();
        Fans?.Controller.Start();
        Resumed?.Invoke();
    }

    /// <summary>Writes a crash report (also used by the UI's unhandled-exception handlers).</summary>
    public static string? WriteCrashReport(AppPaths paths, Exception ex, string source)
    {
        try
        {
            Directory.CreateDirectory(paths.CrashDirectory);
            var file = Path.Combine(paths.CrashDirectory, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(file, $"{ProductInfo.ProductName} {ProductInfo.Version}\nSource: {source}\nTime: {DateTimeOffset.Now:O}\nOS: {Environment.OSVersion}\n\n{ex}");
            return file;
        }
        catch
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _log.LogInformation("Shutting down");
        Settings.Changed -= OnSettingsChanged;
        _power?.Dispose();
        await Profiles.DisposeAsync().ConfigureAwait(false);
        if (Fans is not null) await Fans.DisposeAsync().ConfigureAwait(false);   // restores BIOS fan control first
        await Led.DisposeAsync().ConfigureAwait(false);
        await Lcd.DisposeAsync().ConfigureAwait(false);
        await Devices.DisposeAsync().ConfigureAwait(false);
        await Monitor.DisposeAsync().ConfigureAwait(false);
        Settings.Dispose();
        try { File.Delete(_sessionMarker); } catch { /* non-critical */ }
    }
}
