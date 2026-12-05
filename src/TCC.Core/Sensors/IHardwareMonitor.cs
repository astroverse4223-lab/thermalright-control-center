namespace TCC.Core.Sensors;

/// <summary>Periodically samples hardware sensors and publishes immutable snapshots.</summary>
public interface IHardwareMonitor : IAsyncDisposable
{
    HardwareSnapshot Current { get; }

    /// <summary>Raised on a background thread after every sample.</summary>
    event EventHandler<HardwareSnapshot>? Updated;

    TimeSpan Interval { get; set; }

    bool IsRunning { get; }

    /// <summary>Explains sensors that cannot be read (missing driver, missing privileges, unsupported hardware).</summary>
    IReadOnlyList<SensorAvailabilityNote> AvailabilityNotes { get; }

    Task StartAsync(CancellationToken ct = default);
    Task StopAsync();
}

/// <summary>One sensor source (LibreHardwareMonitor, OS counters, simulator). The monitor merges sources by priority.</summary>
public interface ISensorSource : IDisposable
{
    string Name { get; }

    /// <summary>Lower values win when two sources provide the same metric.</summary>
    int Priority { get; }

    void Open();

    /// <summary>Adds this source's readings to <paramref name="builder"/>.</summary>
    void Sample(SnapshotBuilder builder);

    IReadOnlyList<SensorAvailabilityNote> Notes { get; }
}

/// <summary>Collects readings from several sources into one snapshot. First writer of a metric wins.</summary>
public sealed class SnapshotBuilder
{
    private readonly Dictionary<MetricId, double> _metrics = new();
    private readonly Dictionary<MetricId, string> _sources = new();
    private readonly List<SensorReading> _sensors = [];
    private readonly List<FanReading> _fans = [];

    public string? CpuName { get; set; }
    public string? GpuName { get; set; }
    public string? MotherboardName { get; set; }
    public List<double> CpuCoreLoads { get; } = [];
    public List<double> CpuCoreTemperatures { get; } = [];
    public double? RamTotalMb { get; set; }
    public double? GpuMemoryTotalMb { get; set; }

    /// <summary>Records a metric if no higher-priority source already provided it. NaN / infinity are rejected.</summary>
    public bool TrySet(MetricId id, double? value, string source)
    {
        if (value is not { } v || double.IsNaN(v) || double.IsInfinity(v) || _metrics.ContainsKey(id)) return false;
        _metrics[id] = v;
        _sources[id] = source;
        return true;
    }

    public bool Has(MetricId id) => _metrics.ContainsKey(id);

    public void AddSensor(SensorReading reading) => _sensors.Add(reading);

    public void AddFan(FanReading fan)
    {
        if (_fans.Any(f => f.Id == fan.Id)) return;
        _fans.Add(fan);
    }

    public HardwareSnapshot Build(TimeSpan uptime) => new()
    {
        Timestamp = DateTimeOffset.Now,
        CpuName = CpuName,
        GpuName = GpuName,
        MotherboardName = MotherboardName,
        Metrics = new Dictionary<MetricId, double>(_metrics),
        MetricSources = new Dictionary<MetricId, string>(_sources),
        Sensors = _sensors.ToArray(),
        Fans = _fans.ToArray(),
        CpuCoreLoads = CpuCoreLoads.ToArray(),
        CpuCoreTemperatures = CpuCoreTemperatures.ToArray(),
        RamTotalMb = RamTotalMb,
        GpuMemoryTotalMb = GpuMemoryTotalMb,
        Uptime = uptime,
    };
}
