using Microsoft.Extensions.Logging;
using TCC.Core.Devices;
using TCC.Core.Sensors;
using TCC.DeviceDiscovery;
using TCC.Display;
using TCC.LcdStudio;
using TCC.Profiles;

namespace TCC.Runtime;

/// <summary>One LCD panel and the controller feeding it.</summary>
public sealed class LcdDeviceSession
{
    internal LcdDeviceSession(string key, string name, DisplayController controller, bool simulated)
    {
        Key = key;
        Name = name;
        Controller = controller;
        IsSimulated = simulated;
    }

    public string Key { get; }
    public string Name { get; internal set; }
    public DisplayController Controller { get; }
    public bool IsSimulated { get; }
    public string ContentDescription { get; internal set; } = "";
    public string? ContentError { get; internal set; }
    public bool IsConnected => Controller.Device is { State: DeviceConnectionState.Connected };
}

/// <summary>
/// Runs a <see cref="DisplayController"/> for every LCD device and builds its content (theme or media) from settings.
/// Also creates content for the LCD Studio preview, so the studio and the panel use the same renderer.
/// </summary>
public sealed class LcdService : IAsyncDisposable
{
    private readonly DeviceManager _devices;
    private readonly IHardwareMonitor _monitor;
    private readonly SettingsService _settings;
    private readonly ThemeLibrary _themes;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _log;
    private readonly Dictionary<string, LcdDeviceSession> _sessions = new();
    private readonly object _gate = new();
    private bool _off;

    public LcdService(DeviceManager devices, IHardwareMonitor monitor, SettingsService settings, ThemeLibrary themes, ILoggerFactory loggers)
    {
        _devices = devices;
        _monitor = monitor;
        _settings = settings;
        _themes = themes;
        _loggers = loggers;
        _log = loggers.CreateLogger<LcdService>();
        History = monitor is HardwareMonitoring.HardwareMonitor hm ? hm.History : new MetricHistory(300);
    }

    public MetricHistory History { get; }
    public ThemeLibrary Themes => _themes;

    public event Action? SessionsChanged;

    public IReadOnlyList<LcdDeviceSession> Sessions
    {
        get { lock (_gate) return _sessions.Values.ToList(); }
    }

    public void Start()
    {
        _devices.DevicesChanged += Sync;
        _devices.DeviceConnected += OnDeviceConnected;
        Sync();
    }

    public void Sync()
    {
        var changed = false;
        lock (_gate)
        {
            foreach (var managed in _devices.Devices)
            {
                if (managed.Lcd is not { } lcd || lcd.Width <= 0) continue;
                if (!_sessions.TryGetValue(managed.Key, out var session))
                {
                    var controller = new DisplayController(lcd.Width, lcd.Height, _loggers.CreateLogger<DisplayController>());
                    session = new LcdDeviceSession(managed.Key, managed.DisplayName, controller, managed.IsSimulated);
                    _sessions[managed.Key] = session;
                    controller.AttachDevice(lcd);
                    if (lcd is Protocols.Lcd.LyLcdDevice) controller.KeepAliveInterval = Protocols.Lcd.LyLcdProtocol.KeepAliveInterval;
                    ApplyContent(session, _settings.Read(s => s.LcdFor(managed.Key).Clone()));
                    controller.Start();
                    _log.LogInformation("LCD session started for {Device} ({W}x{H})", managed.DisplayName, lcd.Width, lcd.Height);
                    changed = true;
                }
                else if (!ReferenceEquals(session.Controller.Device, lcd))
                {
                    session.Controller.AttachDevice(lcd);
                    changed = true;
                }
                session.Name = managed.DisplayName;
            }
            foreach (var session in _sessions.Values)
            {
                if (_devices.Devices.FirstOrDefault(d => d.Key == session.Key)?.Lcd is null && session.Controller.Device is not null)
                {
                    session.Controller.AttachDevice(null);
                    changed = true;
                }
            }
            foreach (var key in _sessions.Where(kv => kv.Value.IsSimulated && _devices.Devices.All(d => d.Key != kv.Key)).Select(kv => kv.Key).ToList())
            {
                _ = _sessions[key].Controller.DisposeAsync().AsTask();
                _sessions.Remove(key);
                changed = true;
            }
        }
        if (changed) SessionsChanged?.Invoke();
    }

    /// <summary>Content for a theme at a given logical size (used by the studio, library thumbnails and panels).</summary>
    public ThemeContent CreateThemeContent(ThemeEntry entry) =>
        new(entry.Document, entry.Folder, () => _monitor.Current, History, _loggers.CreateLogger<ThemeContent>());

    public void Apply(string key, LcdDeviceSettings settings)
    {
        var copy = settings.Clone();
        copy.Display.Normalize();
        _settings.Update("lcd", s => s.Lcd[key] = copy);
        LcdDeviceSession? session;
        lock (_gate) _sessions.TryGetValue(key, out session);
        if (session is not null) ApplyContent(session, copy);
    }

    public void ReloadAll()
    {
        foreach (var session in Sessions) ApplyContent(session, _settings.Read(s => s.LcdFor(session.Key).Clone()));
    }

    /// <summary>Refreshes any panel currently showing the given theme (after it was edited and saved).</summary>
    public void ThemeUpdated(string themeId)
    {
        foreach (var session in Sessions)
        {
            var cfg = _settings.Read(s => s.LcdFor(session.Key).Clone());
            if (cfg.Content == LcdContentKind.Theme && cfg.ThemeId == themeId) ApplyContent(session, cfg);
        }
    }

    public void SetOff(bool off)
    {
        if (_off == off) return;
        _off = off;
        ReloadAll();
    }

    private void ApplyContent(LcdDeviceSession session, LcdDeviceSettings cfg)
    {
        var controller = session.Controller;
        controller.Options = cfg.Display;
        session.ContentError = null;
        try
        {
            if (_off || !cfg.Enabled || cfg.Content == LcdContentKind.Off)
            {
                controller.SetContent(null);
                session.ContentDescription = _off ? "Off (automation)" : "Off";
                return;
            }
            var (w, h) = controller.LogicalSize;
            if (cfg.Content == LcdContentKind.Media && cfg.MediaPath is { } path)
            {
                var source = FrameSourceFactory.Open(path, new VideoOptions
                {
                    TrimStart = TimeSpan.FromSeconds(Math.Max(0, cfg.TrimStartSeconds)),
                    TrimEnd = cfg.TrimEndSeconds is { } e ? TimeSpan.FromSeconds(e) : null,
                    Loop = cfg.Loop,
                });
                controller.SetContent(new MediaContent(source, Path.GetFileName(path)));
                session.ContentDescription = Path.GetFileName(path);
                return;
            }
            var entry = _themes.Find(cfg.ThemeId, w, h) ?? _themes.Find("builtin-dashboard", w, h)!;
            controller.SetContent(CreateThemeContent(entry));
            session.ContentDescription = entry.Name;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "LCD content for {Device} could not be loaded", session.Name);
            session.ContentError = ex.Message;
            controller.SetContent(null);
        }
        finally
        {
            controller.Invalidate();
        }
    }

    public void Suspend()
    {
        foreach (var s in Sessions) s.Controller.Paused = true;
    }

    public void Resume()
    {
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
