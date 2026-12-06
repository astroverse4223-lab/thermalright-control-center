using TCC.Core.Sensors;
using TCC.Lighting;
using TCC.Lighting.Segments;

namespace TCC.Integration.Tests;

/// <summary>Which reading the Magic Qube's digits show over time, through the real controller on a test clock.</summary>
public class PageRotationTests
{
    private static readonly MagicQubeLayout Qube = new();

    private static FakeMonitor Sensors(bool cpuTemperature = true) => new()
    {
        Current = cpuTemperature
            ? FakeMonitor.Snapshot((MetricId.CpuTemperature, 40), (MetricId.GpuTemperature, 50), (MetricId.GpuLoad, 60), (MetricId.CpuLoad, 70))
            : FakeMonitor.Snapshot((MetricId.GpuTemperature, 50), (MetricId.GpuLoad, 60), (MetricId.CpuLoad, 70)),
    };

    private static int[] PagesOver(LedController c, Action<double> setTime, double seconds)
    {
        var pages = new List<int>();
        for (var t = 0.0; t <= seconds; t += 0.5) { setTime(t); pages.Add(c.Tick().Page); }
        return pages.Distinct().ToArray();
    }

    [Fact]
    public async Task OnlyOnePageTicked_StaysOnIt()
    {
        var t = 0.0;
        var settings = new LedDeviceSettings { EnabledPages = ["cpu-temp"], PageSeconds = 3, ScrollText = "Dave" };
        await using var c = new LedController(Qube, Sensors(), settings, clockSeconds: () => t);
        Assert.Equal([0], PagesOver(c, v => t = v, 60));
    }

    [Theory]
    [InlineData("cpu-temp", 0)]
    [InlineData("gpu-temp", 1)]
    [InlineData("gpu-load", 2)]
    [InlineData("cpu-load", 3)]
    public async Task FixedPage_StaysOnThatPage_WhateverIsTicked(string id, int index)
    {
        var t = 0.0;
        var settings = new LedDeviceSettings { FixedPage = id, PageSeconds = 1, ScrollText = "Dave" };
        await using var c = new LedController(Qube, Sensors(), settings, clockSeconds: () => t);
        Assert.Equal([index], PagesOver(c, v => t = v, 60));
        c.NextPage();
        t = 61; Assert.Equal(index, c.Tick().Page);
    }

    [Fact]
    public async Task FixedPage_StaysEvenWhenItsSensorIsUnavailable()
    {
        var t = 0.0;
        var settings = new LedDeviceSettings { FixedPage = "cpu-temp", SkipUnavailablePages = true };
        await using var c = new LedController(Qube, Sensors(cpuTemperature: false), settings, clockSeconds: () => t);
        Assert.Equal([0], PagesOver(c, v => t = v, 20));
    }

    [Fact]
    public async Task FixedTextPage_ScrollsTheMessageAgainAndAgain()
    {
        var t = 0.0;
        var settings = new LedDeviceSettings { FixedPage = DisplayPage.TextPageId, ScrollText = "HI", ScrollSpeed = 2 };
        await using var c = new LedController(Qube, Sensors(), settings, clockSeconds: () => t);

        // One pass = (2 characters + 2 cells) steps at 2 characters/s = 2 s, then it starts over on the same page.
        Lit(c.Tick(), 0);
        t = 1.5; Lit(c.Tick(), 3);
        t = 2.0; Lit(c.Tick(), 0);
        t = 3.0; Lit(c.Tick(), 2);
        t = 30; Assert.Equal(4, c.Tick().Page);

        void Lit(LedFrame frame, int step)
        {
            Assert.Equal(4, frame.Page);
            Assert.Equal(Qube.Render(new SegmentInput { ScrollText = "HI", ScrollStep = step }, 4), frame.Lit);
        }
    }

    [Fact]
    public async Task FixedPage_TheLayoutDoesNotHave_RotatesAsUsual()
    {
        var t = 0.0;
        var settings = new LedDeviceSettings { FixedPage = "no-such-page", PageSeconds = 3 };
        await using var c = new LedController(Qube, Sensors(), settings, clockSeconds: () => t);
        Assert.Equal([0, 1, 2, 3], PagesOver(c, v => t = v, 11));
    }

    [Fact]
    public async Task ChoosingRotateAgain_ResumesTheRotation()
    {
        var t = 0.0;
        var settings = new LedDeviceSettings { FixedPage = "gpu-load", PageSeconds = 3 };
        await using var c = new LedController(Qube, Sensors(), settings, clockSeconds: () => t);
        Assert.Equal(2, c.Tick().Page);
        settings.FixedPage = "";
        c.UpdateSettings(settings);
        t = 3; Assert.Equal(3, c.Tick().Page);
        t = 6; Assert.Equal(0, c.Tick().Page);
    }

    [Fact]
    public void FixedPage_SurvivesCloneAndNormalize()
    {
        var s = new LedDeviceSettings { FixedPage = " gpu-temp " };
        s.Normalize();
        Assert.Equal("gpu-temp", s.Clone().FixedPage);
        var missing = new LedDeviceSettings { FixedPage = null! };
        missing.Normalize();
        Assert.Equal("", missing.FixedPage);
    }
}

