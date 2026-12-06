namespace TCC.Core.Sensors;

/// <summary>
/// Turns one-second sensor samples into values that are calm enough for a glanceable display. A CPU's package
/// temperature can spike 20 °C for a second whenever a program starts and fall straight back; shown raw, the digits
/// jump on every sample. Each metric is smoothed exponentially (the time constant is how long a lasting change takes
/// to show about two thirds of its size), and the shown value only moves once the smoothed value is <see cref="DeadBand"/>
/// away from it, then to the nearest whole number. A brief spike moves the display by a degree or two; a lasting change
/// is followed within a few time constants. The band is under one unit so the display always settles back on the
/// nearest whole number: with a full unit it could stay one degree off after a spike.
/// Only metrics in the newest snapshot appear in the result: a reading that has become unavailable is not kept
/// alive by older samples. Counters such as <see cref="MetricId.Uptime"/> pass through unchanged. Thread-safe.
/// </summary>
public sealed class MetricSmoother
{
    /// <summary>How far, in the metric's unit, the smoothed value must move from the shown value before it changes.</summary>
    public const double DeadBand = 0.75;

    private readonly Dictionary<MetricId, (double Smoothed, double Shown)> _state = [];
    private HardwareSnapshot? _last;
    private HardwareSnapshot? _result;

    /// <param name="latest">The newest snapshot. Passing the same snapshot again (the display polls faster than the monitor samples) counts it once.</param>
    /// <param name="timeConstant">Zero or less = no smoothing: every reading as measured.</param>
    public HardwareSnapshot Smooth(HardwareSnapshot latest, TimeSpan timeConstant)
    {
        lock (_state)
        {
            if (timeConstant <= TimeSpan.Zero || latest.Metrics.Count == 0)
            {
                Reset();
                return latest;
            }
            if (ReferenceEquals(latest, _last) && _result is not null) return _result;

            var elapsed = _last is null ? 0 : (latest.Timestamp - _last.Timestamp).TotalSeconds;
            if (elapsed < 0) { Reset(); elapsed = 0; } // the clock went back: start again from this sample
            var weight = 1 - Math.Exp(-elapsed / timeConstant.TotalSeconds);

            var shown = new Dictionary<MetricId, double>(latest.Metrics.Count);
            foreach (var (id, value) in latest.Metrics)
            {
                if (id == MetricId.Uptime) { shown[id] = value; continue; }
                (double Smoothed, double Shown) s;
                if (!_state.TryGetValue(id, out s))
                {
                    s = (value, Whole(value)); // first sample of this metric: show it as measured
                }
                else
                {
                    var smoothed = s.Smoothed + (value - s.Smoothed) * weight;
                    s = (smoothed, Math.Abs(smoothed - s.Shown) >= DeadBand ? Whole(smoothed) : s.Shown);
                }
                _state[id] = s;
                shown[id] = s.Shown;
            }
            foreach (var gone in _state.Keys.Where(k => !latest.Metrics.ContainsKey(k)).ToList()) _state.Remove(gone);

            _last = latest;
            _result = latest.WithMetrics(shown);
            return _result;
        }
    }

    private static double Whole(double v) => Math.Round(v, MidpointRounding.AwayFromZero);

    private void Reset()
    {
        _state.Clear();
        _last = null;
        _result = null;
    }
}
