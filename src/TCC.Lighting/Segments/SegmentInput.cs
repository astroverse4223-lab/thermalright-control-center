using TCC.Core.Sensors;

namespace TCC.Lighting.Segments;

public enum TemperatureUnit { Celsius, Fahrenheit }

/// <summary>Values a segment display can show. Null = unavailable (rendered as dashes, never as a fake zero).</summary>
public sealed record SegmentInput
{
    public double? CpuTemp { get; init; }
    public double? CpuLoad { get; init; }
    public double? CpuClock { get; init; }
    public double? CpuPower { get; init; }
    public double? GpuTemp { get; init; }
    public double? GpuLoad { get; init; }
    public double? GpuClock { get; init; }
    public double? GpuPower { get; init; }
    public double? MemTemp { get; init; }
    public double? MemClock { get; init; }
    public double? MemUsedMb { get; init; }
    public double? DiskTemp { get; init; }
    public double? DiskRead { get; init; }
    public double? DiskWrite { get; init; }
    public double? DiskActivity { get; init; }
    public TemperatureUnit Unit { get; init; } = TemperatureUnit.Celsius;
    public DateTime Now { get; init; } = DateTime.Now;
    public bool Clock24h { get; init; } = true;
    public bool WeekStartsSunday { get; init; }
    public int MemoryRatio { get; init; } = 2;

    /// <summary>Message for the scrolling-text page (already cleaned); empty = no text page.</summary>
    public string ScrollText { get; init; } = "";

    /// <summary>Scroll position of the text page, in characters since the page started.</summary>
    public int ScrollStep { get; init; }

    /// <param name="cpuTemperature">
    /// The CPU temperature metric to show instead of <see cref="MetricId.CpuTemperature"/> (the package) where it is available.
    /// </param>
    public static SegmentInput From(HardwareSnapshot s, TemperatureUnit unit, MetricId cpuTemperature = MetricId.CpuTemperature) => new()
    {
        CpuTemp = s.Get(cpuTemperature) ?? s.Get(MetricId.CpuTemperature),
        CpuLoad = s.Get(MetricId.CpuLoad),
        CpuClock = s.Get(MetricId.CpuClock),
        CpuPower = s.Get(MetricId.CpuPower),
        GpuTemp = s.Get(MetricId.GpuTemperature),
        GpuLoad = s.Get(MetricId.GpuLoad),
        GpuClock = s.Get(MetricId.GpuClock),
        GpuPower = s.Get(MetricId.GpuPower),
        MemUsedMb = s.Get(MetricId.RamUsed),
        DiskTemp = s.Get(MetricId.StorageTemperature),
        Unit = unit,
        Now = DateTime.Now,
    };

    /// <summary>Converts a Celsius reading to the display unit.</summary>
    public double? Temp(double? celsius) => celsius is null ? null : Unit == TemperatureUnit.Fahrenheit ? celsius * 9 / 5 + 32 : celsius;
}
