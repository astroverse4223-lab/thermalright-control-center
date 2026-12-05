using System.Text.Json;
using TCC.Core.Sensors;
using TCC.Lighting;
using TCC.Lighting.Segments;

namespace TCC.Integration.Tests;

/// <summary>Scrolling text through the real controller, on a clock the test drives.</summary>
public class ScrollingTextTests
{
    private const int TextPage = 4;
    private static readonly MagicQubeLayout Qube = new();

    private static FakeMonitor AllSensors() => new()
    {
        Current = FakeMonitor.Snapshot((MetricId.CpuTemperature, 40), (MetricId.GpuTemperature, 50), (MetricId.GpuLoad, 60), (MetricId.CpuLoad, 70)),
    };

    private static void AssertShows(LedFrame frame, string text, int step)
    {
        Assert.Equal(TextPage, frame.Page);
        Assert.Equal("Scrolling text", frame.PageName);
        Assert.Equal(Qube.Render(new SegmentInput { ScrollText = text, ScrollStep = step }, TextPage), frame.Lit);
    }

    [Fact]
    public async Task TextOnly_AdvancesOneCharacterPerStep_AndLoops()
    {
        var t = 0.0;
        var settings = new LedDeviceSettings { EnabledPages = [DisplayPage.TextPageId], ScrollText = "HI", ScrollSpeed = 2 };
        await using var c = new LedController(Qube, AllSensors(), settings, clockSeconds: () => t);

        // One pass = (2 characters + 2 cells) steps at 2 characters/s = 2 s.
        AssertShows(c.Tick(), "HI", 0);
        t = 0.49; AssertShows(c.Tick(), "HI", 0);
        t = 0.50; AssertShows(c.Tick(), "HI", 1);
        t = 1.20; AssertShows(c.Tick(), "HI", 2);
        t = 1.99; AssertShows(c.Tick(), "HI", 3);
        t = 2.00; AssertShows(c.Tick(), "HI", 0); // starts over
        t = 2.60; AssertShows(c.Tick(), "HI", 1);
    }

    [Fact]
    public async Task TextBetweenReadings_LastsOnePass_ThenTheRotationContinues()
    {
        var t = 0.0;
        var settings = new LedDeviceSettings { ScrollText = "GO", ScrollSpeed = 4, PageSeconds = 3 };
        await using var c = new LedController(Qube, AllSensors(), settings, clockSeconds: () => t);

        Assert.Equal(0, c.Tick().Page);
        t = 3; Assert.Equal(1, c.Tick().Page);
        t = 6; Assert.Equal(2, c.Tick().Page);
        t = 9; Assert.Equal(3, c.Tick().Page);
        t = 12; AssertShows(c.Tick(), "GO", 0);
        t = 12.99; AssertShows(c.Tick(), "GO", 3);   // one pass = 4 steps / 4 per s = 1 s, not PageSeconds
        t = 13; Assert.Equal(0, c.Tick().Page);
    }

    [Theory]
    [InlineData("")]
    [InlineData("    ")]
    public async Task WithoutAMessage_TheTextPageIsNeverShown_EvenWhenSkippingIsOff(string text)
    {
        var t = 0.0;
        var settings = new LedDeviceSettings { ScrollText = text, PageSeconds = 1, SkipUnavailablePages = false };
        await using var c = new LedController(Qube, AllSensors(), settings, clockSeconds: () => t);
        for (; t < 12; t += 0.5) Assert.NotEqual(TextPage, c.Tick().Page);
    }

    [Fact]
    public async Task NextPage_ReachesTheTextPage()
    {
        var t = 0.0;
        var settings = new LedDeviceSettings { EnabledPages = ["cpu-load", DisplayPage.TextPageId], ScrollText = "HI", PageSeconds = 60 };
        await using var c = new LedController(Qube, AllSensors(), settings, clockSeconds: () => t);
        Assert.Equal(3, c.Tick().Page);
        c.NextPage();
        AssertShows(c.Tick(), "HI", 0);
    }

    [Fact]
    public async Task ChangingTheMessage_TakesEffectOnTheNextFrame()
    {
        var t = 0.0;
        var settings = new LedDeviceSettings { EnabledPages = [DisplayPage.TextPageId], ScrollText = "HI", ScrollSpeed = 2 };
        await using var c = new LedController(Qube, AllSensors(), settings, clockSeconds: () => t);
        AssertShows(c.Tick(), "HI", 0);
        t = 0.6; AssertShows(c.Tick(), "HI", 1);
        settings.ScrollText = "YO";
        c.UpdateSettings(settings);
        AssertShows(c.Tick(), "YO", 1);
    }

    [Fact]
    public void Settings_AreNormalized_AndOldFilesGetDefaults()
    {
        var s = new LedDeviceSettings { ScrollText = "Café\nnight", ScrollSpeed = 0 };
        s.Normalize();
        Assert.Equal("Cafe night", s.ScrollText);
        Assert.Equal(0.5, s.ScrollSpeed);
        s.ScrollSpeed = 50; s.Normalize(); Assert.Equal(10, s.ScrollSpeed);
        s.ScrollSpeed = double.NaN; s.Normalize(); Assert.Equal(3, s.ScrollSpeed);

        // A settings file written by 0.9.0 has neither field; a hand-edited one may have null.
        var old = JsonSerializer.Deserialize<LedDeviceSettings>("""{"Brightness":80}""")!;
        Assert.Equal("", old.ScrollText);
        Assert.Equal(3, old.ScrollSpeed);
        var nulled = JsonSerializer.Deserialize<LedDeviceSettings>("""{"ScrollText":null}""")!;
        nulled.Normalize();
        Assert.Equal("", nulled.ScrollText);
    }
}
