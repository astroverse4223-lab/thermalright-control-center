using TCC.Core.Color;
using TCC.Lighting;
using TCC.Lighting.Segments;
using TCC.Protocols.Led;

namespace TCC.Core.Tests;

public class EffectEngineTests
{
    private static readonly SegmentLayout Qube = new MagicQubeLayout();
    private static readonly SegmentInput Input = new() { CpuTemp = 42, CpuLoad = 37, GpuTemp = 55, GpuLoad = 12 };

    private static LedDeviceSettings Settings(LedEffectMode mode, Rgb? color = null, int brightness = 100, int zoneBrightness = 100,
        double speed = 1, bool showMetrics = true) => new()
    {
        Brightness = brightness,
        ShowMetrics = showMetrics,
        Global = new ZoneLighting { Mode = mode, Color = color ?? new Rgb(200, 100, 50), Brightness = zoneBrightness, Speed = speed },
    };

    [Fact]
    public void Static_ColorsLitLeds_AndBlanksUnlitLeds()
    {
        var frame = EffectEngine.Render(Qube, Settings(LedEffectMode.Static), Input, 0, 0);
        Assert.Equal(65, frame.Colors.Length);
        Assert.Equal(Qube.Render(Input, 0), frame.Lit);
        for (var i = 0; i < 65; i++)
            Assert.Equal(frame.Lit[i] ? new Rgb(200, 100, 50) : Rgb.Black, frame.Colors[i]);
        Assert.Equal("CPU temperature", frame.PageName);
    }

    [Fact]
    public void ShowMetricsOff_LightsEveryLed()
    {
        var frame = EffectEngine.Render(Qube, Settings(LedEffectMode.Static, showMetrics: false), Input, 0, 0);
        Assert.All(frame.Lit, Assert.True);
        Assert.All(frame.Colors, c => Assert.Equal(new Rgb(200, 100, 50), c));
        Assert.Equal("", frame.PageName); // no reading on the digits, so the UI must not name one
    }

    [Theory]
    [InlineData(0, "CPU temperature")]
    [InlineData(1, "GPU temperature")]
    [InlineData(2, "GPU load")]
    [InlineData(3, "CPU load")]
    [InlineData(4, "Scrolling text")]
    [InlineData(6, "GPU temperature")]
    public void PageName_NamesTheReadingOnTheDigits(int page, string expected) =>
        Assert.Equal(expected, EffectEngine.Render(Qube, Settings(LedEffectMode.Static), Input, 0, page).PageName);

    [Theory]
    [InlineData(100, 100, 200, 100, 50)]
    [InlineData(50, 100, 100, 50, 25)]
    [InlineData(100, 50, 100, 50, 25)]
    [InlineData(50, 50, 50, 25, 12)]
    [InlineData(0, 100, 0, 0, 0)]
    [InlineData(100, 0, 0, 0, 0)]
    public void Brightness_MasterTimesZone(int master, int zone, byte r, byte g, byte b)
    {
        var frame = EffectEngine.Render(Qube, Settings(LedEffectMode.Static, brightness: master, zoneBrightness: zone, showMetrics: false), Input, 0, 0);
        Assert.All(frame.Colors, c => Assert.Equal(new Rgb(r, g, b), c));
    }

    [Fact]
    public void Disabled_IsAllBlack_AndNothingLit()
    {
        var s = Settings(LedEffectMode.Static, Rgb.White);
        s.Enabled = false;
        var frame = EffectEngine.Render(Qube, s, Input, 12.3, 1);
        Assert.All(frame.Colors, c => Assert.Equal(Rgb.Black, c));
        Assert.All(frame.Lit, Assert.False);
        Assert.Equal("", frame.PageName);
    }

    [Fact]
    public void OffMode_IsAllBlack()
    {
        var frame = EffectEngine.Render(Qube, Settings(LedEffectMode.Off, Rgb.White, showMetrics: false), Input, 3.7, 0);
        Assert.All(frame.Colors, c => Assert.Equal(Rgb.Black, c));
    }

