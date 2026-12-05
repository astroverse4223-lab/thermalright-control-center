using System.Text.Json;
using System.Text.Json.Serialization;
using TCC.Core.Color;
using TCC.Core.Sensors;
using TCC.Display;

namespace TCC.LcdStudio;

public enum BackgroundKind
{
    Color,
    Gradient,
    Media,
}

public enum TextAlign
{
    Left,
    Center,
    Right,
}

/// <summary>Theme background: a color, a two-color gradient or a media file (image, GIF or video) stored in the theme folder.</summary>
public sealed class ThemeBackground
{
    public BackgroundKind Kind { get; set; } = BackgroundKind.Color;
    public Rgb Color { get; set; } = new(14, 16, 20);
    public Rgb GradientEnd { get; set; } = new(20, 40, 80);
    /// <summary>Gradient direction in degrees (0 = left→right, 90 = top→bottom).</summary>
    public double GradientAngle { get; set; } = 90;
    /// <summary>File name relative to the theme folder.</summary>
    public string? MediaFile { get; set; }
    public FitMode Fit { get; set; } = FitMode.Fill;
    public double TrimStartSeconds { get; set; }
    public double? TrimEndSeconds { get; set; }
    public bool Loop { get; set; } = true;
    /// <summary>0-100; dims the media so widgets stay readable.</summary>
    public int Dim { get; set; }
}

/// <summary>A complete LCD layout: background plus widgets, authored at a design resolution.</summary>
public sealed class ThemeDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "Untitled theme";
    public string? Author { get; set; }
    public string? Description { get; set; }
    /// <summary>Design resolution in logical (as-viewed) orientation.</summary>
    public int Width { get; set; } = 320;
    public int Height { get; set; } = 320;
    public ThemeBackground Background { get; set; } = new();
    public List<ThemeWidget> Widgets { get; set; } = [];
    public bool Fahrenheit { get; set; }
    public DateTimeOffset Modified { get; set; } = DateTimeOffset.Now;
    /// <summary>True for themes shipped with the application (read-only; duplicate to edit).</summary>
    [JsonIgnore] public bool IsBuiltIn { get; set; }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static ThemeDocument FromJson(string json)
    {
        var doc = JsonSerializer.Deserialize<ThemeDocument>(json, JsonOptions) ?? throw new InvalidDataException("Empty theme file");
        doc.Validate();
        return doc;
    }

    public ThemeDocument DeepClone()
    {
        var copy = FromJson(ToJson());
        copy.IsBuiltIn = false;
        return copy;
    }

    /// <summary>Clamps values and rejects documents that could not render safely.</summary>
    public void Validate()
    {
        if (SchemaVersion > CurrentSchemaVersion)
            throw new InvalidDataException($"Theme was made with a newer version (schema {SchemaVersion}); please update the application.");
        if (Width is < 16 or > 4096 || Height is < 16 or > 4096) throw new InvalidDataException("Theme resolution is out of range.");
        if (Widgets.Count > 200) throw new InvalidDataException("Theme has too many widgets (max 200).");
        if (string.IsNullOrWhiteSpace(Id) || Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Id.Contains(".."))
            Id = Guid.NewGuid().ToString("N")[..12];
        if (Background.MediaFile is { } media && !IsSafeRelativeFile(media)) Background.MediaFile = null;
        foreach (var w in Widgets)
        {
            if (string.IsNullOrWhiteSpace(w.Id)) w.Id = Guid.NewGuid().ToString("N")[..8];
            w.Opacity = Math.Clamp(w.Opacity, 0, 1);
            w.Width = Math.Max(1, w.Width);
            w.Height = Math.Max(1, w.Height);
            if (w is ImageWidget img && img.File is { } f && !IsSafeRelativeFile(f)) img.File = null;
        }
        Background.Dim = Math.Clamp(Background.Dim, 0, 100);
    }

    /// <summary>A media reference must be a plain file name inside the theme folder.</summary>
    public static bool IsSafeRelativeFile(string name) =>
        !string.IsNullOrWhiteSpace(name) && name == Path.GetFileName(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name != "." && name != "..";

    /// <summary>All media files referenced by this theme.</summary>
    public IEnumerable<string> ReferencedFiles()
    {
        if (Background.Kind == BackgroundKind.Media && Background.MediaFile is { } m) yield return m;
        foreach (var w in Widgets)
            if (w is ImageWidget { File: { } f }) yield return f;
    }
}