/// <summary>The digits show readings smoothed over <see cref="LedDeviceSettings.ReadingSmoothing"/>.</summary>
public class DigitSmoothingTests
{
    private static readonly MagicQubeLayout Qube = new();
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 19, 0, 0, TimeSpan.Zero);

    private static HardwareSnapshot CpuAt(double seconds, double celsius) => new()
    {
        Timestamp = T0.AddSeconds(seconds),
        Metrics = new Dictionary<MetricId, double> { [MetricId.CpuTemperature] = celsius },
    };

    private static bool[] Shows(double celsius) => Qube.Render(new SegmentInput { CpuTemp = celsius }, 0);

    [Fact]
    public async Task ASpikeOnTheCpuTemperature_BarelyMovesTheDigits()
    {
        var monitor = new FakeMonitor();
        var settings = new LedDeviceSettings { FixedPage = "cpu-temp" }; // default smoothing
        await using var c = new LedController(Qube, monitor, settings, clockSeconds: () => 0);
        double[] samples = [41, 41, 41, 64, 41, 41];
        var frames = new List<bool[]>();
        for (var i = 0; i < samples.Length; i++)
        {
            monitor.Current = CpuAt(i, samples[i]);
            for (var tick = 0; tick < 20; tick++) frames.Add(c.Tick().Lit); // one second of display frames per sample
        }
        Assert.All(frames, f => Assert.True(f.SequenceEqual(Shows(41)) || f.SequenceEqual(Shows(42)) || f.SequenceEqual(Shows(43))));
    }

    [Fact]
    public async Task SmoothingOff_ShowsTheLatestSample()
    {
        var monitor = new FakeMonitor();
        var settings = new LedDeviceSettings { FixedPage = "cpu-temp", ReadingSmoothing = 0 };
        await using var c = new LedController(Qube, monitor, settings, clockSeconds: () => 0);
        monitor.Current = CpuAt(0, 41); c.Tick();
        monitor.Current = CpuAt(1, 57);
        Assert.Equal(Shows(57), c.Tick().Lit);
    }

    [Theory]
    [InlineData(CpuTemperatureReading.Motherboard, true, 37)]
    [InlineData(CpuTemperatureReading.Motherboard, false, 47)] // a board without the socket sensor: the package reading
    [InlineData(CpuTemperatureReading.Package, true, 47)]
    [InlineData(CpuTemperatureReading.CoreAverage, true, 41)]
    [InlineData(CpuTemperatureReading.CoreAverage, false, 47)] // a CPU without core sensors: the package reading
    public async Task TheChosenCpuTemperatureReading_IsShown(CpuTemperatureReading reading, bool hasOtherReadings, double shown)
    {
        var metrics = new Dictionary<MetricId, double> { [MetricId.CpuTemperature] = 47 };
        if (hasOtherReadings)
        {
            metrics[MetricId.CpuCoreAverageTemperature] = 41;
            metrics[MetricId.MotherboardCpuTemperature] = 37;
        }
        var monitor = new FakeMonitor { Current = new HardwareSnapshot { Timestamp = T0, Metrics = metrics } };
        var settings = new LedDeviceSettings { FixedPage = "cpu-temp", CpuTemperature = reading };
        await using var c = new LedController(Qube, monitor, settings, clockSeconds: () => 0);
        Assert.Equal(Shows(shown), c.Tick().Lit);
    }

    [Fact]
    public void TheCpuTemperatureReading_IsSavedByName_AndDefaultsToTheMotherboardSensor()
    {
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
        var json = System.Text.Json.JsonSerializer.Serialize(new LedDeviceSettings { CpuTemperature = CpuTemperatureReading.CoreAverage }, options);
        Assert.Contains("\"cpuReading\":\"CoreAverage\"", json);
        Assert.Equal(CpuTemperatureReading.CoreAverage, System.Text.Json.JsonSerializer.Deserialize<LedDeviceSettings>(json, options)!.CpuTemperature);
        Assert.Equal(CpuTemperatureReading.Motherboard, new LedDeviceSettings().CpuTemperature);
    }

    [Fact]
    public void TheReadingKeyFromTestBuilds_IsIgnored()
    {
        // 0.9.4 test builds wrote "cpuTemperature" with the package as default; everyone starts on the motherboard sensor.
        var s = System.Text.Json.JsonSerializer.Deserialize<LedDeviceSettings>("{\"cpuTemperature\":\"Package\"}",
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal(CpuTemperatureReading.Motherboard, s.CpuTemperature);
    }

    [Fact]
    public void SettingsFiles_FromBefore_GetTheDefaultSmoothing()
    {
        // 0.9.3 wrote "smoothingSeconds" (a plain 5 s average); it is ignored.
        var s = System.Text.Json.JsonSerializer.Deserialize<LedDeviceSettings>("{\"pageSeconds\":30,\"smoothingSeconds\":5}",
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        s.Normalize();
        Assert.Equal(15, s.ReadingSmoothing);
    }
}
