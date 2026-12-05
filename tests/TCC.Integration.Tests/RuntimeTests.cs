using Microsoft.Extensions.Logging.Abstractions;
using TCC.Core.Color;
using TCC.DeviceDiscovery;
using TCC.Display;
using TCC.HardwareMonitoring;
using TCC.Infrastructure;
using TCC.LcdStudio;
using TCC.Lighting;
using TCC.Profiles;
using TCC.Protocols.Lcd;
using TCC.Protocols.Led;
using TCC.Runtime;

namespace TCC.Integration.Tests;

/// <summary>A scanner that never touches USB: the machine appears to have no Thermalright hardware.</summary>
internal sealed class NoHardwareScanner : IDeviceScanner
{
    public int Scans;
    public IReadOnlyList<DiscoveredDevice> Scan(ScanOptions? options = null)
    {
        Interlocked.Increment(ref Scans);
        return [];
    }
}

/// <summary>
/// The runtime services wired the way <see cref="AppCore"/> wires them, but with a fake scanner, an in-memory probe
/// cache and simulated sensors, so the whole pipeline (sensors → effects/themes → simulated devices) runs without
/// touching real hardware or the user's data folders.
/// </summary>
public sealed class RuntimeCompositionTests : IAsyncLifetime
{
    private sealed class FakeEnvironment : IAutomationEnvironment
    {
        public DateTime Now { get; set; } = new(2026, 12, 5, 12, 0, 0);
        public TimeSpan IdleTime { get; set; }
        public IReadOnlySet<string> RunningProcessNames() => new HashSet<string>();
    }

    private readonly TempDir _tmp = new();
    private readonly NoHardwareScanner _scanner = new();
    private readonly FakeEnvironment _env = new();
    private AppPaths _paths = null!;
    private SettingsService _settings = null!;
    private HardwareMonitor _monitor = null!;
    private DeviceManager _devices = null!;
    private LedService _led = null!;
    private LcdService _lcd = null!;
    private ProfileService _profiles = null!;
    private readonly List<LedFrame> _ledFrames = [];

    public async Task InitializeAsync()
    {
        _paths = new AppPaths(_tmp.Path);
        _paths.EnsureCreated();
        var loggers = NullLoggerFactory.Instance;
        _settings = new SettingsService(_paths.SettingsFile, NullLogger<SettingsService>.Instance);
        _monitor = new HardwareMonitor([new SimulatedSensorSource()]) { Interval = TimeSpan.FromMilliseconds(250) };
        _devices = new DeviceManager(_scanner, new InMemoryLedProbeCache(), loggers);
        var themes = new ThemeLibrary(_paths.ThemesDirectory, NullLogger<ThemeLibrary>.Instance);
        _led = new LedService(_devices, _monitor, _settings, loggers);
        _lcd = new LcdService(_devices, _monitor, _settings, themes, loggers);
        _profiles = new ProfileService(new ProfileStore(_paths.ProfilesDirectory, NullLogger<ProfileStore>.Instance), _settings, _led, _lcd, null,
            _env, NullLogger<ProfileService>.Instance);
        _led.FrameRendered += (_, f) => { lock (_ledFrames) _ledFrames.Add(f); };

        await _monitor.StartAsync();
        _led.Start();
        _lcd.Start();
        await _devices.ApplyOptionsAsync(SimulatorOptions(enabled: true));
    }

    private static DeviceManagerOptions SimulatorOptions(bool enabled) => new()
    {
        SimulatorEnabled = enabled,
        SimulatedLedStyle = LedStyle.MagicQube,
        SimulatedLcdEnabled = enabled,
        SimulatedLcdResolution = "320x320",
        JpegEncoder = new SkiaJpegEncoder(),
    };

    public async Task DisposeAsync()
    {
        await _profiles.DisposeAsync();
        await _led.DisposeAsync();
        await _lcd.DisposeAsync();
        await _devices.DisposeAsync();
        await _monitor.DisposeAsync();
        _settings.Dispose();
        _tmp.Dispose();
    }

    private LedFrame? LastLedFrame()
    {
        lock (_ledFrames) return _ledFrames.Count == 0 ? null : _ledFrames[^1];
    }

