using System.Text.Json;
using TCC.Core.Color;

namespace TCC.Core.Tests;

public class RgbTests
{
    [Theory]
    [InlineData("#FF8000", 255, 128, 0)]
    [InlineData("ff8000", 255, 128, 0)]
    [InlineData("  #0a0B0c  ", 10, 11, 12)]
    [InlineData("#80FF8000", 255, 128, 0)] // ARGB: alpha is dropped
    [InlineData("#000000", 0, 0, 0)]
    [InlineData("#FFFFFF", 255, 255, 255)]
    public void TryParse_AcceptsHexForms(string text, byte r, byte g, byte b)
    {
        Assert.True(Rgb.TryParse(text, out var c));
        Assert.Equal(new Rgb(r, g, b), c);
        Assert.Equal(new Rgb(r, g, b), Rgb.Parse(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("#FFF")]
    [InlineData("#GGGGGG")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("red")]
    [InlineData("+12345")]
    public void TryParse_RejectsInvalid_AndYieldsBlack(string? text)
    {
        Assert.False(Rgb.TryParse(text, out var c));
        Assert.Equal(Rgb.Black, c);
    }

    [Fact]
    public void Parse_Invalid_Throws() => Assert.Throws<FormatException>(() => Rgb.Parse("nope"));

    [Fact]
    public void ToHex_IsUppercaseWithHash_AndRoundTrips()
    {
        var c = new Rgb(0xAB, 0x0C, 0xEF);
        Assert.Equal("#AB0CEF", c.ToHex());
        Assert.Equal("#AB0CEF", c.ToString());
        Assert.Equal(c, Rgb.Parse(c.ToHex()));
    }

    [Fact]
    public void Scale_TruncatesAndClampsFactor()
    {
        var c = new Rgb(255, 100, 1);
        Assert.Equal(new Rgb(127, 50, 0), c.Scale(0.5));
        Assert.Equal(c, c.Scale(1));
        Assert.Equal(c, c.Scale(2.5));      // factor clamped to 1
        Assert.Equal(Rgb.Black, c.Scale(0));
        Assert.Equal(Rgb.Black, c.Scale(-3)); // factor clamped to 0
    }

    [Fact]
    public void Lerp_InterpolatesAndClampsT()
    {
        var a = new Rgb(0, 100, 200);
        var b = new Rgb(200, 100, 0);
        Assert.Equal(a, Rgb.Lerp(a, b, 0));
        Assert.Equal(b, Rgb.Lerp(a, b, 1));
        Assert.Equal(new Rgb(100, 100, 100), Rgb.Lerp(a, b, 0.5));
        Assert.Equal(new Rgb(50, 100, 150), Rgb.Lerp(a, b, 0.25));
        Assert.Equal(a, Rgb.Lerp(a, b, -1));
        Assert.Equal(b, Rgb.Lerp(a, b, 7));
    }

    [Theory]
    [InlineData(0, 255, 0, 0)]
    [InlineData(60, 255, 255, 0)]
    [InlineData(120, 0, 255, 0)]
    [InlineData(180, 0, 255, 255)]
    [InlineData(240, 0, 0, 255)]
    [InlineData(300, 255, 0, 255)]
    [InlineData(360, 255, 0, 0)]   // wraps
    [InlineData(-120, 0, 0, 255)]  // negative hue wraps
    [InlineData(720 + 120, 0, 255, 0)]
    public void FromHsv_PrimaryAndSecondaryHues(double hue, byte r, byte g, byte b) =>
        Assert.Equal(new Rgb(r, g, b), Rgb.FromHsv(hue, 1, 1));

    [Fact]
    public void FromHsv_SaturationAndValue()
    {
        Assert.Equal(Rgb.White, Rgb.FromHsv(123, 0, 1));
        Assert.Equal(Rgb.Black, Rgb.FromHsv(123, 1, 0));
        var grey = Rgb.FromHsv(0, 0, 0.5);
        Assert.Equal(grey.R, grey.G);
        Assert.Equal(grey.G, grey.B);
        Assert.InRange(grey.R, (byte)127, (byte)128);
    }

    [Fact]
    public void Json_SerializesAsHexString_AndToleratesGarbage()
    {
        var json = JsonSerializer.Serialize(new Rgb(1, 2, 255));
        Assert.Equal("\"#0102FF\"", json);
        Assert.Equal(new Rgb(1, 2, 255), JsonSerializer.Deserialize<Rgb>(json));
        Assert.Equal(Rgb.Black, JsonSerializer.Deserialize<Rgb>("\"not a color\""));

        var holder = JsonSerializer.Deserialize<Holder>("{\"Color\":\"#102030\",\"Maybe\":null}")!;
        Assert.Equal(new Rgb(0x10, 0x20, 0x30), holder.Color);
        Assert.Null(holder.Maybe);
    }

    private sealed class Holder
    {
        public Rgb Color { get; set; }
        public Rgb? Maybe { get; set; }
    }
}
