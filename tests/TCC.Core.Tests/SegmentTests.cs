using TCC.Lighting.Segments;
using TCC.Protocols.Led;

namespace TCC.Core.Tests;

public class SevenSegmentTests
{
    // Reference glyphs (segments a..g): independent restatement of the standard 7-segment font.
    [Theory]
    [InlineData('0', "abcdef")]
    [InlineData('1', "bc")]
    [InlineData('2', "abdeg")]
    [InlineData('3', "abcdg")]
    [InlineData('4', "bcfg")]
    [InlineData('5', "acdfg")]
    [InlineData('6', "acdefg")]
    [InlineData('7', "abc")]
    [InlineData('8', "abcdefg")]
    [InlineData('9', "abcdfg")]
    [InlineData('-', "g")]
    [InlineData(' ', "")]
    [InlineData('C', "adef")]
    [InlineData('c', "adef")]
    [InlineData('F', "aefg")]
    [InlineData('?', "")]
    public void Encode_LightsExactlyTheGlyphSegments(char c, string segments)
    {
        int[] leds = [10, 11, 12, 13, 14, 15, 16]; // a..g
        var mask = new bool[20];
        SevenSegment.Encode(c, leds, mask);
        for (var i = 0; i < 7; i++)
            Assert.Equal(segments.Contains("abcdefg"[i]), mask[leds[i]]);
        Assert.Equal(segments.Length, mask.Count(m => m));
    }

    [Fact]
    public void Encode13_DigitsUseDistinctPatterns_AndDashIsMiddleBar()
    {
        var patterns = new HashSet<string>();
        foreach (var c in "0123456789")
        {
            var mask = new bool[13];
            SevenSegment.Encode13(c, SevenSegment.Range(0, 13), mask);
            Assert.Contains(true, mask);
            patterns.Add(new string(mask.Select(m => m ? '1' : '0').ToArray()));
        }
        Assert.Equal(10, patterns.Count);

        var eight = new bool[13];
        SevenSegment.Encode13('8', SevenSegment.Range(0, 13), eight);
        Assert.All(eight, Assert.True);

        var dash = new bool[13];
        SevenSegment.Encode13('-', SevenSegment.Range(0, 13), dash);
        Assert.Equal([12], Enumerable.Range(0, 13).Where(i => dash[i]));
    }

    [Theory]
    [InlineData(42.9, 2, "42")]
    [InlineData(5, 3, "  5")]
    [InlineData(0, 2, " 0")]
    [InlineData(1234, 3, "999")]
    [InlineData(-7, 2, " 0")]
    [InlineData(99.99, 2, "99")]
    [InlineData(100, 2, "99")]
    public void Format_RightAlignsAndClamps(double value, int digits, string expected) =>
        Assert.Equal(expected, SevenSegment.Format(value, digits));

    [Fact]
    public void Format_Unavailable_IsDashes()
    {
        Assert.Equal("---", SevenSegment.Format(null, 3));
        Assert.Equal("--", SevenSegment.Format(double.NaN, 2));
    }

    [Fact]
    public void EncodePercent_UsesPartialHundredsDigit()
    {
        IReadOnlyList<IReadOnlyList<int>> two = [SevenSegment.Range(0, 7), SevenSegment.Range(7, 7)];

        var m = new bool[16];
        SevenSegment.EncodePercent(150, two, (14, 15), m);
        Assert.True(m[14] && m[15]);
        Assert.Equal(Lit('5'), Lit(m, 0));
        Assert.Equal(Lit('0'), Lit(m, 7));

        m = new bool[16];
        SevenSegment.EncodePercent(250, two, (14, 15), m);   // clamped to 199
        Assert.True(m[14] && m[15]);
        Assert.Equal(Lit('9'), Lit(m, 0));
        Assert.Equal(Lit('9'), Lit(m, 7));

        m = new bool[16];
        SevenSegment.EncodePercent(7, two, (14, 15), m);
        Assert.False(m[14] || m[15]);
        Assert.Equal(Lit(' '), Lit(m, 0));
        Assert.Equal(Lit('7'), Lit(m, 7));

        m = new bool[16];
        SevenSegment.EncodePercent(null, two, (14, 15), m);
        Assert.False(m[14] || m[15]);
        Assert.Equal(Lit('-'), Lit(m, 0));
        Assert.Equal(Lit('-'), Lit(m, 7));
    }

