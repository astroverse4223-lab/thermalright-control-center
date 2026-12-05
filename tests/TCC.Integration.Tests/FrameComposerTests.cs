using SkiaSharp;
using TCC.Core.Color;
using TCC.Core.Devices;
using TCC.Display;

namespace TCC.Integration.Tests;

public class FrameComposerTests
{
    /// <summary>A logical bitmap whose every pixel is distinct: R = 20x+10, G = 30y+10, B = 77.</summary>
    private static SKBitmap Pattern(int w, int h)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            bmp.SetPixel(x, y, new SKColor((byte)(20 * x + 10), (byte)(30 * y + 10), 77, 255));
        return bmp;
    }

    /// <summary>
    /// Independent reference: the panel receives the logical image turned COUNTER-clockwise by the rotation (the panel is
    /// mounted turned clockwise, so the viewer sees the logical image upright). Returns the logical (x, y) shown at native (nx, ny).
    /// </summary>
    private static (int X, int Y) LogicalPixelAt(int nx, int ny, int lw, int lh, int rotation) => rotation switch
    {
        0 => (nx, ny),
        90 => (lw - 1 - ny, nx),
        180 => (lw - 1 - nx, lh - 1 - ny),
        270 => (ny, lh - 1 - nx),
        _ => throw new ArgumentOutOfRangeException(nameof(rotation)),
    };

    [Theory]
    [InlineData(320, 240, 0, 320, 240)]
    [InlineData(320, 240, 90, 240, 320)]
    [InlineData(320, 240, 180, 320, 240)]
    [InlineData(320, 240, 270, 240, 320)]
    [InlineData(1280, 480, 90, 480, 1280)]
    public void LogicalSize_SwapsForQuarterTurns(int nw, int nh, int rotation, int lw, int lh) =>
        Assert.Equal((lw, lh), FrameComposer.LogicalSize(nw, nh, rotation));

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void ToNative_RotatesPixelsExactly(int rotation)
    {
        const int lw = 5, lh = 3;
        using var logical = Pattern(lw, lh);
        var (nw, nh) = FrameComposer.LogicalSize(lw, lh, rotation); // the inverse swap gives the native size
        using var native = FrameComposer.ToNative(logical, nw, nh, new DisplayOptions { Rotation = rotation });

        Assert.Equal((nw, nh), (native.Width, native.Height));
        for (var ny = 0; ny < nh; ny++)
        for (var nx = 0; nx < nw; nx++)
        {
            var (x, y) = LogicalPixelAt(nx, ny, lw, lh, rotation);
            Assert.Equal(logical.GetPixel(x, y), native.GetPixel(nx, ny));
        }
    }

    [Theory]
    [InlineData(100, 200, 100, 50)]
    [InlineData(50, 100, 50, 25)]
    [InlineData(5, 10, 5, 2)]
    public void ToNative_AppliesBrightness(int brightness, byte r, byte g, byte b)
    {
        using var logical = new SKBitmap(new SKImageInfo(4, 4, SKColorType.Bgra8888, SKAlphaType.Premul));
        logical.Erase(new SKColor(200, 100, 50));
        using var native = FrameComposer.ToNative(logical, 4, 4, new DisplayOptions { Brightness = brightness });
        var bytes = FrameComposer.ToBgraBytes(native);
        for (var i = 0; i < bytes.Length; i += 4)
        {
            Assert.InRange(bytes[i + 2], r - 1, r + 1);
            Assert.InRange(bytes[i + 1], g - 1, g + 1);
            Assert.InRange(bytes[i], b - 1, b + 1);
            Assert.Equal(255, bytes[i + 3]);
        }
    }

    [Fact]
    public void ToBgraBytes_PacksRowsTightly_InBgraOrder()
    {
        using var bmp = Pattern(3, 2);
        var bytes = FrameComposer.ToBgraBytes(bmp);
        Assert.Equal(3 * 2 * 4, bytes.Length);
        var i = (1 * 3 + 2) * 4; // pixel (2, 1)
        Assert.Equal(new byte[] { 77, 40, 50, 255 }, bytes[i..(i + 4)]);

        using var rgba = new SKBitmap(new SKImageInfo(2, 2, SKColorType.Rgba8888));
        Assert.Throws<ArgumentException>(() => FrameComposer.ToBgraBytes(rgba));
    }

    [Theory]
    [InlineData(FitMode.Fill, -50, 0, 150, 100)]
    [InlineData(FitMode.Fit, 0, 25, 100, 75)]
    [InlineData(FitMode.Stretch, 0, 0, 100, 100)]
    [InlineData(FitMode.Center, -50, 0, 150, 100)]
    public void ComputeDestination_FitModes(FitMode fit, float l, float t, float r, float b) =>
        Assert.Equal(new SKRect(l, t, r, b), FrameComposer.ComputeDestination(200, 100, 100, 100, new DisplayOptions { Fit = fit }));

    [Fact]
    public void ComputeDestination_CenterKeepsNativeSize()
    {
        Assert.Equal(new SKRect(25, 40, 75, 60), FrameComposer.ComputeDestination(50, 20, 100, 100, new DisplayOptions { Fit = FitMode.Center }));
    }

    [Fact]
    public void ComputeDestination_ZoomAndPan()
    {
        // Fit (100x50) zoomed 2x = 200x100 centred on a 100x100 panel.
        Assert.Equal(new SKRect(-50, 0, 150, 100), FrameComposer.ComputeDestination(200, 100, 100, 100, new DisplayOptions { Fit = FitMode.Fit, Zoom = 2 }));
        // Fill overflows 50 px on each side horizontally; panning ±1 shows either edge. Vertical pan has no overflow to use.
        Assert.Equal(new SKRect(-100, 0, 100, 100), FrameComposer.ComputeDestination(200, 100, 100, 100, new DisplayOptions { OffsetX = 1, OffsetY = 1 }));
        Assert.Equal(new SKRect(0, 0, 200, 100), FrameComposer.ComputeDestination(200, 100, 100, 100, new DisplayOptions { OffsetX = -1 }));
    }

    [Fact]
    public void DrawContent_FitLetterboxesWithTheBackground()
    {
        using var surface = SKSurface.Create(new SKImageInfo(8, 8, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var source = new SolidColorSource(4, 2, SKColors.Red);
        FrameComposer.DrawContent(surface.Canvas, source.GetFrame(TimeSpan.Zero), 8, 8,
            new DisplayOptions { Fit = FitMode.Fit, Background = new Rgb(0, 0, 255) });
        using var bmp = new SKBitmap(8, 8, SKColorType.Bgra8888, SKAlphaType.Premul);
        Assert.True(surface.ReadPixels(bmp.Info, bmp.GetPixels(), bmp.RowBytes, 0, 0));

        foreach (var y in new[] { 0, 1, 6, 7 }) Assert.Equal(SKColors.Blue, bmp.GetPixel(4, y));
        foreach (var y in new[] { 2, 3, 4, 5 }) Assert.Equal(SKColors.Red, bmp.GetPixel(4, y));
    }

    [Fact]
    public void DisplayOptions_Normalize()
    {
        var o = new DisplayOptions { Rotation = 450, Zoom = double.NaN, OffsetX = 5, OffsetY = -9, Brightness = 0, FrameRate = 500 };
        o.Normalize();
        Assert.Equal(90, o.Rotation);
        Assert.Equal(1, o.Zoom);
        Assert.Equal((1d, -1d), (o.OffsetX, o.OffsetY));
        Assert.Equal(5, o.Brightness);
        Assert.Equal(60, o.FrameRate);

        o = new DisplayOptions { Rotation = -90, Zoom = 50, Brightness = 300, FrameRate = 0 };
        o.Normalize();
        Assert.Equal(270, o.Rotation);
        Assert.Equal(10, o.Zoom);
        Assert.Equal(100, o.Brightness);
        Assert.Equal(1, o.FrameRate);

        o = new DisplayOptions { Rotation = 100 };
        o.Normalize();
        Assert.Equal(90, o.Rotation);   // snapped down to a quarter turn
    }
}

public class DisplayControllerTests
{
    /// <summary>Paints each logical pixel with a distinct opaque color.</summary>
    private sealed class PatternContent : IDisplayContent
    {
        public string Name => "pattern";
        public TimeSpan? RefreshInterval => null;
        public int Renders;
        public void Render(SKCanvas canvas, int width, int height, TimeSpan time, DisplayOptions options)
        {
            Renders++;
            using var paint = new SKPaint();
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                paint.Color = new SKColor((byte)(40 * x + 20), (byte)(40 * y + 20), 100);
                canvas.DrawRect(x, y, 1, 1, paint);
            }
        }
        public bool Disposed;
        public void Dispose() => Disposed = true;
    }

    private sealed class FakePanel(int width, int height) : ILcdDevice
    {
        public List<byte[]> Frames { get; } = [];
        public int Width => width;
        public int Height => height;
        public DeviceIdentity Identity { get; } = new("panel", new UsbId(0x0416, 0x5406), DeviceFamily.HidLcdType3, "Fake panel", null, null, null, true);
        public DeviceCapabilities Capabilities => DeviceCapabilities.PixelDisplay;
        public DeviceConnectionState State { get; set; } = DeviceConnectionState.Connected;
        public string? LastError => null;
        public event EventHandler<DeviceConnectionState>? StateChanged { add { } remove { } }
        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public void SubmitFrame(ReadOnlyMemory<byte> bgra, int w, int h)
        {
            Assert.Equal((width, height), (w, h));
            Frames.Add(bgra.ToArray());
        }
    }

    [Fact]
    public async Task RenderOnce_SendsRotatedDimmedFrame_AndRaisesPreview()
    {
        var panel = new FakePanel(4, 2);
        await using var controller = new DisplayController(100, 100);
        controller.AttachDevice(panel);
        Assert.Equal((4, 2), (controller.NativeWidth, controller.NativeHeight));
        controller.Options = new DisplayOptions { Rotation = 90, Brightness = 50 };
        Assert.Equal((2, 4), controller.LogicalSize);
        var content = new PatternContent();
        controller.SetContent(content);
        PreviewFrame? preview = null;
        controller.PreviewRendered += p => preview = p;

        var result = controller.RenderOnce()!;

        Assert.Same(result, preview);
        Assert.Equal((2, 4), (result.Width, result.Height));
        var frame = Assert.Single(panel.Frames);
        Assert.Equal(4 * 2 * 4, frame.Length);
        Assert.Equal(1, controller.FramesSubmitted);
        Assert.Equal(1, controller.FramesRendered);

        // Native (nx, ny) shows logical (lw-1-ny, nx) at half brightness.
        for (var ny = 0; ny < 2; ny++)
        for (var nx = 0; nx < 4; nx++)
        {
            var (lx, ly) = (2 - 1 - ny, nx);
            var i = (ny * 4 + nx) * 4;
            Assert.InRange(frame[i + 2], (40 * lx + 20) / 2 - 1, (40 * lx + 20) / 2 + 1);
            Assert.InRange(frame[i + 1], (40 * ly + 20) / 2 - 1, (40 * ly + 20) / 2 + 1);
            Assert.InRange(frame[i], 49, 51);
            // The preview stays in logical orientation and is not dimmed.
            var p = (ly * 2 + lx) * 4;
            Assert.Equal((byte)(40 * lx + 20), result.Bgra[p + 2]);
        }

        // Replacing content disposes the previous one.
        controller.SetContent(null);
        Assert.True(content.Disposed);
    }

    [Fact]
    public async Task RenderOnce_WithoutAConnectedPanel_OnlyPreviews()
    {
        var panel = new FakePanel(8, 8) { State = DeviceConnectionState.Disconnected };
        await using var controller = new DisplayController(8, 8);
        controller.AttachDevice(panel);
        controller.SetContent(new PatternContent());
        Assert.NotNull(controller.RenderOnce());
        Assert.Empty(panel.Frames);
        Assert.Equal(0, controller.FramesSubmitted);

        controller.AttachDevice(null);
        controller.SetContent(null);
        var blank = controller.RenderOnce()!;
        Assert.All(Enumerable.Range(0, 64), i => Assert.Equal(0, blank.Bgra[i * 4 + 2])); // background (black)
    }

    [Fact]
    public async Task Loop_RendersAndSubmits_ThenStops()
    {
        var panel = new FakePanel(4, 4);
        var controller = new DisplayController(4, 4);
        controller.AttachDevice(panel);
        controller.SetContent(new PatternContent());
        controller.Start();
        await Poll.UntilAsync(() => controller.FramesSubmitted > 0, "first frame");
        await controller.DisposeAsync();
        Assert.False(controller.IsRunning);
    }
}
