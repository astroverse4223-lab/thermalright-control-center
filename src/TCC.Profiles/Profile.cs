using System.Text.Json;
using System.Text.Json.Serialization;
using TCC.Core.Color;
using TCC.FanControl;
using TCC.Lighting;

namespace TCC.Profiles;

public enum ProfileKind
{
    Silent,
    Balanced,
    Gaming,
    Performance,
    Custom,
}

/// <summary>
/// A named configuration. Applying a profile copies its lighting, LCD and fan-curve settings into the active
/// configuration. Settings for a specific device key win over the profile's default ("*") entry; a default entry changes
/// a device's lighting but keeps what its digits show.
/// Fan curves in a profile only take effect on channels the user has enabled and verified.
/// </summary>
public sealed class Profile
{
    public const string AnyDevice = "*";

    public string Id { get; set; } = "p" + Guid.NewGuid().ToString("N")[..11];
    public string Name { get; set; } = "Custom";
    public ProfileKind Kind { get; set; } = ProfileKind.Custom;
    public string? Description { get; set; }
    public Dictionary<string, LedDeviceSettings> Led { get; set; } = new();
    public Dictionary<string, LcdDeviceSettings> Lcd { get; set; } = new();
    /// <summary>Curve applied to every controlled channel that has no specific entry (null = leave fan curves unchanged).</summary>
    public FanCurve? FanCurve { get; set; }
    public DateTimeOffset Modified { get; set; } = DateTimeOffset.Now;
    [JsonIgnore] public bool IsBuiltIn { get; set; }

    /// <summary>Replaces nulls from hand-edited or foreign files with defaults and clamps values.</summary>
    public void Normalize()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Custom" : Name;
        Led ??= new();
        foreach (var key in Led.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList()) Led.Remove(key);
        foreach (var led in Led.Values) led.Normalize();
        Lcd ??= new();
        foreach (var key in Lcd.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList()) Lcd.Remove(key);
        foreach (var lcd in Lcd.Values)
        {
            lcd.Display ??= new();
            lcd.Display.Normalize();
            lcd.ThemeId ??= "builtin-dashboard";
        }
    }

    public Profile Clone()
    {
        var copy = JsonSerializer.Deserialize<Profile>(JsonSerializer.Serialize(this, ProfileJson.Options), ProfileJson.Options)!;
        copy.IsBuiltIn = IsBuiltIn;
        return copy;
    }

    /// <summary>Copies this profile into the active settings for the given devices.</summary>
    public void ApplyTo(AppSettings settings, IEnumerable<string> ledDeviceKeys, IEnumerable<string> lcdDeviceKeys)
    {
        foreach (var key in ledDeviceKeys.Concat(settings.Led.Keys).Distinct().ToList())
        {
            var specific = Led.GetValueOrDefault(key);
            var source = specific ?? Led.GetValueOrDefault(AnyDevice);
            if (source is null) continue;
            var target = source.Clone();
            if (settings.Led.TryGetValue(key, out var existing))
            {
                // Hardware facts stay with the device, not the profile.
                target.ManualModelCode = existing.ManualModelCode;
                // A profile written for any device (the built-in ones) sets the lighting only: what the digits show
                // (chosen pages, scrolling text) stays as the user set it for this device.
                if (specific is null) target.CopyDisplayFrom(existing);
            }
            settings.Led[key] = target;
        }
        foreach (var key in lcdDeviceKeys.Concat(settings.Lcd.Keys).Distinct().ToList())
        {
            var source = Lcd.GetValueOrDefault(key) ?? Lcd.GetValueOrDefault(AnyDevice);
            if (source is null) continue;
            settings.Lcd[key] = source.Clone();
        }
        if (FanCurve is not null)
            foreach (var ch in settings.Fans.Channels)
                ch.Curve = FanCurve.Clone();
        settings.ActiveProfileId = Id;
    }

    /// <summary>Captures the current active settings as this profile's content.</summary>
    public void CaptureFrom(AppSettings settings)
    {
        Led = settings.Led.ToDictionary(kv => kv.Key, kv => kv.Value.Clone());
        Lcd = settings.Lcd.ToDictionary(kv => kv.Key, kv => kv.Value.Clone());
        FanCurve = settings.Fans.Channels.FirstOrDefault(c => c.Controlled)?.Curve.Clone();
        Modified = DateTimeOffset.Now;
    }
}

public static class ProfileJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() },
    };
}

/// <summary>The four starting profiles. They only use verified effects and leave fans alone unless enabled and verified.</summary>
public static class BuiltInProfiles
{
    public const string SilentId = "builtin-silent";
    public const string BalancedId = "builtin-balanced";
    public const string GamingId = "builtin-gaming";
    public const string PerformanceId = "builtin-performance";

    public static IReadOnlyList<Profile> All =>
    [
        Make(SilentId, "Silent", ProfileKind.Silent, "Dim static lighting and a quiet fan curve.",
            new LedDeviceSettings { Brightness = 30, Global = new ZoneLighting { Mode = LedEffectMode.Static, Color = new Rgb(0, 91, 255) } },
            FanCurve.Silent()),
        Make(BalancedId, "Balanced", ProfileKind.Balanced, "Temperature-linked colors and a balanced fan curve.",
            new LedDeviceSettings { Brightness = 70, Global = new ZoneLighting { Mode = LedEffectMode.TemperatureLinked } },
            FanCurve.Balanced()),
        Make(GamingId, "Gaming", ProfileKind.Gaming, "Full-brightness rainbow lighting and GPU-focused readouts.",
            new LedDeviceSettings { Brightness = 100, Global = new ZoneLighting { Mode = LedEffectMode.Rainbow, Speed = 1.5 } },
            FanCurve.Balanced(), lcdTheme: "builtin-gauges"),
        Make(PerformanceId, "Performance", ProfileKind.Performance, "Load-linked lighting and an aggressive fan curve.",
            new LedDeviceSettings { Brightness = 100, Global = new ZoneLighting { Mode = LedEffectMode.LoadLinked } },
            FanCurve.Performance(), lcdTheme: "builtin-graphs"),
    ];

    private static Profile Make(string id, string name, ProfileKind kind, string description, LedDeviceSettings led, FanCurve curve,
        string lcdTheme = "builtin-dashboard") => new()
    {
        Id = id,
        Name = name,
        Kind = kind,
        Description = description,
        IsBuiltIn = true,
        Led = new() { [Profile.AnyDevice] = led },
        Lcd = new() { [Profile.AnyDevice] = new LcdDeviceSettings { Content = LcdContentKind.Theme, ThemeId = lcdTheme } },
        FanCurve = curve,
    };
}
