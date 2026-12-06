namespace TCC.Core.Sensors;

/// <summary>
/// Averages each metric over the snapshots of the last few seconds, so a display shows a steady value instead of every
/// one-second swing (an Intel CPU's package temperature can move several degrees between two samples). Only metrics in
/// the newest snapshot appear in the result: a reading that has become unavailable is not kept alive by older samples.
/// Thread-safe.
/// </summary>
public sealed class MetricAverager
{
    /// <summary>Upper bound on remembered snapshots, whatever the window and sampling interval.</summary>
    private const int MaxSamples = 600;

    private readonly List<HardwareSnapshot> _samples = [];

    /// <param name="latest">The newest snapshot. Passing the same snapshot again (the display polls faster than the monitor samples) counts it once.</param>
    /// <param name="window">Snapshots younger than this, by their timestamps, are averaged. Zero or less = no averaging.</param>
    public HardwareSnapshot Average(HardwareSnapshot latest, TimeSpan window)
    {
        lock (_samples)
        {
            if (window <= TimeSpan.Zero || latest.Metrics.Count == 0)
            {
                _samples.Clear();
                return latest;
            }
            if (_samples.Count == 0 || !ReferenceEquals(_samples[^1], latest)) _samples.Add(latest);
            // Also forget samples "from the future", which a clock change can leave behind.
            _samples.RemoveAll(s => s.Timestamp > latest.Timestamp || latest.Timestamp - s.Timestamp >= window);
            if (_samples.Count > MaxSamples) _samples.RemoveRange(0, _samples.Count - MaxSamples);
            if (_samples.Count <= 1) return latest;

            var averaged = new Dictionary<MetricId, double>(latest.Metrics.Count);
            foreach (var id in latest.Metrics.Keys)
            {
                double sum = 0;
                var n = 0;
                foreach (var s in _samples)
                {
                    if (s.Metrics.TryGetValue(id, out var v)) { sum += v; n++; }
                }
                averaged[id] = n > 0 ? sum / n : latest.Metrics[id];
            }
            return latest.WithMetrics(averaged);
        }
    }
}
