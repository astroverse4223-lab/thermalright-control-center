using TCC.Lighting.Segments;

namespace TCC.Core.Tests;

public class SegmentTextTests
{
    [Fact]
    public void Window_ScrollsInFromTheRight_AndEndsWithABlankGap()
    {
        Assert.Equal(4, SegmentText.Steps("HI", 2));
        Assert.Equal([" H", "HI", "I ", "  "], Enumerable.Range(0, 4).Select(i => SegmentText.Window("HI", 2, i)));
        Assert.Equal(" H", SegmentText.Window("HI", 2, 4));  // wraps after one pass
        Assert.Equal(" H", SegmentText.Window("HI", 2, -4)); // never throws on odd input
    }

    [Fact]
    public void Window_LongerTextAndOneCell()
    {
        Assert.Equal(["  G", " GA", "GAM", "AME", "ME ", "E  ", "   "], Enumerable.Range(0, 7).Select(i => SegmentText.Window("GAME", 3, i)));
        Assert.Equal(["A", " "], Enumerable.Range(0, 2).Select(i => SegmentText.Window("A", 1, i)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Window_NoText_IsBlank(string? text)
    {
        Assert.Equal(0, SegmentText.Steps(text, 2));
        Assert.Equal("  ", SegmentText.Window(text, 2, 7));
    }

    [Fact]
    public void EveryLetterAndDigit_HasAValidShape()
    {
        foreach (var c in "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789")
        {
            Assert.True(SegmentText.CanShow(c), $"'{c}'");
            var segs = SegmentText.SegmentsFor(c);
            Assert.NotEmpty(segs);
            Assert.All(segs, s => Assert.Contains(s, "abcdefg"));
            Assert.Equal(segs.Length, segs.Distinct().Count());
        }
    }

    // Independent restatement of the common seven-segment letter shapes.
    [Theory]
    [InlineData('A', "abcefg")]
    [InlineData('b', "cdefg")]
    [InlineData('C', "adef")]
    [InlineData('d', "bcdeg")]
    [InlineData('E', "adefg")]
    [InlineData('F', "aefg")]
    [InlineData('H', "bcefg")]
    [InlineData('L', "def")]
    [InlineData('O', "abcdef")]
    [InlineData('P', "abefg")]
    [InlineData('S', "acdfg")]
    [InlineData('U', "bcdef")]
    [InlineData('Y', "bcdfg")]
    [InlineData(' ', "")]
    [InlineData('-', "g")]
    public void Letters_UseTheStandardShapes(char c, string segments) => Assert.Equal(segments, SegmentText.SegmentsFor(c));

    [Fact]
    public void Digits_MatchTheNumericFont()
    {
        foreach (var c in "0123456789") Assert.Equal(SevenSegment.SegmentsFor(c), SegmentText.SegmentsFor(c));
    }

    [Theory]
    [InlineData('!')]
    [InlineData('%')]
    [InlineData('€')]
    [InlineData('☺')]
    public void CharactersWithoutAShape_ShowAsAGap(char c)
    {
        Assert.False(SegmentText.CanShow(c));
        Assert.Equal("", SegmentText.SegmentsFor(c));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("Café Ünïcode", "Cafe Unicode")]
    [InlineData("a\tb\nc", "a b c")]
    [InlineData("  spaced  ", "  spaced  ")] // kept: the user may still be typing, and spaces lengthen the gap
    public void Clean_MakesTextDisplayable(string? input, string expected) => Assert.Equal(expected, SegmentText.Clean(input));

    [Fact]
    public void Clean_CapsTheLength() => Assert.Equal(SegmentText.MaxLength, SegmentText.Clean(new string('x', 250)).Length);
}

public class MagicQubeTextTests
{
    private static readonly MagicQubeLayout Qube = new();
    private static readonly int[][] IndicatorPairs = [[42, 43], [44, 45], [46, 47], [48, 49]];

    [Fact]
    public void ReadingPages_KeepTheirOrderAndIndicators_AfterTheTextPage()
    {
        Assert.Equal(["cpu-temp", "gpu-temp", "gpu-load", "cpu-load", DisplayPage.TextPageId], Qube.Pages.Select(p => p.Id));
        Assert.Equal(2, Qube.TextCells);
        var input = new SegmentInput { CpuTemp = 40, GpuTemp = 50, GpuLoad = 60, CpuLoad = 70 };
        for (var page = 0; page < 4; page++)
        {
            var mask = Qube.Render(input, page);
            for (var pair = 0; pair < 4; pair++)
                foreach (var led in IndicatorPairs[pair]) Assert.Equal(pair == page, mask[led]);
        }
    }

    [Fact]
    public void TextPage_DrawsTheWindowOnTheDigits_WithBorderAndNoIndicator()
    {
        var mask = Qube.Render(new SegmentInput { ScrollText = "HI", ScrollStep = 1, CpuTemp = 50 }, 4);

        var expected = new bool[65];
        for (var i = 50; i < 65; i++) expected[i] = true; // border
        void Digit(string segments, int baseLed)
        {
            foreach (var s in segments)
                for (var k = 0; k < 3; k++) expected[baseLed + "cdegbaf".IndexOf(s) * 3 + k] = true; // 3 LEDs per segment
        }
        Digit("bcefg", 21); // H on the left digit
        Digit("ef", 0);     // I on the right digit
        Assert.Equal(expected, mask);
    }

    [Fact]
    public void TextPage_IsOnlyAvailableWithAMessage()
    {
        var text = Qube.Pages[4];
        Assert.True(text.SkipWhenUnavailable);
        Assert.False(text.IsAvailable(new SegmentInput()));
        Assert.False(text.IsAvailable(new SegmentInput { ScrollText = "   " }));
        Assert.True(text.IsAvailable(new SegmentInput { ScrollText = "GG" }));
    }

    [Fact]
    public void LayoutsWithoutText_HaveNoTextPage()
    {
        foreach (var style in Enum.GetValues<TCC.Protocols.Led.LedStyle>())
        {
            SegmentLayout layout;
            try { layout = SegmentLayouts.For(style); } catch (KeyNotFoundException) { continue; }
            Assert.Equal(layout.TextCells > 0, layout.Pages.Any(p => p.Id == DisplayPage.TextPageId));
        }
    }
}
