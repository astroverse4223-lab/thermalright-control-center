using TCC.Core.Sensors;

namespace TCC.Core.Tests;

public class MetricSmootherTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 19, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AppDefault = TimeSpan.FromSeconds(15);

    /// <summary>
    /// CPU package temperature of an i9-9900K in everyday use, one sample per second for 90 s, recorded with
    /// <c>tcc-diag sensor-log</c> on 2026-12-05 after the owner reported the digits "jumping around".
    /// </summary>
    private static readonly double[] RecordedCpuPackage =
    [
        54, 41, 55, 40, 51, 51, 58, 48, 50, 39, 45, 50, 46, 39, 41, 41, 39, 40, 50, 52, 40, 50, 58, 42, 49, 39, 39, 39, 38, 46,
        39, 39, 43, 38, 46, 52, 53, 43, 46, 42, 58, 40, 40, 39, 45, 42, 43, 42, 39, 40, 40, 45, 60, 40, 63, 55, 44, 38, 43, 43,
        51, 55, 42, 53, 52, 54, 44, 52, 65, 55, 40, 55, 42, 39, 40, 41, 41, 39, 39, 41, 41, 46, 51, 39, 40, 39, 46, 39, 41, 42,
    ];

    private static HardwareSnapshot At(double seconds, params (MetricId Id, double Value)[] metrics) => new()
    {
        Timestamp = T0.AddSeconds(seconds),
        CpuName = "Test CPU",
        Metrics = metrics.ToDictionary(m => m.Id, m => m.Value),
    };

    private static List<double> Shown(MetricSmoother smoother, IEnumerable<double> celsius, TimeSpan timeConstant) =>
        celsius.Select((v, i) => smoother.Smooth(At(i, (MetricId.CpuTemperature, v)), timeConstant).Get(MetricId.CpuTemperature)!.Value).ToList();

    [Fact]
    public void TheRecordedJumpyTemperature_ChangesRarely_AndOnlyByADegreeOrTwo()
    {
        var shown = Shown(new MetricSmoother(), RecordedCpuPackage, AppDefault);
        var changes = shown.Zip(shown.Skip(1), (a, b) => Math.Abs(b - a)).Where(d => d > 0).ToList();
        // Raw, the digits changed on 78 of 89 seconds, by up to 23 °C.
        Assert.InRange(changes.Count, 1, 30);
        Assert.All(changes, d => Assert.InRange(d, 1, 2));
        // It still shows the real range of the trend, not a constant.
        Assert.InRange(shown.Skip(10).Min(), 42, 46);
        Assert.InRange(shown.Skip(10).Max(), 48, 52);
        Assert.All(shown, v => Assert.Equal(Math.Round(v), v)); // whole degrees
    }

    [Fact]
    public void AOneSecondSpike_MovesTheDisplayByAtMostTwoDegrees()
    {
        double[] temps = [.. Enumerable.Repeat(40.0, 20), 65, .. Enumerable.Repeat(40.0, 30)];
        var shown = Shown(new MetricSmoother(), temps, Ten);
        Assert.InRange(shown.Max(), 40, 42);
        Assert.Equal(40, shown[^1]);
    }

    [Fact]
    public void ALastingChange_IsFollowed_InSmallSteps()
    {
        double[] temps = [.. Enumerable.Repeat(40.0, 5), .. Enumerable.Repeat(70.0, 40)];
        var shown = Shown(new MetricSmoother(), temps, Ten);
        Assert.InRange(shown[5 + 10], 56, 62);  // about two thirds of the way after one time constant
        Assert.InRange(shown[^1], 68, 70);       // there after four
        Assert.All(shown.Zip(shown.Skip(1), (a, b) => b - a), d => Assert.InRange(d, 0, 3));
    }

    [Fact]
    public void ReadingsHoveringAroundAWholeDegree_DoNotFlicker()
    {
        var shown = Shown(new MetricSmoother(), Enumerable.Range(0, 60).Select(i => i % 2 == 0 ? 45.4 : 45.6), TimeSpan.FromSeconds(1));
        Assert.Single(shown.Distinct());
    }

    [Fact]
    public void TheSameSnapshotPolledAgain_CountsOnce()
    {
        var s = new MetricSmoother();
        s.Smooth(At(0, (MetricId.CpuLoad, 0)), Ten);
        var hundred = At(1, (MetricId.CpuLoad, 100));
        var first = s.Smooth(hundred, Ten);
        for (var i = 0; i < 20; i++) Assert.Same(first, s.Smooth(hundred, Ten)); // the display ticks 20 times per sample
        Assert.Equal(10, first.Get(MetricId.CpuLoad)); // 100 × (1 − e^(−1/10)) ≈ 9.5 → 10
    }

    [Fact]
    public void Off_ShowsEachReadingAsMeasured_AndStartsAfreshWhenTurnedOnAgain()
    {
        var s = new MetricSmoother();
        s.Smooth(At(0, (MetricId.CpuTemperature, 30)), Ten);
        var latest = At(1, (MetricId.CpuTemperature, 70.4));
        Assert.Same(latest, s.Smooth(latest, TimeSpan.Zero));
        Assert.Equal(71, s.Smooth(At(2, (MetricId.CpuTemperature, 70.6)), Ten).Get(MetricId.CpuTemperature));
    }

    [Fact]
    public void AReadingThatDisappears_IsGone_AndStartsFreshWhenItReturns()
    {
        var s = new MetricSmoother();
        s.Smooth(At(0, (MetricId.CpuTemperature, 40), (MetricId.GpuTemperature, 50)), Ten);
        Assert.Null(s.Smooth(At(1, (MetricId.GpuTemperature, 50)), Ten).Get(MetricId.CpuTemperature));
        Assert.Equal(80, s.Smooth(At(2, (MetricId.CpuTemperature, 80), (MetricId.GpuTemperature, 50)), Ten).Get(MetricId.CpuTemperature));
    }

    [Fact]
    public void AfterTheClockGoesBack_ItStartsAgainFromTheNewSample()
    {
        var s = new MetricSmoother();
        s.Smooth(At(100, (MetricId.CpuTemperature, 90)), Ten);
        Assert.Equal(40, s.Smooth(At(0, (MetricId.CpuTemperature, 40)), Ten).Get(MetricId.CpuTemperature));
    }

    [Fact]
    public void Counters_AreNotSmoothed_AndTheRestOfTheSnapshotIsKept()
    {
        var s = new MetricSmoother();
        s.Smooth(At(0, (MetricId.Uptime, 1000), (MetricId.CpuTemperature, 40)), Ten);
        var latest = At(1, (MetricId.Uptime, 1001), (MetricId.CpuTemperature, 60));
        var result = s.Smooth(latest, Ten);
        Assert.Equal(1001, result.Get(MetricId.Uptime));
        Assert.Equal(latest.Timestamp, result.Timestamp);
        Assert.Equal("Test CPU", result.CpuName);
        Assert.Equal(60, latest.Get(MetricId.CpuTemperature)); // the monitor's snapshot is not modified
    }
}