    [Fact]
    public async Task Simulator_DrivesLedAndLcdEndToEnd()
    {
        await Poll.UntilAsync(() => _led.Sessions.Count == 1 && _lcd.Sessions.Count == 1, "LED and LCD sessions");
        Assert.True(_scanner.Scans > 0);
        Assert.All(_devices.Devices, d =>
        {
            Assert.True(d.IsSimulated);
            Assert.Contains("simulated", d.DisplayName, StringComparison.OrdinalIgnoreCase);
        });

        var ledDevice = Assert.IsType<HidLedDevice>(_devices.Devices.Single(d => d.Led is not null).Device);
        var lcdDevice = Assert.IsType<F5LcdDevice>(_devices.Devices.Single(d => d.Lcd is not null).Device);
        Assert.Equal(320, lcdDevice.Width);

        await Poll.UntilAsync(() => ledDevice.Statistics.FramesSent >= 3, "LED frames reach the simulated controller");
        await Poll.UntilAsync(() => lcdDevice.Statistics.FramesSent >= 2, "LCD frames reach the simulated panel");
        var lcdSession = _lcd.Sessions.Single();
        Assert.True(lcdSession.IsSimulated);
        Assert.True(lcdSession.IsConnected);
        Assert.Null(lcdSession.ContentError);
        Assert.Equal(0, ledDevice.Statistics.Errors);
        Assert.Equal(0, lcdDevice.Statistics.Errors);
        Assert.Equal(ledDevice.Layout!.LedCount, LastLedFrame()!.Colors.Length);
    }

    [Fact]
    public async Task IdleAutomation_TurnsLightsOff_AndBackOn()
    {
        await Poll.UntilAsync(() => _led.Sessions.Count == 1 && LastLedFrame() is not null, "first LED frame");
        Assert.Contains(LastLedFrame()!.Colors, c => c != Rgb.Black);

        _settings.Update("automation", s =>
        {
            s.AutomationEnabled = true;
            s.AutomationRules = [new AutomationRule { Trigger = AutomationTrigger.UserIdle, IdleMinutes = 5, Action = AutomationAction.LightsOff }];
        });
        _env.IdleTime = TimeSpan.FromMinutes(30);
        _profiles.EvaluateAutomation();
        Assert.True(_led.LightsOff);
        await Poll.UntilAsync(() => LastLedFrame()!.Colors.All(c => c == Rgb.Black), "black frames while lights are off");

        _env.IdleTime = TimeSpan.Zero;
        _profiles.EvaluateAutomation();
        Assert.False(_led.LightsOff);
        await Poll.UntilAsync(() => LastLedFrame()!.Colors.Any(c => c != Rgb.Black), "lighting restored");
    }

    [Fact]
    public async Task ActivatingAProfile_UpdatesTheRunningSessions()
    {
        await Poll.UntilAsync(() => _led.Sessions.Count == 1 && _lcd.Sessions.Count == 1, "sessions");
        var key = _led.Sessions.Single().Key;
        var profile = new Profile { Name = "Red" };
        profile.CaptureFrom(_settings.Current);
        var red = new LedDeviceSettings { Global = new ZoneLighting { Mode = LedEffectMode.Static, Color = new Rgb(255, 0, 0) }, ShowMetrics = false };
        profile.Led[key] = red;
        _profiles.Store.Save(profile);

        _profiles.Activate(profile.Id);
        Assert.Equal(profile.Id, _settings.Current.ActiveProfileId);
        Assert.Equal(LedEffectMode.Static, _settings.Current.Led[key].Global.Mode);
        await Poll.UntilAsync(() => LastLedFrame() is { } f && f.Colors.All(c => c == new Rgb(255, 0, 0)), "static red frame");

        _profiles.Activate("no-such-profile");
        Assert.Equal(profile.Id, _settings.Current.ActiveProfileId);
    }