    private static string Lit(char c) => SevenSegment.SegmentsFor(c);

    private static string Lit(bool[] mask, int start) =>
        new(Enumerable.Range(0, 7).Where(i => mask[start + i]).Select(i => "abcdefg"[i]).ToArray());
}

public class SegmentLayoutTests
{
    public static TheoryData<LedStyle> AllStyles()
    {
        var d = new TheoryData<LedStyle>();
        foreach (var s in Enum.GetValues<LedStyle>()) d.Add(s);
        return d;
    }

    [Fact]
    public void EveryStyle_HasALayout()
    {
        foreach (var style in Enum.GetValues<LedStyle>())
            Assert.Equal(style, SegmentLayouts.For(style).Style);
        Assert.Equal(Enum.GetValues<LedStyle>().Length, SegmentLayouts.Every.Count());
    }

    [Theory]
    [MemberData(nameof(AllStyles))]
    public void LedCount_MatchesTheModelRegistry(LedStyle style) =>
        Assert.Equal(LedModelRegistry.Styles[style].LedCount, SegmentLayouts.For(style).LedCount);

    [Theory]
    [MemberData(nameof(AllStyles))]
    public void Zones_ReferenceOnlyValidLeds_AndPartitionTheWholeDevice(LedStyle style)
    {
        var layout = SegmentLayouts.For(style);
        Assert.NotEmpty(layout.Zones);
        Assert.Equal(layout.Zones.Count, layout.Zones.Select(z => z.Id).Distinct().Count());

        var all = layout.Zones.SelectMany(z => z.Leds).ToList();
        Assert.All(all, i => Assert.InRange(i, 0, layout.LedCount - 1));
        // Every LED belongs to exactly one zone (so every LED gets a color, and no LED gets two).
        Assert.Equal(layout.LedCount, all.Count);
        Assert.Equal(Enumerable.Range(0, layout.LedCount), all.Order());

        foreach (var zone in layout.Zones)
        {
            Assert.NotEmpty(zone.ColorGroups);
            Assert.All(zone.ColorGroups, g => Assert.NotEmpty(g));
        }
    }

    [Theory]
    [MemberData(nameof(AllStyles))]
    public void Render_EveryPage_ReturnsAFullMask_WithOrWithoutData(LedStyle style)
    {
        var layout = SegmentLayouts.For(style);
        Assert.NotEmpty(layout.Pages);
        Assert.Equal(layout.Pages.Count, layout.Pages.Select(p => p.Id).Distinct().Count());
        var full = new SegmentInput
        {
            CpuTemp = 55, CpuLoad = 37, CpuClock = 4200, CpuPower = 88, GpuTemp = 61, GpuLoad = 99, GpuClock = 1800, GpuPower = 210,
            MemTemp = 45, MemClock = 3200, MemUsedMb = 12000, DiskTemp = 40, DiskRead = 120, DiskWrite = 80, DiskActivity = 12,
            Now = new DateTime(2026, 12, 5, 14, 37, 0),
        };
        var empty = new SegmentInput { Now = new DateTime(2026, 12, 5, 14, 37, 0) };
        for (var page = 0; page < layout.Pages.Count * 2; page++)
        {
            Assert.Equal(layout.LedCount, layout.Render(full, page).Length);
            Assert.Equal(layout.LedCount, layout.Render(empty, page).Length);
        }
    }

    [Theory]
    [MemberData(nameof(AllStyles))]
    public void WireOrderTable_TransmitsEveryLogicalLed(LedStyle style)
    {
        var layout = SegmentLayouts.For(style);
        var table = LedWireOrder.GetTable(style);
        if (table is null) return; // sent in logical order
        Assert.All(table, i => Assert.InRange(i, 0, layout.LedCount - 1));
        var missing = Enumerable.Range(0, layout.LedCount).Except(table).ToList();
        Assert.True(missing.Count == 0, $"{style}: logical LEDs never transmitted: {string.Join(",", missing)}");
    }

