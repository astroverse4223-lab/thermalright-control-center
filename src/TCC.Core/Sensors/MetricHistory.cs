namespace TCC.Core.Sensors;

/// <summary>Fixed-size ring buffer of recent metric values, for graphs. Thread-safe.</summary>
public sealed class MetricHistory(int capacity)
{
    private readonly Dictionary<MetricId, Queue<double>> _series = new();
    private readonly object _gate = new();
    private DateTimeOffset _lastTimestamp = DateTimeOffset.MinValue;

    public int Capacity { get; } = capacity;

    /// <summary>Adds every available metric of a snapshot. A snapshot that was already added is ignored.</summary>
    public void Add(HardwareSnapshot snapshot)
    {
        lock (_gate)
        {
            if (snapshot.Timestamp == _lastTimestamp) return;
            _lastTimestamp = snapshot.Timestamp;
            foreach (var (id, value) in snapshot.Metrics)
            {
                if (!_series.TryGetValue(id, out var q)) _series[id] = q = new Queue<double>(Capacity);
                if (q.Count == Capacity) q.Dequeue();
                q.Enqueue(value);
            }
        }
    }

    public double[] Get(MetricId id, int maxPoints = int.MaxValue)
    {
        lock (_gate)
        {
            if (!_series.TryGetValue(id, out var q)) return [];
            var all = q.ToArray();
            return all.Length <= maxPoints ? all : all[^maxPoints..];
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _series.Clear();
            _lastTimestamp = DateTimeOffset.MinValue;
        }
    }
}
