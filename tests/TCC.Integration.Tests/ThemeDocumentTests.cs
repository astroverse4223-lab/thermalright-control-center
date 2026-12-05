using System.Text.Json;
using TCC.Core.Color;
using TCC.Core.Sensors;
using TCC.Display;
using TCC.LcdStudio;

namespace TCC.Integration.Tests;

public class ThemeDocumentTests
{
    /// <summary>A document using every widget type with non-default values.</summary>
    internal static ThemeDocument EveryWidget() => new()
    {
        Id = "abc123",
        Name = "Every widget",
        Author = "Tests",
        Description = "Round trip",
        Width = 480,
        Height = 320,
        Fahrenheit = true,
        Modified = new DateTimeOffset(2026, 12, 5, 10, 11, 12, TimeSpan.FromHours(1)),
        Background = new ThemeBackground
        {
            Kind = BackgroundKind.Media, Color = new Rgb(1, 2, 3), GradientEnd = new Rgb(4, 5, 6), GradientAngle = 33, MediaFile = "bg.gif",
            Fit = FitMode.Fit, TrimStartSeconds = 1.5, TrimEndSeconds = 9.25, Loop = false, Dim = 40,
        },
        Widgets =
        [
            new TextWidget { Id = "w1", Name = "Title", Text = "Hello", X = 1, Y = 2, Width = 3, Height = 4, Opacity = 0.5, Visible = false, Locked = true,
                FontFamily = "Consolas", FontSize = 11, Bold = true, Color = new Rgb(9, 8, 7), Align = TextAlign.Right, Shadow = true },
            new MetricWidget { Id = "w2", Metric = MetricId.GpuTemperature, ShowUnit = false, Label = "GPU", LabelColor = new Rgb(1, 1, 1), LabelSize = 9,
                Decimals = 1, WarnAbove = 70, WarnColor = new Rgb(2, 2, 2), CriticalAbove = 85, CriticalColor = new Rgb(3, 3, 3) },
            new ClockWidget { Id = "w3", Format = "ddd d MMM", Align = TextAlign.Left },
            new ImageWidget { Id = "w4", File = "logo.png", Fit = FitMode.Stretch },
            new BarWidget { Id = "w5", Metric = MetricId.RamLoad, Min = 10, Max = 90, Color = new Rgb(5, 5, 5), TrackColor = new Rgb(6, 6, 6),
                HighColor = new Rgb(7, 7, 7), Vertical = true, CornerRadius = 2 },
            new GaugeWidget { Id = "w6", Metric = MetricId.CpuPower, Thickness = 5, StartAngle = 90, SweepAngle = 180, ShowValue = false, ShowLabel = false,
                TextColor = new Rgb(8, 8, 8), FontFamily = "Arial" },
            new GraphWidget { Id = "w7", Metric = MetricId.GpuLoad, Points = 120, Fill = false, LineWidth = 3, AutoScale = true },
            new ShapeWidget { Id = "w8", Shape = ShapeKind.Ellipse, Fill = null, Stroke = new Rgb(9, 9, 9), StrokeWidth = 4, CornerRadius = 1 },
        ],
    };

    [Fact]
    public void Json_RoundTripsEveryWidgetType()
    {
        var doc = EveryWidget();
        var json = doc.ToJson();
        var back = ThemeDocument.FromJson(json);

        Assert.Equal(json, back.ToJson());
        Assert.Equal(
            [typeof(TextWidget), typeof(MetricWidget), typeof(ClockWidget), typeof(ImageWidget), typeof(BarWidget), typeof(GaugeWidget), typeof(GraphWidget), typeof(ShapeWidget)],
            back.Widgets.Select(w => w.GetType()));
        foreach (var kind in new[] { "text", "metric", "clock", "image", "bar", "gauge", "graph", "shape" })
            Assert.Contains($"\"type\": \"{kind}\"", json);

        var text = (TextWidget)back.Widgets[0];
        Assert.Equal(("Hello", "Consolas", TextAlign.Right, 0.5, false, true), (text.Text, text.FontFamily, text.Align, text.Opacity, text.Visible, text.Locked));
        var metric = (MetricWidget)back.Widgets[1];
        Assert.Equal((MetricId.GpuTemperature, 1, 70d, 85d), (metric.Metric, metric.Decimals!.Value, metric.WarnAbove!.Value, metric.CriticalAbove!.Value));
        var bar = (BarWidget)back.Widgets[4];
        Assert.Equal((10d, 90d), bar.Range());
        Assert.Equal(new Rgb(7, 7, 7), bar.HighColor);
        var shape = (ShapeWidget)back.Widgets[7];
        Assert.Null(shape.Fill);
        Assert.Equal(new Rgb(9, 9, 9), shape.Stroke);
        Assert.Equal(9.25, back.Background.TrimEndSeconds);
        Assert.Equal(doc.Modified, back.Modified);
        Assert.False(back.IsBuiltIn);
        // Enums and colors are human readable.
        Assert.Contains("\"kind\": \"Media\"", json);
        Assert.Contains("\"#090807\"", json);
    }