/// <summary>Base class of every widget. Coordinates are in theme design pixels.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(TextWidget), "text")]
[JsonDerivedType(typeof(MetricWidget), "metric")]
[JsonDerivedType(typeof(ClockWidget), "clock")]
[JsonDerivedType(typeof(ImageWidget), "image")]
[JsonDerivedType(typeof(BarWidget), "bar")]
[JsonDerivedType(typeof(GaugeWidget), "gauge")]
[JsonDerivedType(typeof(GraphWidget), "graph")]
[JsonDerivedType(typeof(ShapeWidget), "shape")]
public abstract class ThemeWidget
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 100;
    public double Height { get; set; } = 40;
    public double Opacity { get; set; } = 1;
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }

    [JsonIgnore] public abstract string Kind { get; }

    public ThemeWidget Clone()
    {
        var json = JsonSerializer.Serialize<ThemeWidget>(this, ThemeDocument.JsonOptions);
        var copy = JsonSerializer.Deserialize<ThemeWidget>(json, ThemeDocument.JsonOptions)!;
        copy.Id = Guid.NewGuid().ToString("N")[..8];
        return copy;
    }
}

/// <summary>Shared font settings.</summary>
public abstract class TextStyledWidget : ThemeWidget
{
    public string FontFamily { get; set; } = "Bahnschrift";
    public double FontSize { get; set; } = 28;
    public bool Bold { get; set; }
    public Rgb Color { get; set; } = Rgb.White;
    public TextAlign Align { get; set; } = TextAlign.Center;
    public bool Shadow { get; set; }
}

public sealed class TextWidget : TextStyledWidget
{
    public string Text { get; set; } = "Text";
    public override string Kind => "Text";
}

/// <summary>A live sensor value. Unavailable metrics render as "--".</summary>
public sealed class MetricWidget : TextStyledWidget
{
    public MetricId Metric { get; set; } = MetricId.CpuLoad;
    public bool ShowUnit { get; set; } = true;
    public string? Label { get; set; }
    public Rgb LabelColor { get; set; } = new(150, 160, 175);
    public double LabelSize { get; set; } = 14;
    public int? Decimals { get; set; }
    /// <summary>Optional thresholds that recolor the value (e.g. hot temperatures).</summary>
    public double? WarnAbove { get; set; }
    public Rgb WarnColor { get; set; } = new(255, 176, 32);
    public double? CriticalAbove { get; set; }
    public Rgb CriticalColor { get; set; } = new(255, 64, 64);
    public override string Kind => "Sensor value";
}

public sealed class ClockWidget : TextStyledWidget
{
    /// <summary>.NET date/time format string, e.g. "HH:mm", "hh:mm tt", "ddd d MMM".</summary>
    public string Format { get; set; } = "HH:mm";
    public override string Kind => "Clock / date";
}

public sealed class ImageWidget : ThemeWidget
{
    /// <summary>File name inside the theme folder (PNG/JPG/GIF/WebP).</summary>
    public string? File { get; set; }
    public FitMode Fit { get; set; } = FitMode.Fit;
    public override string Kind => "Image";
}

/// <summary>Common settings for widgets that visualise a metric within a range.</summary>
public abstract class RangeWidget : ThemeWidget
{
    public MetricId Metric { get; set; } = MetricId.CpuLoad;
    /// <summary>Null = use the metric's default range.</summary>
    public double? Min { get; set; }
    public double? Max { get; set; }
    public Rgb Color { get; set; } = new(64, 156, 255);
    public Rgb TrackColor { get; set; } = new(40, 44, 52);
    /// <summary>When set, the fill fades from <see cref="Color"/> to this color as the value rises.</summary>
    public Rgb? HighColor { get; set; }

    public (double Min, double Max) Range()
    {
        var info = MetricCatalog.Get(Metric);
        var min = Min ?? info.Min;
        var max = Max ?? info.Max;
        return max > min ? (min, max) : (min, min + 1);
    }
}

public sealed class BarWidget : RangeWidget
{
    public bool Vertical { get; set; }
    public double CornerRadius { get; set; } = 6;
    public override string Kind => "Bar";
}

public sealed class GaugeWidget : RangeWidget
{
    public double Thickness { get; set; } = 14;
    public double StartAngle { get; set; } = 135;
    public double SweepAngle { get; set; } = 270;
    public bool ShowValue { get; set; } = true;
    public bool ShowLabel { get; set; } = true;
    public Rgb TextColor { get; set; } = Rgb.White;
    public string FontFamily { get; set; } = "Bahnschrift";
    public override string Kind => "Gauge";
}

public sealed class GraphWidget : RangeWidget
{
    /// <summary>Number of samples shown (samples arrive at the monitoring interval, 1 s by default).</summary>
    public int Points { get; set; } = 60;
    public bool Fill { get; set; } = true;
    public double LineWidth { get; set; } = 2;
    public bool AutoScale { get; set; }
    public override string Kind => "Graph";
}

public enum ShapeKind
{
    Rectangle,
    Ellipse,
    Line,
}

public sealed class ShapeWidget : ThemeWidget
{
    public ShapeKind Shape { get; set; } = ShapeKind.Rectangle;
    /// <summary>Null = no fill. Always serialized: the default is non-null, so an omitted null would come back filled.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public Rgb? Fill { get; set; } = new(30, 34, 42);
    public Rgb? Stroke { get; set; }
    public double StrokeWidth { get; set; } = 2;
    public double CornerRadius { get; set; } = 12;
    public override string Kind => "Shape";
}
