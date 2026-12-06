namespace TCC.Core.Sensors;

/// <summary>Well-known metrics used by the dashboard, LED segment display, widgets and automation rules.</summary>
public enum MetricId
{
    CpuTemperature,
    CpuLoad,
    CpuClock,
    CpuPower,
    GpuTemperature,
    GpuLoad,
    GpuClock,
    GpuMemoryLoad,
    GpuMemoryUsed,
    GpuPower,
    GpuFan,
    RamLoad,
    RamUsed,
    CpuFan,
    PumpFan,
    SystemFan,
    MotherboardTemperature,
    StorageTemperature,
    Uptime,
    /// <summary>Average of the CPU's per-core temperatures: a few degrees under the package reading and calmer.</summary>
    CpuCoreAverageTemperature,
    /// <summary>The motherboard's own CPU sensor (a thermistor at the socket): lower and steadier than the package; what TRCC shows.</summary>
    MotherboardCpuTemperature,
}

public enum SensorKind
{
    Temperature,
    Load,
    Clock,
    Power,
    Fan,
    Control,
    Data,
    SmallData,
    Voltage,
    Other,
}

/// <summary>One raw sensor reading. <see cref="Value"/> is null when the sensor exists but reported nothing.</summary>
public sealed record SensorReading(
    string Id,
    string Name,
    string HardwareName,
    string HardwareType,
    SensorKind Kind,
    double? Value,
    double? Min,
    double? Max,
    string Source);

/// <summary>Fan / pump tachometer reading.</summary>
public sealed record FanReading(string Id, string Name, string HardwareName, double? Rpm, double? ControlPercent, bool IsPump);

/// <summary>
/// An immutable snapshot of all monitored values. Every well-known metric is nullable: null means the value is
/// not available on this system (never a fabricated zero).
/// </summary>
public sealed class HardwareSnapshot
{
    public static readonly HardwareSnapshot Empty = new() { Timestamp = DateTimeOffset.MinValue };

    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;

    public string? CpuName { get; init; }
    public string? GpuName { get; init; }
    public string? MotherboardName { get; init; }

    public IReadOnlyDictionary<MetricId, double> Metrics { get; init; } = new Dictionary<MetricId, double>();
    public IReadOnlyDictionary<MetricId, string> MetricSources { get; init; } = new Dictionary<MetricId, string>();
    public IReadOnlyList<SensorReading> Sensors { get; init; } = [];
    public IReadOnlyList<FanReading> Fans { get; init; } = [];
    public IReadOnlyList<double> CpuCoreLoads { get; init; } = [];
    public IReadOnlyList<double> CpuCoreTemperatures { get; init; } = [];
    public double? RamTotalMb { get; init; }
    public double? GpuMemoryTotalMb { get; init; }
    public TimeSpan Uptime { get; init; }

    public double? Get(MetricId id) => Metrics.TryGetValue(id, out var v) ? v : null;

    public bool Has(MetricId id) => Metrics.ContainsKey(id);

    /// <summary>A copy of this snapshot with other metric values (everything else unchanged).</summary>
    public HardwareSnapshot WithMetrics(IReadOnlyDictionary<MetricId, double> metrics) => new()
    {
        Timestamp = Timestamp,
        CpuName = CpuName,
        GpuName = GpuName,
        MotherboardName = MotherboardName,
        Metrics = metrics,
        MetricSources = MetricSources,
        Sensors = Sensors,
        Fans = Fans,
        CpuCoreLoads = CpuCoreLoads,
        CpuCoreTemperatures = CpuCoreTemperatures,
        RamTotalMb = RamTotalMb,
        GpuMemoryTotalMb = GpuMemoryTotalMb,
        Uptime = Uptime,
    };
}

/// <summary>Why a group of sensors is unavailable, shown to the user instead of a fake value.</summary>
public sealed record SensorAvailabilityNote(string Area, string Message, string? Remedy);
