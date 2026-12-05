using SkiaSharp;
using TCC.Core.Sensors;
using TCC.Display;
using TCC.LcdStudio;

namespace TCC.Integration.Tests;

public class StarterThemeTests
{
    public static TheoryData<int, int> Sizes() => new() { { 320, 320 }, { 480, 480 }, { 320, 240 }, { 1280, 480 } };

    /// <summary>A system where only some sensors exist (no CPU temperature, no GPU at all).</summary>
    private static HardwareSnapshot PartialSnapshot(int second) => new()
    {
        Timestamp = new DateTimeOffset(2026, 12, 5, 12, 0, second, TimeSpan.Zero),
        Metrics = new Dictionary<MetricId, double> { [MetricId.CpuLoad] = 20 + second, [MetricId.RamLoad] = 55 },
    };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Create_ReturnsValidBuiltIns(int w, int h)
    {
        var themes = StarterThemes.Create(w, h);
        Assert.Equal(5, themes.Count);
        Assert.Equal(5, themes.Select(t => t.Id).Distinct().Count());
        Assert.Contains(themes, t => t.Id == "builtin-dashboard");
        foreach (var t in themes)
        {
            Assert.StartsWith("builtin-", t.Id);
            Assert.True(t.IsBuiltIn);
            Assert.Equal((w, h), (t.Width, t.Height));
            Assert.Empty(t.ReferencedFiles());   // no bundled artwork
            t.Validate();
            Assert.Equal(t.Widgets.Count, t.Widgets.Select(x => x.Id).Distinct().Count());
            foreach (var widget in t.Widgets)
            {
                Assert.InRange(widget.X, -0.5, w);
                Assert.InRange(widget.Y, -0.5, h);
                Assert.True(widget.X + widget.Width <= w + 0.5, $"{t.Id}/{widget.Name} overflows horizontally");
                Assert.True(widget.Y + widget.Height <= h + 0.5, $"{t.Id}/{widget.Name} overflows vertically");
            }
            Assert.Equal(t.ToJson(), ThemeDocument.FromJson(t.ToJson()).ToJson());
        }
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void EveryStarterTheme_RendersWithMissingSensors_WithoutErrors(int w, int h)
    {
        var history = new MetricHistory(300);
        for (var i = 0; i < 10; i++) history.Add(PartialSnapshot(i));   // graphs get some points
        var clock = new DateTime(2026, 12, 5, 9, 41, 0);

        foreach (var theme in StarterThemes.Create(w, h))
        {
            var log = new CapturingLogger();
            using var content = new ThemeContent(theme, null, () => PartialSnapshot(30), history, log, () => clock);
            using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            content.Render(surface.Canvas, w, h, TimeSpan.FromSeconds(1), new DisplayOptions());

            Assert.Empty(log.Exceptions);   // ThemeContent swallows widget errors into the log: there must be none
            Assert.Equal(theme.Name, content.Name);
            Assert.Equal(TimeSpan.FromMilliseconds(250), content.RefreshInterval); // live widgets
            using var image = surface.Snapshot();
            using var bmp = SKBitmap.FromImage(image);
            Assert.True(bmp.Pixels.Distinct().Count() > 2, $"{theme.Id} rendered a blank frame");
        }
    }

    [Fact]
    public void Rendering_IsDeterministic_ForSameSnapshotAndClock()
    {
        var clock = new DateTime(2026, 12, 5, 9, 41, 0);
        byte[] Render()
        {
            using var content = new ThemeContent(StarterThemes.Clock(320, 320), null, () => PartialSnapshot(5), null, null, () => clock);
            using var bmp = new SKBitmap(new SKImageInfo(320, 320, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(bmp)) content.Render(canvas, 320, 320, TimeSpan.Zero, new DisplayOptions());
            return FrameComposer.ToBgraBytes(bmp);
        }
        Assert.Equal(Render(), Render());
    }

    [Fact]
    public void ThemeScalesToTheTargetCanvas()
    {
        // A theme designed at 320x320 rendered onto a 480x480 canvas: the background covers the whole canvas.
        var theme = new ThemeDocument { Width = 320, Height = 320, Background = new ThemeBackground { Color = new TCC.Core.Color.Rgb(10, 200, 30) } };
        using var content = new ThemeContent(theme, null, () => HardwareSnapshot.Empty);
        Assert.Null(content.RefreshInterval);   // static theme
        using var bmp = new SKBitmap(new SKImageInfo(480, 480, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bmp)) content.Render(canvas, 480, 480, TimeSpan.Zero, new DisplayOptions());
        Assert.Equal(new SKColor(10, 200, 30), bmp.GetPixel(479, 479));
        Assert.Equal(new SKColor(10, 200, 30), bmp.GetPixel(0, 0));
    }

    [Fact]
    public void MissingMediaFiles_AreTolerated()
    {
        var theme = new ThemeDocument
        {
            Background = new ThemeBackground { Kind = BackgroundKind.Media, MediaFile = "missing.mp4" },
            Widgets = [new ImageWidget { File = "missing.png" }],
        };
        using var tmp = new TempDir();
        var log = new CapturingLogger();
        using var content = new ThemeContent(theme, tmp.Path, () => HardwareSnapshot.Empty, null, log);
        using var surface = SKSurface.Create(new SKImageInfo(320, 320));
        content.Render(surface.Canvas, 320, 320, TimeSpan.Zero, new DisplayOptions());
        Assert.All(log.Exceptions, e => Assert.IsType<FileNotFoundException>(e)); // logged as "could not be opened", nothing else
    }
}