    [Fact]
    public async Task DisablingTheSimulator_RemovesSimulatedSessions()
    {
        await Poll.UntilAsync(() => _led.Sessions.Count == 1 && _lcd.Sessions.Count == 1, "sessions");
        await _devices.ApplyOptionsAsync(SimulatorOptions(enabled: false));
        await Poll.UntilAsync(() => _led.Sessions.Count == 0 && _lcd.Sessions.Count == 0, "simulated sessions removed");
        Assert.Empty(_devices.Devices);
    }
}

public class AppCoreTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public async Task Construct_UsesOnlyTheGivenFolders_AndMapsSettings()
    {
        var paths = new AppPaths(_tmp.Path);
        Directory.CreateDirectory(paths.Local);
        File.WriteAllText(Path.Combine(paths.Local, "session.lock"), "previous run");
        Directory.CreateDirectory(paths.Roaming);
        File.WriteAllText(paths.SettingsFile, """
            { "simulatorEnabled": true, "simulatedLedStyle": "PA120", "simulatedLcdEnabled": true, "simulatedLcdResolution": "320x240",
              "experimentalLcdProtocols": true, "monitoringIntervalMs": 2000, "manualLedModels": { "dev-1": "LC1" } }
            """);

        var core = new AppCore(paths, NullLoggerFactory.Instance, enableHardwareSensors: false);
        try
        {
            Assert.True(core.PreviousSessionCrashed);
            Assert.False(core.Paths.IsPortable);
            foreach (var dir in new[] { paths.ProfilesDirectory, paths.ThemesDirectory, paths.MediaDirectory, paths.LogsDirectory, paths.CrashDirectory, paths.ReportsDirectory })
            {
                Assert.True(Directory.Exists(dir), dir);
                Assert.StartsWith(_tmp.Path, dir, StringComparison.OrdinalIgnoreCase);
            }

            // Simulated sensors only; no fan control without the hardware sensor library.
            Assert.Null(core.Lhm);
            Assert.Null(core.Fans);
            Assert.Equal(["Simulated"], core.Monitor.SourceNames);
            Assert.Equal(TimeSpan.FromSeconds(2), core.Monitor.Interval);

            var o = core.BuildDeviceOptions();
            Assert.True(o.SimulatorEnabled);
            Assert.Equal(LedStyle.PA120, o.SimulatedLedStyle);
            Assert.True(o.SimulatedLcdEnabled);
            Assert.Equal("320x240", o.SimulatedLcdResolution);
            Assert.True(o.ExperimentalLcdProtocols);
            Assert.Equal("LC1", o.ManualLedModel!("dev-1"));
            Assert.Null(o.ManualLedModel("other"));
            Assert.NotNull(o.JpegEncoder);

            // A "monitoring" change reaches the monitor (a "devices" change would rescan real USB, so it is not exercised here).
            core.Settings.Update("monitoring", s => s.MonitoringIntervalMs = 3000);
            Assert.Equal(TimeSpan.FromSeconds(3), core.Monitor.Interval);
            Assert.False(core.Devices.Options.SimulatorEnabled);   // never started: no scan happened
            Assert.Empty(core.Devices.Devices);
        }
        finally
        {
            await core.DisposeAsync();
        }

        Assert.False(File.Exists(Path.Combine(paths.Local, "session.lock")));
        Assert.Contains("3000", File.ReadAllText(paths.SettingsFile));
    }

    [Fact]
    public void WriteCrashReport_WritesIntoTheCrashFolder()
    {
        var paths = new AppPaths(_tmp.Path);
        var file = AppCore.WriteCrashReport(paths, new InvalidOperationException("boom"), "test");
        Assert.NotNull(file);
        Assert.StartsWith(paths.CrashDirectory, file);
        Assert.Contains("boom", File.ReadAllText(file!));
    }

    [Fact(Skip = "AppCore.StartAsync cannot run in isolation: AppCore hard-wires a real DeviceScanner (HID/PnP enumeration) and the " +
                 "production HID LED factory (which handshakes and writes to the real 0416:8001 controller), and AppPaths places the " +
                 "LED probe cache in %LOCALAPPDATA% even with a base-directory override. The same pipeline is covered by " +
                 "RuntimeCompositionTests with a fake scanner and in-memory cache.")]
    public Task StartAsync_WithSimulator() => Task.CompletedTask;
}