    [Fact]
    public void UnknownWidgetType_IsRejected()
    {
        var json = EveryWidget().ToJson().Replace("\"type\": \"gauge\"", "\"type\": \"flamethrower\"");
        Assert.ThrowsAny<JsonException>(() => ThemeDocument.FromJson(json));
    }

    [Fact]
    public void FromJson_ToleratesCommentsAndTrailingCommas()
    {
        var doc = ThemeDocument.FromJson("{ // a theme\n \"name\": \"Hand written\", \"width\": 320, \"height\": 240, \"widgets\": [ { \"type\": \"text\", \"text\": \"x\" }, ], }");
        Assert.Equal("Hand written", doc.Name);
        Assert.Single(doc.Widgets);
    }

    [Theory]
    [InlineData("{\"schemaVersion\": 2}", "newer version")]
    [InlineData("{\"width\": 8}", "resolution")]
    [InlineData("{\"height\": 5000}", "resolution")]
    public void Validate_RejectsUnrenderableDocuments(string json, string message)
    {
        var ex = Assert.Throws<InvalidDataException>(() => ThemeDocument.FromJson(json));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void Validate_RejectsTooManyWidgets()
    {
        var doc = new ThemeDocument();
        for (var i = 0; i < 201; i++) doc.Widgets.Add(new TextWidget());
        Assert.Throws<InvalidDataException>(doc.Validate);
    }

    [Fact]
    public void Validate_SanitizesIdsPathsAndRanges()
    {
        var doc = new ThemeDocument
        {
            Id = "../../escape",
            Background = new ThemeBackground { Kind = BackgroundKind.Media, MediaFile = @"..\..\Windows\win.ini", Dim = 250 },
            Widgets =
            [
                new ImageWidget { Id = "", File = "/etc/passwd", Opacity = 7, Width = -5, Height = 0 },
                new ImageWidget { File = @"C:\Users\someone\secret.png", Opacity = -1 },
                new ImageWidget { File = "ok.png" },
            ],
        };
        doc.Validate();

        Assert.True(ThemeDocument.IsSafeRelativeFile(doc.Id));
        Assert.DoesNotContain("..", doc.Id);
        Assert.Null(doc.Background.MediaFile);
        Assert.Equal(100, doc.Background.Dim);
        var (a, b, c) = ((ImageWidget)doc.Widgets[0], (ImageWidget)doc.Widgets[1], (ImageWidget)doc.Widgets[2]);
        Assert.Null(a.File);
        Assert.Null(b.File);
        Assert.Equal("ok.png", c.File);
        Assert.False(string.IsNullOrWhiteSpace(a.Id));
        Assert.Equal((1d, 1d, 1d), (a.Opacity, a.Width, a.Height));
        Assert.Equal(0, b.Opacity);
        Assert.Equal(["ok.png"], doc.ReferencedFiles());
    }

    [Theory]
    [InlineData("logo.png", true)]
    [InlineData("my video.mp4", true)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("../x.png", false)]
    [InlineData(@"..\x.png", false)]
    [InlineData("sub/x.png", false)]
    [InlineData(@"C:\x.png", false)]
    [InlineData("/x.png", false)]
    [InlineData("x?.png", false)]
    [InlineData("x\0.png", false)]
    public void IsSafeRelativeFile(string name, bool safe) => Assert.Equal(safe, ThemeDocument.IsSafeRelativeFile(name));

    [Fact]
    public void ReferencedFiles_OnlyCountsMediaBackgroundAndImages()
    {
        var doc = EveryWidget();
        Assert.Equal(["bg.gif", "logo.png"], doc.ReferencedFiles());
        doc.Background.Kind = BackgroundKind.Gradient;   // media file kept but unused
        Assert.Equal(["logo.png"], doc.ReferencedFiles());
    }

    [Fact]
    public void Clones_AreIndependent()
    {
        var doc = EveryWidget();
        doc.IsBuiltIn = true;
        var copy = doc.DeepClone();
        Assert.False(copy.IsBuiltIn);
        ((TextWidget)copy.Widgets[0]).Text = "changed";
        Assert.Equal("Hello", ((TextWidget)doc.Widgets[0]).Text);

        var widget = doc.Widgets[5].Clone();
        Assert.IsType<GaugeWidget>(widget);
        Assert.NotEqual(doc.Widgets[5].Id, widget.Id);
        Assert.Equal(180, ((GaugeWidget)widget).SweepAngle);
    }

    [Fact]
    public void RangeWidget_DefaultsToMetricRange_AndRepairsInvertedRange()
    {
        Assert.Equal((20d, 100d), new GaugeWidget { Metric = MetricId.CpuTemperature }.Range());
        Assert.Equal((50d, 51d), new BarWidget { Min = 50, Max = 10 }.Range());
    }
}
