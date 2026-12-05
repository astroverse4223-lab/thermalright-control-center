using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TCC.Core.Sensors;

namespace TCC.HardwareMonitoring;

/// <summary>
/// Samples all sensor sources on a background loop and publishes merged snapshots. A source that throws is logged
/// and skipped for that cycle; it never stops monitoring. Sources are sampled in priority order and the first source
/// to provide a metric wins.
/// </summary>
public sealed class HardwareMonitor : IHardwareMonitor
{
    // Copy-on-write: replaced (never mutated) so other threads can enumerate it without locking.
    private volatile ISensorSource[] _sources;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private TimeSpan _interval = TimeSpan.FromSeconds(1);
    private volatile string[] _failedSources = [];

    public HardwareMonitor(IEnumerable<ISensorSource> sources, ILogger<HardwareMonitor>? logger = null)
    {
        _sources = sources.OrderBy(s => s.Priority).ToArray();
        _log = logger ?? NullLogger<HardwareMonitor>.Instance;
    }

    public HardwareSnapshot Current { get; private set; } = HardwareSnapshot.Empty;
    public MetricHistory History { get; } = new(capacity: 300);
    public event EventHandler<HardwareSnapshot>? Updated;
    public bool IsRunning => _loop is { IsCompleted: false };

    public TimeSpan Interval
    {
        get => _interval;
        set => _interval = value < TimeSpan.FromMilliseconds(250) ? TimeSpan.FromMilliseconds(250) : value;
    }

    public IReadOnlyList<SensorAvailabilityNote> AvailabilityNotes =>
        _sources.SelectMany(s => s.Notes)
            .Concat(_failedSources.Select(f => new SensorAvailabilityNote(f, "This sensor source failed to start and is disabled.", "See the application log for details.")))
            .ToList();

    public IReadOnlyList<string> SourceNames => _sources.Select(s => s.Name).ToList();

    public Task StartAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (IsRunning) return Task.CompletedTask;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = _cts.Token;
            _loop = Task.Factory.StartNew(() => RunAsync(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        }
        return Task.CompletedTask;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        foreach (var s in _sources)
        {
            try { s.Open(); }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Sensor source {Source} failed to open; it will be skipped", s.Name);
                _failedSources = [.. _failedSources, s.Name];
                _sources = _sources.Where(x => !ReferenceEquals(x, s)).ToArray();
            }
        }

        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            SampleOnce();
            var delay = Interval - (DateTime.UtcNow - started);
            try { await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.FromMilliseconds(50), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Samples every source once and publishes the result. Public for tests and on-demand refresh.</summary>
    public HardwareSnapshot SampleOnce()
    {
        var builder = new SnapshotBuilder();
        foreach (var source in _sources)
        {
            try { source.Sample(builder); }
            catch (Exception ex) { _log.LogDebug(ex, "Sensor source {Source} sample failed", source.Name); }
        }
        var snapshot = builder.Build(TimeSpan.FromMilliseconds(Environment.TickCount64));
        var metrics = new Dictionary<MetricId, double>(snapshot.Metrics) { [MetricId.Uptime] = snapshot.Uptime.TotalSeconds };
        snapshot = new HardwareSnapshot
        {
            Timestamp = snapshot.Timestamp, CpuName = snapshot.CpuName, GpuName = snapshot.GpuName, MotherboardName = snapshot.MotherboardName,
            Metrics = metrics, MetricSources = snapshot.MetricSources, Sensors = snapshot.Sensors, Fans = snapshot.Fans,
            CpuCoreLoads = snapshot.CpuCoreLoads, CpuCoreTemperatures = snapshot.CpuCoreTemperatures, RamTotalMb = snapshot.RamTotalMb,
            GpuMemoryTotalMb = snapshot.GpuMemoryTotalMb, Uptime = snapshot.Uptime,
        };

        Current = snapshot;
        History.Add(snapshot);
        try { Updated?.Invoke(this, snapshot); }
        catch (Exception ex) { _log.LogWarning(ex, "A hardware snapshot subscriber threw"); }
        return snapshot;
    }

    public async Task StopAsync()
    {
        Task? loop;
        lock (_gate)
        {
            _cts?.Cancel();
            loop = _loop;
        }
        if (loop is not null)
        {
            // Bounded: a sensor library stuck in initialization must never block application shutdown.
            try { await loop.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (TimeoutException) { _log.LogWarning("Hardware monitor loop did not stop within 3 s; abandoning it"); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        foreach (var s in _sources) s.Dispose();
        _cts?.Dispose();
    }
}