    [Theory]
    [InlineData(LedEffectMode.Static)]
    [InlineData(LedEffectMode.Breathing)]
    [InlineData(LedEffectMode.ColorCycle)]
    [InlineData(LedEffectMode.Rainbow)]
    [InlineData(LedEffectMode.TemperatureLinked)]
    [InlineData(LedEffectMode.LoadLinked)]
    public void Render_IsDeterministicForAGivenTime(LedEffectMode mode)
    {
        foreach (var layout in SegmentLayouts.Every)
        {
            var s = Settings(mode, showMetrics: true);
            var a = EffectEngine.Render(layout, s, Input, 1.234, 0);
            var b = EffectEngine.Render(layout, s, Input, 1.234, 0);
            Assert.Equal(a.Colors, b.Colors);
            Assert.Equal(a.Lit, b.Lit);
            Assert.Equal(layout.LedCount, a.Colors.Length);
        }
    }

    [Theory]
    [InlineData(LedEffectMode.Breathing)]
    [InlineData(LedEffectMode.ColorCycle)]
    [InlineData(LedEffectMode.Rainbow)]
    public void AnimatedModes_ChangeOverTime(LedEffectMode mode)
    {
        var s = Settings(mode, showMetrics: false);
        var a = EffectEngine.Render(Qube, s, Input, 0.0, 0);
        var b = EffectEngine.Render(Qube, s, Input, 0.7, 0);
        Assert.NotEqual(a.Colors, b.Colors);
    }

    [Fact]
    public void Breathing_RangesFrom20PercentToFull()
    {
        var z = new ZoneLighting { Mode = LedEffectMode.Breathing, Color = new Rgb(200, 100, 50) };
        Assert.Equal(new Rgb(40, 20, 10), EffectEngine.ColorFor(z, 0, 0, Input));
        Assert.Equal(new Rgb(200, 100, 50), EffectEngine.ColorFor(z, EffectEngine.BreathingPeriod / 2, 0, Input));
        Assert.Equal(new Rgb(40, 20, 10), EffectEngine.ColorFor(z, EffectEngine.BreathingPeriod, 0, Input));
        // Speed doubles the rate.
        z.Speed = 2;
        Assert.Equal(new Rgb(200, 100, 50), EffectEngine.ColorFor(z, EffectEngine.BreathingPeriod / 4, 0, Input));
    }

    [Fact]
    public void Speed_IsClampedToSupportedRange()
    {
        var fast = new ZoneLighting { Mode = LedEffectMode.Rainbow, Speed = 100 };
        var max = new ZoneLighting { Mode = LedEffectMode.Rainbow, Speed = 4 };
        var slow = new ZoneLighting { Mode = LedEffectMode.Rainbow, Speed = 0 };
        var min = new ZoneLighting { Mode = LedEffectMode.Rainbow, Speed = 0.25 };
        Assert.Equal(EffectEngine.ColorFor(max, 1.1, 0, Input), EffectEngine.ColorFor(fast, 1.1, 0, Input));
        Assert.Equal(EffectEngine.ColorFor(min, 1.1, 0, Input), EffectEngine.ColorFor(slow, 1.1, 0, Input));
    }

    [Fact]
    public void Rainbow_SpreadsBorderAcrossTheSpectrum()
    {
        var frame = EffectEngine.Render(Qube, Settings(LedEffectMode.Rainbow, showMetrics: false), Input, 0, 0);
        Assert.Equal(new Rgb(255, 0, 0), frame.Colors[50]);  // first border LED: hue 0
        Assert.Equal(new Rgb(0, 255, 0), frame.Colors[55]);  // 5/15 of the way: hue 120
        Assert.Equal(new Rgb(0, 0, 255), frame.Colors[60]);  // 10/15: hue 240
        // A digit is a single color group: all its LEDs share one color.
        Assert.Single(MagicQubeLayout.LeftDigit.Select(i => frame.Colors[i]).Distinct());
    }

