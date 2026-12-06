using System.Text.Json.Serialization;
using TCC.Core.Color;
using TCC.Lighting.Segments;

namespace TCC.Lighting;

[JsonConverter(typeof(JsonStringEnumConverter<LedEffectMode>))]
public enum LedEffectMode
{
    Static,
    Breathing,
    ColorCycle,
    Rainbow,
    TemperatureLinked,
    LoadLinked,
    Off,
}

[JsonConverter(typeof(JsonStringEnumConverter<LinkedSource>))]
public enum LinkedSource { Cpu, Gpu }

/// <summary>Which CPU temperature the digits and CPU-linked colors use. Each falls back to the package where it is missing.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CpuTemperatureReading>))]
public enum CpuTemperatureReading
{
    /// <summary>The motherboard's CPU sensor where the board has one (as TRCC shows), otherwise the package.</summary>
    Motherboard,
    /// <summary>The CPU package sensor: the hottest point of the chip, what most monitoring tools call CPU temperature.</summary>
    Package,
    /// <summary>The average of the cores: a few degrees under the package and calmer.</summary>
    CoreAverage,
}

/// <summary>Effect configuration for one lighting zone (or for all zones when synchronized).</summary>
public sealed class ZoneLighting
{
    public LedEffectMode Mode { get; set; } = LedEffectMode.Rainbow;
    public Rgb Color { get; set; } = new(0x00, 0x91, 0xFF);
    /// <summary>0-100.</summary>
    public int Brightness { get; set; } = 100;
    /// <summary>Animation speed multiplier, 0.25-4.</summary>
    public double Speed { get; set; } = 1.0;
    public LinkedSource LinkedSource { get; set; } = LinkedSource.Cpu;

    public ZoneLighting Clone() => (ZoneLighting)MemberwiseClone();

    public void Normalize()
    {
        Brightness = Math.Clamp(Brightness, 0, 100);
        Speed = Math.Clamp(Speed is double.NaN ? 1 : Speed, 0.25, 4);
    }
}

/// <summary>Persisted lighting and display settings for one LED device.</summary>
public sealed class LedDeviceSettings
{
    /// <summary>Master switch. Off sends black to every LED.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Master brightness 0-100, applied on top of each zone's brightness.</summary>
    public int Brightness { get; set; } = 100;

    public ZoneLighting Global { get; set; } = new();

    /// <summary>When true each zone uses its own entry in <see cref="Zones"/> (falling back to <see cref="Global"/>).</summary>
    public bool PerZone { get; set; }

    public Dictionary<string, ZoneLighting> Zones { get; set; } = new();

    /// <summary>Show live metrics on the digits. When false every LED is lit as plain lighting.</summary>
    public bool ShowMetrics { get; set; } = true;

    public TemperatureUnit Unit { get; set; } = TemperatureUnit.Celsius;

    /// <summary>Saved as "cpuReading": 0.9.4 test builds saved "cpuTemperature" with the package as default, which is ignored.</summary>
    [JsonPropertyName("cpuReading")]
    public CpuTemperatureReading CpuTemperature { get; set; } = CpuTemperatureReading.Motherboard;

    /// <summary>Ids of display pages included in the rotation. Empty = all pages.</summary>
    public List<string> EnabledPages { get; set; } = [];

    /// <summary>Id of the one page the digits stay on, without rotating. Empty = rotate through <see cref="EnabledPages"/>.</summary>
    public string FixedPage { get; set; } = "";

    /// <summary>Seconds each page is shown before rotating.</summary>
    public double PageSeconds { get; set; } = 3;

    /// <summary>
    /// Smoothing time constant in seconds for readings on the digits and temperature-/load-linked colors (see
    /// <c>MetricSmoother</c>): they follow the trend instead of every one-second spike. 0 = each sample as measured.
    /// Replaces 0.9.3's <c>smoothingSeconds</c> (a plain 5 s average), which is ignored so everyone gets this default.
    /// </summary>
    public double ReadingSmoothing { get; set; } = 15;

    /// <summary>Skip pages whose metric is unavailable on this PC (e.g. CPU temperature without driver access).</summary>
    public bool SkipUnavailablePages { get; set; } = true;

    /// <summary>Message for the scrolling-text page (layouts with <c>TextCells</c> &gt; 0). Empty = page skipped.</summary>
    public string ScrollText { get; set; } = "";

    /// <summary>Scrolling speed in characters per second.</summary>
    public double ScrollSpeed { get; set; } = 3;

    public bool Clock24h { get; set; } = true;
    public bool WeekStartsSunday { get; set; }
    public int MemoryRatio { get; set; } = 2;
    /// <summary>LC1 only: 0 = memory readout, 1 = disk readout.</summary>
    public int SubMode { get; set; }

    /// <summary>User-selected model code, used when the controller cannot identify itself.</summary>
    public string? ManualModelCode { get; set; }

    public ZoneLighting ForZone(string zoneId) =>
        PerZone && Zones.TryGetValue(zoneId, out var z) ? z : Global;

    public LedDeviceSettings Clone()
    {
        var c = (LedDeviceSettings)MemberwiseClone();
        c.Global = Global.Clone();
        c.Zones = Zones.ToDictionary(kv => kv.Key, kv => kv.Value.Clone());
        c.EnabledPages = [.. EnabledPages];
        return c;
    }

    public void Normalize()
    {
        Brightness = Math.Clamp(Brightness, 0, 100);
        PageSeconds = Math.Clamp(PageSeconds is double.NaN ? 3 : PageSeconds, 1, 60);
        ReadingSmoothing = Math.Clamp(ReadingSmoothing is double.NaN ? 15 : ReadingSmoothing, 0, 30);
        ScrollText = SegmentText.Clean(ScrollText);
        ScrollSpeed = Math.Clamp(ScrollSpeed is double.NaN ? 3 : ScrollSpeed, 0.5, 10);
        MemoryRatio = MemoryRatio is 1 or 2 or 4 ? MemoryRatio : 2;
        Global ??= new ZoneLighting();
        Global.Normalize();
        Zones ??= new();
        foreach (var key in Zones.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList()) Zones.Remove(key);
        foreach (var z in Zones.Values) z.Normalize();
        EnabledPages ??= [];
        FixedPage = FixedPage?.Trim() ?? "";
    }

    /// <summary>
    /// Copies what the digits show (readings, page rotation, scrolling text) from another settings object, leaving the
    /// lighting effect alone. Used so a profile meant for any device changes the colors but not the user's display choices.
    /// </summary>
    public void CopyDisplayFrom(LedDeviceSettings other)
    {
        ShowMetrics = other.ShowMetrics;
        Unit = other.Unit;
        CpuTemperature = other.CpuTemperature;
        EnabledPages = [.. other.EnabledPages];
        FixedPage = other.FixedPage;
        PageSeconds = other.PageSeconds;
        ReadingSmoothing = other.ReadingSmoothing;
        SkipUnavailablePages = other.SkipUnavailablePages;
        ScrollText = other.ScrollText;
        ScrollSpeed = other.ScrollSpeed;
        Clock24h = other.Clock24h;
        WeekStartsSunday = other.WeekStartsSunday;
        MemoryRatio = other.MemoryRatio;
        SubMode = other.SubMode;
    }
}
