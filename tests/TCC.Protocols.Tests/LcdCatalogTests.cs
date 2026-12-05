using TCC.Protocols.Lcd;

namespace TCC.Protocols.Tests;

public class LcdCatalogTests
{
    [Theory]
    [InlineData(5, 0, 50)]
    [InlineData(32, 0, 100)]
    [InlineData(65, 5, 192)]
    [InlineData(9, 0, 224)]
    [InlineData(1, 48, 114)]
    [InlineData(1, 49, 192)]
    [InlineData(100, 0, 100)] // no override: PM is its own FBL
    public void PmToFbl_FollowsDocumentedTable(int pm, int sub, int fbl) => Assert.Equal(fbl, LcdPanelCatalog.PmToFbl(pm, sub));

    [Theory]
    // fbl, pm, sub, width, height, encoding, wire rotation
    [InlineData(36, 36, 0, 240, 240, LcdPixelEncoding.Rgb565LittleEndian, 0)]
    [InlineData(50, 5, 0, 320, 240, LcdPixelEncoding.Rgb565LittleEndian, 90)]
    [InlineData(49, 49, 0, 320, 240, LcdPixelEncoding.Rgb565BigEndian, 90)]
    [InlineData(100, 32, 0, 320, 320, LcdPixelEncoding.Rgb565BigEndian, 0)]
    [InlineData(64, 7, 0, 640, 480, LcdPixelEncoding.Rgb565LittleEndian, 90)]
    [InlineData(60, 60, 0, 320, 176, LcdPixelEncoding.Rgb565LittleEndian, 90)]
    [InlineData(54, 54, 0, 360, 360, LcdPixelEncoding.Jpeg, 0)]
    [InlineData(54, 54, 4, 360, 360, LcdPixelEncoding.Rgb565LittleEndian, 0)]
    [InlineData(128, 128, 1, 1280, 480, LcdPixelEncoding.Jpeg, 0)]
    [InlineData(128, 128, 2, 1280, 480, LcdPixelEncoding.Jpeg, 90)]
    [InlineData(224, 10, 0, 960, 540, LcdPixelEncoding.Jpeg, 0)]
    [InlineData(224, 10, 5, 960, 540, LcdPixelEncoding.Jpeg, 180)]
    [InlineData(224, 13, 0, 960, 320, LcdPixelEncoding.Jpeg, 0)]
    [InlineData(224, 13, 6, 960, 320, LcdPixelEncoding.Jpeg, 180)]
    [InlineData(192, 65, 5, 1920, 462, LcdPixelEncoding.Jpeg, 180)]
    [InlineData(192, 65, 3, 1920, 462, LcdPixelEncoding.Jpeg, 0)]
    [InlineData(192, 69, 0, 1920, 440, LcdPixelEncoding.Jpeg, 180)]
    [InlineData(114, 64, 3, 1600, 720, LcdPixelEncoding.Jpeg, 0)]
    [InlineData(114, 64, 0, 1600, 720, LcdPixelEncoding.Jpeg, 180)]
    public void TryResolve_ReturnsDocumentedProfile(int fbl, int pm, int sub, int width, int height, LcdPixelEncoding encoding, int rotation)
    {
        Assert.True(LcdPanelCatalog.TryResolve(fbl, pm, sub, out var profile, out var error), error);
        Assert.Equal(new LcdPanelProfile(width, height, encoding, rotation, fbl, pm, sub), profile);
    }

    [Theory]
    [InlineData(153, 153)] // unknown FBL
    [InlineData(224, 99)]  // shared FBL, uncatalogued PM: never guessed
    [InlineData(192, 70)]
    [InlineData(59, 59)]   // 640x172 row re-pack: not implemented
    public void TryResolve_RefusesToGuess(int fbl, int pm)
    {
        Assert.False(LcdPanelCatalog.TryResolve(fbl, pm, 0, out var profile, out var error));
        Assert.Null(profile);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    // pm, sub, width, height, encoding, rotation, fbl
    [InlineData(65, 5, 1920, 462, LcdPixelEncoding.Jpeg, 180, 192)]
    [InlineData(68, 1, 1280, 480, LcdPixelEncoding.Jpeg, 0, 192)]
    [InlineData(70, 1, 480, 480, LcdPixelEncoding.Jpeg, 0, 72)]   // not in the PM ladder: stays on FBL 72
    [InlineData(49, 0, 480, 480, LcdPixelEncoding.Jpeg, 0, 72)]
    [InlineData(50, 0, 320, 240, LcdPixelEncoding.Rgb565BigEndian, 90, 50)]
    [InlineData(32, 0, 320, 320, LcdPixelEncoding.Rgb565BigEndian, 0, 100)]
    [InlineData(5, 0, 320, 240, LcdPixelEncoding.Jpeg, 0, 50)]      // JPEG 320x240 uses base 0
    [InlineData(6, 0, 480, 480, LcdPixelEncoding.Jpeg, 180, 72)]    // PM 6 mount baseline
    public void TryResolveMode2_MatchesBulkPath(int pm, int sub, int width, int height, LcdPixelEncoding encoding, int rotation, int fbl)
    {
        Assert.True(LcdPanelCatalog.TryResolveMode2(pm, sub, out var profile, out var error), error);
        Assert.Equal(new LcdPanelProfile(width, height, encoding, rotation, fbl, pm, sub), profile);
    }

    [Fact]
    public void Profile_ReportsWireGeometry()
    {
        var profile = new LcdPanelProfile(320, 240, LcdPixelEncoding.Rgb565LittleEndian, 90, 50, 5, 0);
        Assert.Equal((240, 320), (profile.WireWidth, profile.WireHeight));
        Assert.Equal(153_600, profile.Rgb565FrameBytes);
        Assert.Equal("FBL50-PM5-SUB0", profile.ModelCode);
    }

    [Fact]
    public void EncodeJpeg_RejectsBadEncoderOutput()
    {
        var profile = new LcdPanelProfile(4, 2, LcdPixelEncoding.Jpeg, 0, 72, 70, 0);
        var bgra = LcdTestSupport.Pattern(4, 2);
        var encoder = new FakeJpegEncoder { Override = [1, 2, 3] };
        Assert.Throws<InvalidDataException>(() => LcdFrameEncoder.EncodeJpeg(profile, bgra, encoder));
        encoder.Override = FakeJpegEncoder.Build(4, 2, new byte[100]);
        Assert.Throws<InvalidDataException>(() => LcdFrameEncoder.EncodeJpeg(profile, bgra, encoder, maxBytesExclusive: 50));
    }

    [Fact]
    public void EncodeJpeg_RotatesBeforeEncoding()
    {
        var profile = new LcdPanelProfile(4, 2, LcdPixelEncoding.Jpeg, 180, 192, 65, 5);
        var bgra = LcdTestSupport.Pattern(4, 2);
        var encoder = new FakeJpegEncoder();
        LcdFrameEncoder.EncodeJpeg(profile, bgra, encoder);
        Assert.Equal((4, 2), (encoder.LastWidth, encoder.LastHeight));
        // After 180° the first pixel is the source's last pixel.
        Assert.Equal(bgra.AsSpan(bgra.Length - 4).ToArray(), encoder.LastInput!.AsSpan(0, 4).ToArray());
    }
}
