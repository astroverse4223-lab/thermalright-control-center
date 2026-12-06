using TCC.Core.Sensors;

namespace TCC.Core.Tests;

public class MetricAveragerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 19, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Five = TimeSpan.FromSeconds(5);

    private static HardwareSnapshot At(double seconds, params (MetricId Id, double Value)[] metrics) => new()
    {
        Timestamp = T0.AddSeconds(seconds),
        CpuName = "Test CPU",
        Metrics = metrics.ToDictionary(m => m.Id, m => m.Value),
    };

    [Fact]
    public void AveragesTheSamplesOfTheLastWindow()
    {
        var a = new MetricAverager();
        double[] temps = [40, 50, 40, 50, 40, 60];
        HardwareSnapshot result = HardwareSnapshot.Empty;
        for (var i = 0; i < temps.Length; i++) result = a.Average(At(i, (MetricId.CpuTemperature, temps[i])), Five);
        // At t=5 the window holds t=1..5 (the sample from t=0 is 5 s old).
        Assert.Equal((50 + 40 + 50 + 40 + 60) / 5.0, result.Get(MetricId.CpuTemperature));
    }

    [Fact]
    public void TheSameSnapshotPolledAgain_CountsOnce()
    {
        var a = new MetricAverager();
        a.Average(At(0, (MetricId.CpuLoad, 0)), Five);
        var hundred = At(1, (MetricId.CpuLoad, 100));
        for (var i = 0; i < 20; i++) a.Average(hundred, Five); // the display ticks 20 times per monitor sample
        Assert.Equal(50, a.Average(hundred, Five).Get(MetricId.CpuLoad));
    }

    [Fact]
    public void ZeroWindow_ShowsEachReadingAsMeasured()
    {
        var a = new MetricAverager();
        a.Average(At(0, (MetricId.CpuTemperature, 30)), Five);
        var latest = At(1, (MetricId.CpuTemperature, 70));
        Assert.Same(latest, a.Average(latest, TimeSpan.Zero));
        // Switching averaging back on starts from fresh samples.
        Assert.Equal(70, a.Average(At(2, (MetricId.CpuTemperature, 70)), Five).Get(MetricId.CpuTemperature));
    }

    [Fact]
    public void AReadingThatDisappears_IsNotKeptAliveByOlderSamples()
    {
        var a = new MetricAverager();
        a.Average(At(0, (MetricId.CpuTemperature, 40), (MetricId.GpuTemperature, 50)), Five);
        var result = a.Average(At(1, (MetricId.GpuTemperature, 60)), Five);
        Assert.Null(result.Get(MetricId.CpuTemperature));
        Assert.Equal(55, result.Get(MetricId.GpuTemperature));
    }

    [Fact]
    public void AReadingThatAppears_AveragesOnlyTheSamplesThatHaveIt()
    {
        var a = new MetricAverager();
        a.Average(At(0, (MetricId.GpuLoad, 10)), Five);
        var result = a.Average(At(1, (MetricId.GpuLoad, 20), (MetricId.CpuTemperature, 45)), Five);
        Assert.Equal(45, result.Get(MetricId.CpuTemperature));
        Assert.Equal(15, result.Get(MetricId.GpuLoad));
    }

    [Fact]
    public void AfterTheClockGoesBack_OlderSamplesAreForgotten()
    {
        var a = new MetricAverager();
        a.Average(At(100, (MetricId.CpuTemperature, 90)), Five);
        Assert.Equal(40, a.Average(At(0, (MetricId.CpuTemperature, 40)), Five).Get(MetricId.CpuTemperature));
    }

    [Fact]
    public void KeepsEverythingElseFromTheNewestSnapshot()
    {
        var a = new MetricAverager();
        a.Average(At(0, (MetricId.CpuTemperature, 40)), Five);
        var latest = At(1, (MetricId.CpuTemperature, 50));
        var result = a.Average(latest, Five);
        Assert.Equal(latest.Timestamp, result.Timestamp);
        Assert.Equal("Test CPU", result.CpuName);
        Assert.Equal(50, latest.Get(MetricId.CpuTemperature)); // the monitor's snapshot is not modified
    }
}