    [Fact]
    public void MagicQube_ShowsCpuTemperature_WithIndicatorAndBorder()
    {
        var layout = new MagicQubeLayout();
        var mask = layout.Render(new SegmentInput { CpuTemp = 42.7 }, page: 0);

        // Left digit '4' (base 21) = b,c,f,g; right digit '2' (base 0) = a,b,d,e,g. Segment wire order c,d,e,g,b,a,f; 3 LEDs each.
        int[] left4 = [21, 22, 23, /*c*/ 30, 31, 32, /*g*/ 33, 34, 35, /*b*/ 39, 40, 41 /*f*/];
        var right2 = Enumerable.Range(3, 15);  // d,e,g,b,a = positions 1..5
        int[] cpuTempIndicator = [42, 43];
        var border = Enumerable.Range(50, 15);
        var expected = left4.Concat(right2).Concat(cpuTempIndicator).Concat(border).Order();
        Assert.Equal(expected, Enumerable.Range(0, 65).Where(i => mask[i]));
    }

    [Fact]
    public void MagicQube_UnavailableValue_ShowsDashes_NotZero()
    {
        var mask = new MagicQubeLayout().Render(new SegmentInput { GpuLoad = null }, page: 2);
        // '-' lights only segment g (wire position 3) on both digits.
        int[] expected = [9, 10, 11, 30, 31, 32, 46, 47, .. Enumerable.Range(50, 15)];
        Assert.Equal(expected, Enumerable.Range(0, 65).Where(i => mask[i]));
    }

    [Fact]
    public void MagicQube_Fahrenheit_ConvertsTemperature()
    {
        var c = new MagicQubeLayout().Render(new SegmentInput { CpuTemp = 20, Unit = TemperatureUnit.Fahrenheit }, 0);
        var expected = new MagicQubeLayout().Render(new SegmentInput { CpuTemp = 68 }, 0);
        Assert.Equal(expected, c);
    }

    [Fact]
    public void Lc2_ShowsTheInjectedTime()
    {
        var layout = SegmentLayouts.For(LedStyle.LC2);
        var a = layout.Render(new SegmentInput { Now = new DateTime(2026, 12, 5, 14, 37, 0) }, 0);
        var b = layout.Render(new SegmentInput { Now = new DateTime(2026, 12, 5, 14, 37, 0) }, 0);
        var c = layout.Render(new SegmentInput { Now = new DateTime(2026, 12, 5, 14, 38, 0) }, 0);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void Lf13_HasNoDigits_AndLightsEverything()
    {
        var layout = SegmentLayouts.For(LedStyle.LF13);
        Assert.False(layout.HasDigits);
        Assert.All(layout.Render(new SegmentInput(), 0), Assert.True);
    }
}

public class LedPreviewGeometryTests
{
    [Theory]
    [MemberData(nameof(SegmentLayoutTests.AllStyles), MemberType = typeof(SegmentLayoutTests))]
    public void EveryLed_AppearsExactlyOnce_InsideTheCanvas(LedStyle style)
    {
        var layout = SegmentLayouts.For(style);
        var points = LedPreviewGeometry.For(layout);
        Assert.Equal(Enumerable.Range(0, layout.LedCount), points.Select(p => p.Index).Order());
        Assert.All(points, p =>
        {
            Assert.InRange(p.X, 0, 1);
            Assert.InRange(p.Y, 0, 1);
            Assert.False(string.IsNullOrEmpty(p.Zone));
        });
        Assert.True(LedPreviewGeometry.AspectRatio(layout) > 0);
    }

    [Fact]
    public void MagicQube_PreviewGroupsMatchTheLayoutZones()
    {
        var layout = new MagicQubeLayout();
        var points = LedPreviewGeometry.For(layout);
        foreach (var zone in layout.Zones)
            Assert.All(zone.Leds, led => Assert.Equal(zone.Id, points.Single(p => p.Index == led).Zone));
        Assert.Equal(1.0, LedPreviewGeometry.AspectRatio(layout));
    }
}