    [Theory]
    [InlineData(null, 1, 2, 3)]         // unavailable → zone color
    [InlineData(10.0, 0, 255, 255)]
    [InlineData(30.0, 0, 255, 255)]
    [InlineData(50.0, 0, 255, 0)]
    [InlineData(60.0, 127, 255, 0)]
    [InlineData(70.0, 255, 255, 0)]
    [InlineData(100.0, 255, 0, 0)]
    [InlineData(130.0, 255, 0, 0)]
    public void TemperatureLinked_FollowsGradient(double? temp, byte r, byte g, byte b)
    {
        var z = new ZoneLighting { Mode = LedEffectMode.TemperatureLinked, Color = new Rgb(1, 2, 3), LinkedSource = LinkedSource.Gpu };
        var input = new SegmentInput { GpuTemp = temp, CpuTemp = 99 };
        Assert.Equal(new Rgb(r, g, b), EffectEngine.ColorFor(z, 5, 0, input));
    }

    [Fact]
    public void LoadLinked_UsesSelectedSource()
    {
        var z = new ZoneLighting { Mode = LedEffectMode.LoadLinked, LinkedSource = LinkedSource.Cpu };
        Assert.Equal(new Rgb(0, 255, 255), EffectEngine.ColorFor(z, 0, 0, new SegmentInput { CpuLoad = 5, GpuLoad = 100 }));
        z.LinkedSource = LinkedSource.Gpu;
        Assert.Equal(new Rgb(255, 0, 0), EffectEngine.ColorFor(z, 0, 0, new SegmentInput { CpuLoad = 5, GpuLoad = 100 }));
    }

    [Fact]
    public void PerZone_OverridesGlobalForThatZoneOnly()
    {
        var s = Settings(LedEffectMode.Static, new Rgb(10, 20, 30), showMetrics: false);
        s.PerZone = true;
        s.Zones["border"] = new ZoneLighting { Mode = LedEffectMode.Static, Color = new Rgb(0, 0, 255), Brightness = 100 };
        var frame = EffectEngine.Render(Qube, s, Input, 0, 0);
        Assert.All(MagicQubeLayout.Border, i => Assert.Equal(new Rgb(0, 0, 255), frame.Colors[i]));
        Assert.All(MagicQubeLayout.LeftDigit, i => Assert.Equal(new Rgb(10, 20, 30), frame.Colors[i]));

        s.PerZone = false; // per-zone entries are ignored when not enabled
        frame = EffectEngine.Render(Qube, s, Input, 0, 0);
        Assert.All(frame.Colors, c => Assert.Equal(new Rgb(10, 20, 30), c));
    }

    [Fact]
    public void Settings_NormalizeAndClone()
    {
        var s = new LedDeviceSettings { Brightness = 300, PageSeconds = double.NaN, MemoryRatio = 3 };
        s.Global.Brightness = -5;
        s.Global.Speed = double.NaN;
        s.Zones["x"] = new ZoneLighting { Speed = 99, Brightness = 101 };
        s.Normalize();
        Assert.Equal(100, s.Brightness);
        Assert.Equal(3, s.PageSeconds);
        Assert.Equal(2, s.MemoryRatio);
        Assert.Equal(0, s.Global.Brightness);
        Assert.Equal(1, s.Global.Speed);
        Assert.Equal(4, s.Zones["x"].Speed);
        Assert.Equal(100, s.Zones["x"].Brightness);

        var clone = s.Clone();
        clone.Global.Color = new Rgb(9, 9, 9);
        clone.Zones["x"].Brightness = 1;
        clone.EnabledPages.Add("cpu-temp");
        Assert.NotEqual(new Rgb(9, 9, 9), s.Global.Color);
        Assert.Equal(100, s.Zones["x"].Brightness);
        Assert.Empty(s.EnabledPages);
    }

    [Fact]
    public void EveryLayout_RendersEveryModeWithoutError()
    {
        foreach (var layout in SegmentLayouts.Every)
        foreach (var mode in Enum.GetValues<LedEffectMode>())
        {
            var frame = EffectEngine.Render(layout, Settings(mode), new SegmentInput(), 2.5, 1);
            Assert.Equal(layout.LedCount, frame.Colors.Length);
            for (var i = 0; i < frame.Colors.Length; i++)
                if (!frame.Lit[i]) Assert.Equal(Rgb.Black, frame.Colors[i]);
        }
        Assert.NotNull(LedModelRegistry.Styles); // touch the registry so layouts and registry stay in sync
    }
}
