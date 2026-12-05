using TCC.Protocols.Lcd;
using static TCC.Protocols.Tests.LcdTestSupport;

namespace TCC.Protocols.Tests;

public class LcdRgb565Tests
{
    [Theory]
    [InlineData(255, 255, 255, 0xFFFF)]
    [InlineData(0, 0, 0, 0x0000)]
    [InlineData(255, 0, 0, 0xF800)]
    [InlineData(0, 255, 0, 0x07E0)]
    [InlineData(0, 0, 255, 0x001F)]
    [InlineData(0x12, 0x34, 0x56, 0x11AA)] // r 0x10<<8 | g 0x34<<3 (0x1A0) | b 0x56>>3 (0x0A)
    public void Pack_UsesDocumentedFormula(byte r, byte g, byte b, int expected) =>
        Assert.Equal((ushort)expected, Rgb565.Pack(r, g, b));

    [Fact]
    public void FromBgra32_WritesBothByteOrders()
    {
        byte[] pixel = [0x56, 0x34, 0x12, 0xFF]; // B G R A
        Assert.Equal("AA11", Hex(Rgb565.FromBgra32(pixel, 1, 1, Rgb565ByteOrder.LittleEndian)));
        Assert.Equal("11AA", Hex(Rgb565.FromBgra32(pixel, 1, 1, Rgb565ByteOrder.BigEndian)));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(15, 1)]
    [InlineData(16, 1)]
    [InlineData(17, 3)]
    [InlineData(320, 240)]
    [InlineData(333, 7)]
    public void FromBgra32_VectorAndScalarPathsAgree(int width, int height)
    {
        var random = new Random(width * 31 + height);
        var bgra = new byte[width * height * 4];
        random.NextBytes(bgra);
        foreach (var bigEndian in new[] { false, true })
        {
            var actual = Rgb565.FromBgra32(bgra, width, height, bigEndian ? Rgb565ByteOrder.BigEndian : Rgb565ByteOrder.LittleEndian);
            Assert.Equal(ExpectedRgb565(bgra, width, height, 0, bigEndian), actual);
        }
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    [InlineData(-90)]
    public void FromBgra32_RotatesClockwise(int rotation)
    {
        var bgra = Pattern(5, 3);
        var normalized = ((rotation % 360) + 360) % 360;
        var actual = Rgb565.FromBgra32(bgra, 5, 3, Rgb565ByteOrder.BigEndian, rotation);
        Assert.Equal(ExpectedRgb565(bgra, 5, 3, normalized, bigEndian: true), actual);
    }

    [Fact]
    public void Rotation90_PutsTopLeftPixelAtTopRight()
    {
        // 2x1 image [A B] turned 90° clockwise is the 1x2 column [A; B] — A stays on top.
        byte[] bgra = [0, 0, 255, 255, /* A red */ 255, 0, 0, 255 /* B blue */];
        var wire = Rgb565.FromBgra32(bgra, 2, 1, Rgb565ByteOrder.BigEndian, 90);
        Assert.Equal("F800001F", Hex(wire));
        // 1x2 column [A; B] turned 90° clockwise is the row [B A].
        var back = Rgb565.FromBgra32(bgra, 1, 2, Rgb565ByteOrder.BigEndian, 90);
        Assert.Equal("001FF800", Hex(back));
    }

    [Fact]
    public void ToBgra32_RoundTripsRepresentableColors()
    {
        var bgra = Quantized(Pattern(9, 4));
        foreach (var order in new[] { Rgb565ByteOrder.LittleEndian, Rgb565ByteOrder.BigEndian })
        {
            var wire = Rgb565.FromBgra32(bgra, 9, 4, order, 90);
            var decoded = new byte[bgra.Length];
            Rgb565.ToBgra32(wire, 4, 9, decoded, order, 270); // decode the 4x9 wire image and turn it back
            Assert.Equal(bgra, decoded);
        }
    }

    [Fact]
    public void Unpack_ReplicatesBits()
    {
        Assert.Equal(((byte)255, (byte)255, (byte)255), Rgb565.Unpack(0xFFFF));
        Assert.Equal(((byte)0, (byte)0, (byte)0), Rgb565.Unpack(0x0000));
        Assert.Equal(((byte)0x84, (byte)0x82, (byte)0x84), Rgb565.Unpack(0x8410));
    }

    [Fact]
    public void FromBgra32_RejectsShortBuffers()
    {
        Assert.Throws<ArgumentException>(() => Rgb565.FromBgra32(new byte[15], 2, 2, Rgb565ByteOrder.LittleEndian));
        Assert.Throws<ArgumentException>(() => Rgb565.FromBgra32(new byte[16], 2, 2, new byte[7], Rgb565ByteOrder.LittleEndian));
        Assert.Throws<ArgumentOutOfRangeException>(() => Rgb565.FromBgra32(new byte[16], 2, 2, Rgb565ByteOrder.LittleEndian, 45));
    }

    [Fact]
    public void RotateBgra32_MatchesIndexMapping()
    {
        var bgra = Pattern(4, 3);
        var rotated = new byte[bgra.Length];
        PixelRotation.RotateBgra32(bgra, 4, 3, rotated, 90);
        // The rotated image is 3 wide: its top-right pixel is the source's top-left.
        Assert.Equal(bgra.AsSpan(0, 4).ToArray(), rotated.AsSpan((0 * 3 + 2) * 4, 4).ToArray());
        Assert.Equal((3, 4), PixelRotation.RotatedSize(4, 3, 270));
    }

    [Fact]
    public void JpegInfo_ReadsSofDimensions()
    {
        var jpeg = FakeJpegEncoder.Build(1920, 462, [1, 2, 3]);
        Assert.True(JpegInfo.HasSignature(jpeg));
        Assert.True(JpegInfo.TryReadDimensions(jpeg, out var w, out var h));
        Assert.Equal((1920, 462), (w, h));
        Assert.False(JpegInfo.TryReadDimensions(new byte[] { 0x00, 0x11, 0x22 }, out _, out _));
    }
}
