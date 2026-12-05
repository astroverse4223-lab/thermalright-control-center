namespace TCC.FanControl;

/// <summary>Pure fan-curve math (unit-tested): interpolation, hysteresis, ramp limiting and safety floors.</summary>
public static class FanCurveEngine
{
    public const double PumpMinimumPercent = 60;

    /// <summary>Linear interpolation over the curve; clamps outside the defined range. Empty curve → 100 %.</summary>
    public static double Interpolate(IReadOnlyList<FanCurvePoint> points, double temperature)
    {
        if (points.Count == 0) return 100;
        var sorted = points.OrderBy(p => p.Temperature).ToList();
        if (temperature <= sorted[0].Temperature) return Clamp(sorted[0].Percent);
        if (temperature >= sorted[^1].Temperature) return Clamp(sorted[^1].Percent);
        for (var i = 1; i < sorted.Count; i++)
        {
            var a = sorted[i - 1];
            var b = sorted[i];
            if (temperature > b.Temperature) continue;
            var span = b.Temperature - a.Temperature;
            var t = span <= 0 ? 1 : (temperature - a.Temperature) / span;
            return Clamp(a.Percent + (b.Percent - a.Percent) * t);
        }
        return Clamp(sorted[^1].Percent);
    }

    /// <summary>Per-channel evaluation state (kept by the controller between ticks).</summary>
    public sealed class State
    {
        public double? Output { get; set; }
        public double? HysteresisTemperature { get; set; }
    }

    /// <summary>
    /// Computes the next duty for a channel.
    /// <list type="bullet">
    /// <item>Rising temperatures are followed immediately; falling ones only after dropping <see cref="FanCurve.Hysteresis"/> degrees.</item>
    /// <item>Increases toward 100 % are never ramp-limited above the emergency threshold.</item>
    /// <item>The result is never below the channel minimum (pumps: at least <see cref="PumpMinimumPercent"/>).</item>
    /// </list>
    /// </summary>
    public static double Next(FanCurve curve, double temperature, State state, double minimumPercent, bool isPump,
        double emergencyTemperature, TimeSpan elapsed)
    {
        var floor = Math.Max(minimumPercent, isPump ? PumpMinimumPercent : 0);
        if (temperature >= emergencyTemperature)
        {
            state.Output = 100;
            state.HysteresisTemperature = temperature;
            return 100;
        }

        // Hysteresis: track the temperature used for the curve; only move it down when it fell far enough.
        var effective = temperature;
        if (state.HysteresisTemperature is { } last && temperature < last && last - temperature < curve.Hysteresis)
            effective = last;
        state.HysteresisTemperature = effective;

        var target = Math.Max(floor, Interpolate(curve.Points, effective));
        if (state.Output is { } current)
        {
            var maxStep = Math.Max(1, curve.RampPercentPerSecond) * Math.Max(0.05, elapsed.TotalSeconds);
            // Never slow down the increase when getting hot: ramp limiting applies to decreases and small increases only.
            if (target < current) target = Math.Max(target, current - maxStep);
            else if (target - current > maxStep && temperature < emergencyTemperature - 10) target = current + maxStep;
        }
        target = Math.Clamp(target, floor, 100);
        state.Output = target;
        return target;
    }

    private static double Clamp(double v) => Math.Clamp(double.IsNaN(v) ? 100 : v, 0, 100);
}
