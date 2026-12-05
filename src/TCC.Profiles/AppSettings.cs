using TCC.Display;
using TCC.FanControl;
using TCC.Lighting;
using TCC.Lighting.Segments;
using TCC.Protocols.Led;

namespace TCC.Profiles;

public enum CloseBehavior
{
    MinimizeToTray,
    Exit,
}

public enum LcdContentKind
{
    Theme,
    Media,
    Off,
}

/// <summary>What an LCD shows.</summary>
public sealed class LcdDeviceSettings
{
    public bool Enabled { get; set; } = true;
    public LcdContentKind Content { get; set; } = LcdContentKind.Theme;
    public string ThemeId { get; set; } = "builtin-dashboard";
    /// <summary>Absolute path of an image/GIF/video when <see cref="Content"/> is Media.</summary>
    public string? MediaPath { get; set; }
    public double TrimStartSeconds { get; set; }
    public double? TrimEndSeconds { get; set; }
    public bool Loop { get; set; } = true;
    public DisplayOptions Display { get; set; } = new();

    public LcdDeviceSettings Clone()
    {
        var c = (LcdDeviceSettings)MemberwiseClone();
        c.Display = Display.Clone();
        return c;
    }
}

public sealed class WindowPlacement
{
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 820;
    public int? X { get; set; }
    public int? Y { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>
/// All persisted application settings (settings.json). Unknown/missing properties take defaults, so files from older
/// versions load unchanged; <see cref="SchemaVersion"/> lets future versions migrate explicitly.
/// </summary>
public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    // General
    public bool StartMinimized { get; set; }
    public CloseBehavior CloseBehavior { get; set; } = CloseBehavior.MinimizeToTray;
    public bool ShowTrayIcon { get; set; } = true;
    public bool WarnAboutConflictingSoftware { get; set; } = true;
    public bool FirstRunCompleted { get; set; }
    public string LastPage { get; set; } = "home";
    public WindowPlacement Window { get; set; } = new();

    // Monitoring
    public int MonitoringIntervalMs { get; set; } = 1000;
    public TemperatureUnit TemperatureUnit { get; set; } = TemperatureUnit.Celsius;

    // Devices
    public bool SimulatorEnabled { get; set; }
    public LedStyle SimulatedLedStyle { get; set; } = LedStyle.MagicQube;
    public bool SimulatedLcdEnabled { get; set; }
    public string SimulatedLcdResolution { get; set; } = "320x320";
    public bool ExperimentalLcdProtocols { get; set; }
    /// <summary>Manual LED model per device key, used only when the handshake and cache both fail.</summary>
    public Dictionary<string, string> ManualLedModels { get; set; } = new();
    public Dictionary<string, string> DeviceNicknames { get; set; } = new();

    // Lighting / LCD / fans — the active configuration (profiles copy into these)
    public Dictionary<string, LedDeviceSettings> Led { get; set; } = new();
    public Dictionary<string, LcdDeviceSettings> Lcd { get; set; } = new();
    /// <summary>LCD Studio preview resolution when no panel is connected.</summary>
    public string StudioResolution { get; set; } = "320x320";
    public FanControlSettings Fans { get; set; } = new();

    // Profiles & automation
    public string ActiveProfileId { get; set; } = BuiltInProfiles.BalancedId;
    public bool AutomationEnabled { get; set; }
    public List<AutomationRule> AutomationRules { get; set; } = [];

    // Diagnostics
    public bool VerboseLogging { get; set; }

    public LedDeviceSettings LedFor(string deviceKey)
    {
        if (!Led.TryGetValue(deviceKey, out var s))
        {
            s = new LedDeviceSettings();
            Led[deviceKey] = s;
        }
        s.Normalize();
        return s;
    }

    public LcdDeviceSettings LcdFor(string deviceKey)
    {
        if (!Lcd.TryGetValue(deviceKey, out var s))
        {
            s = new LcdDeviceSettings();
            Lcd[deviceKey] = s;
        }
        s.Display.Normalize();
        return s;
    }

    public void Normalize()
    {
        // Hand-edited or partially written files can contain nulls: replace them with defaults instead of failing start-up.
        MonitoringIntervalMs = Math.Clamp(MonitoringIntervalMs, 250, 10_000);
        Led ??= new();
        RemoveNullValues(Led);
        foreach (var s in Led.Values) s.Normalize();
        Lcd ??= new();
        RemoveNullValues(Lcd);
        foreach (var s in Lcd.Values)
        {
            s.Display ??= new();
            s.Display.Normalize();
            s.ThemeId ??= "builtin-dashboard";
        }
        ManualLedModels ??= new();
        DeviceNicknames ??= new();
        Fans ??= new FanControlSettings();
        Fans.EmergencyTemperature = Math.Clamp(Fans.EmergencyTemperature, 60, 105);
        Fans.Channels ??= [];
        Fans.Channels.RemoveAll(c => c is null);
        foreach (var c in Fans.Channels) c.MinimumPercent = Math.Clamp(c.MinimumPercent, 0, 100);
        AutomationRules ??= [];
        AutomationRules.RemoveAll(r => r is null);
        Window ??= new WindowPlacement();
        LastPage ??= "home";
        SimulatedLcdResolution ??= "320x320";
        StudioResolution ??= "320x320";
        ActiveProfileId ??= BuiltInProfiles.BalancedId;
    }

    private static void RemoveNullValues<T>(Dictionary<string, T> map) where T : class
    {
        foreach (var key in map.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList()) map.Remove(key);
    }

    /// <summary>Parses "WxH".</summary>
    public static (int Width, int Height) ParseResolution(string? text, (int, int) fallback)
    {
        var parts = text?.Split('x', 'X');
        return parts is { Length: 2 } && int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h) && w is > 0 and <= 4096 && h is > 0 and <= 4096
            ? (w, h)
            : fallback;
    }
}
