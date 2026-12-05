using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using TCC.Core.Color;
using TCC.Core.Sensors;
using TCC.Display;

namespace TCC.LcdStudio;

/// <summary>
/// Renders a <see cref="ThemeDocument"/> with live sensor data. Used both for the LCD and for the studio preview,
/// so what the editor shows is exactly what the panel receives.
/// </summary>
public sealed class ThemeContent : IDisplayContent
{
    private readonly Func<HardwareSnapshot> _snapshot;
    private readonly MetricHistory? _history;
    private readonly ILogger _log;
    private readonly Dictionary<string, IFrameSource?> _media = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string, bool), SKTypeface> _typefaces = new();
    private readonly Func<DateTime> _now;

    public ThemeContent(ThemeDocument theme, string? themeFolder, Func<HardwareSnapshot> snapshot, MetricHistory? history = null,
        ILogger? log = null, Func<DateTime>? now = null)
    {
        Theme = theme;
        ThemeFolder = themeFolder;
        _snapshot = snapshot;
        _history = history;
        _log = log ?? NullLogger.Instance;
        _now = now ?? (() => DateTime.Now);
    }

    /// <summary>The document being rendered. The editor mutates it in place and calls <see cref="DisplayController.Invalidate"/>.</summary>
    public ThemeDocument Theme { get; private set; }

    public string? ThemeFolder { get; }
    public string Name => Theme.Name;

    public TimeSpan? RefreshInterval
    {
        get
        {
            if (HasAnimatedMedia()) return TimeSpan.Zero;
            return Theme.Widgets.Any(w => w is MetricWidget or ClockWidget or RangeWidget) ? TimeSpan.FromMilliseconds(250) : null;
        }
    }

    /// <summary>Drops cached media (call after the background or an image widget's file changed).</summary>
    public void ReloadMedia()
    {
        lock (_media)
        {
            foreach (var m in _media.Values) m?.Dispose();
            _media.Clear();
        }
    }

    public void Render(SKCanvas canvas, int width, int height, TimeSpan time, DisplayOptions options)
    {
        var doc = Theme;
        var snapshot = _snapshot();
        _history?.Add(snapshot);
        canvas.Save();
        canvas.Scale((float)width / doc.Width, (float)height / doc.Height);
        DrawBackground(canvas, doc, time);
        foreach (var w in doc.Widgets)
        {
            if (!w.Visible || w.Opacity <= 0) continue;
            try
            {
                var layered = w.Opacity < 1;
                if (layered) canvas.SaveLayer(new SKPaint { Color = SKColors.White.WithAlpha((byte)(w.Opacity * 255)) });
                DrawWidget(canvas, w, snapshot, doc, time);
                if (layered) canvas.Restore();
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Widget {Id} failed to render", w.Id);
            }
        }
        canvas.Restore();
    }

    private bool HasAnimatedMedia()
    {
        if (Theme.Background is { Kind: BackgroundKind.Media, MediaFile: { } f } && GetMedia(f)?.Duration is not null) return true;
        return Theme.Widgets.OfType<ImageWidget>().Any(i => i.Visible && i.File is { } file && GetMedia(file)?.Duration is not null);
    }

    private IFrameSource? GetMedia(string file)
    {
        if (ThemeFolder is null || !ThemeDocument.IsSafeRelativeFile(file)) return null;
        lock (_media)
        {
            if (_media.TryGetValue(file, out var cached)) return cached;
            IFrameSource? source = null;
            try
            {
                var path = Path.Combine(ThemeFolder, file);
                var bg = Theme.Background;
                var video = new VideoOptions
                {
                    TrimStart = TimeSpan.FromSeconds(Math.Max(0, bg.TrimStartSeconds)),
                    TrimEnd = bg.TrimEndSeconds is { } e ? TimeSpan.FromSeconds(e) : null,
                    Loop = bg.Loop,
                };
                source = FrameSourceFactory.Open(path, video);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Theme media '{File}' could not be opened", file);
            }
            _media[file] = source;
            return source;
        }
    }

    private void DrawBackground(SKCanvas canvas, ThemeDocument doc, TimeSpan time)
    {
        var bg = doc.Background;
        var rect = new SKRect(0, 0, doc.Width, doc.Height);
        canvas.Clear(bg.Color.ToSk());
        switch (bg.Kind)
        {
            case BackgroundKind.Gradient:
            {
                var rad = bg.GradientAngle * Math.PI / 180;
                var cx = doc.Width / 2f;
                var cy = doc.Height / 2f;
                var len = (float)(Math.Abs(doc.Width * Math.Cos(rad)) + Math.Abs(doc.Height * Math.Sin(rad))) / 2;
                var dx = (float)Math.Cos(rad) * len;
                var dy = (float)Math.Sin(rad) * len;
                using var paint = new SKPaint();
                paint.Shader = SKShader.CreateLinearGradient(new SKPoint(cx - dx, cy - dy), new SKPoint(cx + dx, cy + dy),
                    [bg.Color.ToSk(), bg.GradientEnd.ToSk()], SKShaderTileMode.Clamp);
                canvas.DrawRect(rect, paint);
                break;
            }
            case BackgroundKind.Media when bg.MediaFile is { } file:
            {
                var frame = GetMedia(file)?.GetFrame(time);
                if (frame is not null)
                {
                    var dest = FrameComposer.ComputeDestination(frame.Width, frame.Height, doc.Width, doc.Height,
                        new DisplayOptions { Fit = bg.Fit });
                    canvas.DrawImage(frame, dest, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                }
                break;
            }
        }
        if (bg.Dim > 0)
        {
            using var dim = new SKPaint { Color = SKColors.Black.WithAlpha((byte)(bg.Dim * 255 / 100)) };
            canvas.DrawRect(rect, dim);
        }
    }

    private void DrawWidget(SKCanvas canvas, ThemeWidget w, HardwareSnapshot snapshot, ThemeDocument doc, TimeSpan time)
    {
        var rect = SKRect.Create((float)w.X, (float)w.Y, (float)w.Width, (float)w.Height);
        switch (w)
        {
            case TextWidget t:
                DrawText(canvas, t, t.Text, rect, t.Color);
                break;
            case ClockWidget c:
                string text;
                try { text = _now().ToString(c.Format, CultureInfo.CurrentCulture); }
                catch (FormatException) { text = "invalid format"; }
                DrawText(canvas, c, text, rect, c.Color);
                break;
            case MetricWidget m:
                DrawMetric(canvas, m, snapshot, doc, rect);
                break;
            case BarWidget b:
                DrawBar(canvas, b, snapshot, rect);
                break;
            case GaugeWidget g:
                DrawGauge(canvas, g, snapshot, doc, rect);
                break;
            case GraphWidget gr:
                DrawGraph(canvas, gr, rect);
                break;
            case ImageWidget i when i.File is { } file:
            {
                var frame = GetMedia(file)?.GetFrame(time);
                if (frame is null) break;
                var dest = FrameComposer.ComputeDestination(frame.Width, frame.Height, (int)Math.Max(1, rect.Width), (int)Math.Max(1, rect.Height),
                    new DisplayOptions { Fit = i.Fit });
                dest.Offset(rect.Left, rect.Top);
                canvas.Save();
                canvas.ClipRect(rect);
                canvas.DrawImage(frame, dest, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                canvas.Restore();
                break;
            }
            case ShapeWidget s:
                DrawShape(canvas, s, rect);
                break;
        }
    }

    private SKTypeface Typeface(string family, bool bold)
    {
        lock (_typefaces)
        {
            if (_typefaces.TryGetValue((family, bold), out var tf)) return tf;
            tf = SKTypeface.FromFamilyName(family, bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
                 ?? SKTypeface.Default;
            _typefaces[(family, bold)] = tf;
            return tf;
        }
    }

    /// <summary>Draws single-line text vertically centred in <paramref name="rect"/>, shrinking it to fit the width.</summary>
    private void DrawText(SKCanvas canvas, TextStyledWidget style, string text, SKRect rect, Rgb color, double? sizeOverride = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        using var font = new SKFont(Typeface(style.FontFamily, style.Bold), (float)(sizeOverride ?? style.FontSize));
        font.Subpixel = true;
        font.Edging = SKFontEdging.Antialias;
        var measured = font.MeasureText(text);
        if (measured > rect.Width && measured > 0) font.Size *= rect.Width / measured;
        var metrics = font.Metrics;
        var baseline = rect.MidY - (metrics.Ascent + metrics.Descent) / 2;
        var (x, align) = style.Align switch
        {
            TextAlign.Left => (rect.Left, SKTextAlign.Left),
            TextAlign.Right => (rect.Right, SKTextAlign.Right),
            _ => (rect.MidX, SKTextAlign.Center),
        };
        using var paint = new SKPaint { IsAntialias = true, Color = color.ToSk() };
        if (style.Shadow)
        {
            using var shadow = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha(160) };
            shadow.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(1, font.Size / 16));
            canvas.DrawText(text, x + font.Size / 24, baseline + font.Size / 18, align, font, shadow);
        }
        canvas.DrawText(text, x, baseline, align, font, paint);
    }

    private static Rgb ValueColor(MetricWidget m, double? value)
    {
        if (value is not { } v) return m.Color;
        if (m.CriticalAbove is { } c && v >= c) return m.CriticalColor;
        if (m.WarnAbove is { } w && v >= w) return m.WarnColor;
        return m.Color;
    }

    private void DrawMetric(SKCanvas canvas, MetricWidget m, HardwareSnapshot snapshot, ThemeDocument doc, SKRect rect)
    {
        var value = snapshot.Get(m.Metric);
        var text = MetricCatalog.Format(m.Metric, value, m.ShowUnit, doc.Fahrenheit, m.Decimals);
        var valueRect = rect;
        if (!string.IsNullOrWhiteSpace(m.Label))
        {
            var labelHeight = (float)(m.LabelSize * 1.3);
            var labelRect = new SKRect(rect.Left, rect.Top, rect.Right, rect.Top + labelHeight);
            valueRect = new SKRect(rect.Left, labelRect.Bottom, rect.Right, rect.Bottom);
            DrawText(canvas, m, m.Label, labelRect, m.LabelColor, m.LabelSize);
        }
        // Thresholds compare against the displayed unit, so a 90 °F warning means 90 °F.
        var display = value is { } v ? MetricCatalog.Convert(m.Metric, v, doc.Fahrenheit) : (double?)null;
        DrawText(canvas, m, text, valueRect, ValueColor(m, display));
    }

    private static double? Fraction(RangeWidget w, double? value)
    {
        if (value is not { } v) return null;
        var (min, max) = w.Range();
        return Math.Clamp((v - min) / (max - min), 0, 1);
    }

    private static SKColor FillColor(RangeWidget w, double fraction) =>
        (w.HighColor is { } hi ? Rgb.Lerp(w.Color, hi, fraction) : w.Color).ToSk();

    private static void DrawBar(SKCanvas canvas, BarWidget b, HardwareSnapshot snapshot, SKRect rect)
    {
        var r = (float)Math.Min(b.CornerRadius, Math.Min(rect.Width, rect.Height) / 2);
        using var track = new SKPaint { IsAntialias = true, Color = b.TrackColor.ToSk() };
        canvas.DrawRoundRect(rect, r, r, track);
        if (Fraction(b, snapshot.Get(b.Metric)) is not { } f || f <= 0) return;
        var fill = b.Vertical
            ? new SKRect(rect.Left, rect.Bottom - rect.Height * (float)f, rect.Right, rect.Bottom)
            : new SKRect(rect.Left, rect.Top, rect.Left + rect.Width * (float)f, rect.Bottom);
        using var paint = new SKPaint { IsAntialias = true, Color = FillColor(b, f) };
        canvas.Save();
        using (var clip = new SKRoundRect(rect, r, r)) canvas.ClipRoundRect(clip, antialias: true);
        canvas.DrawRect(fill, paint);
        canvas.Restore();
    }

    private void DrawGauge(SKCanvas canvas, GaugeWidget g, HardwareSnapshot snapshot, ThemeDocument doc, SKRect rect)
    {
        var size = Math.Min(rect.Width, rect.Height);
        var t = (float)Math.Min(g.Thickness, size / 3);
        var arcRect = SKRect.Create(rect.MidX - size / 2 + t / 2, rect.MidY - size / 2 + t / 2, size - t, size - t);
        using var track = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = t, StrokeCap = SKStrokeCap.Round, Color = g.TrackColor.ToSk() };
        using (var builder = new SKPathBuilder())
        {
            builder.AddArc(arcRect, (float)g.StartAngle, (float)g.SweepAngle);
            using var path = builder.Detach();
            canvas.DrawPath(path, track);
        }
        var value = snapshot.Get(g.Metric);
        if (Fraction(g, value) is { } f && f > 0)
        {
            using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = t, StrokeCap = SKStrokeCap.Round, Color = FillColor(g, f) };
            using var builder = new SKPathBuilder();
            builder.AddArc(arcRect, (float)g.StartAngle, (float)(g.SweepAngle * f));
            using var path = builder.Detach();
            canvas.DrawPath(path, paint);
        }
        var style = new TextWidget { FontFamily = g.FontFamily, Bold = true, Align = TextAlign.Center };
        if (g.ShowValue)
        {
            var text = MetricCatalog.Format(g.Metric, value, includeUnit: true, doc.Fahrenheit);
            var valueRect = SKRect.Create(arcRect.Left + t, rect.MidY - size * 0.16f, arcRect.Width - 2 * t, size * 0.3f);
            DrawText(canvas, style, text, valueRect, g.TextColor, size * 0.2);
        }
        if (g.ShowLabel)
        {
            var label = MetricCatalog.Get(g.Metric).ShortName;
            var labelRect = SKRect.Create(arcRect.Left + t, rect.MidY + size * 0.14f, arcRect.Width - 2 * t, size * 0.16f);
            style.Bold = false;
            DrawText(canvas, style, label, labelRect, g.TrackColor == g.TextColor ? g.Color : Rgb.Lerp(g.TextColor, g.TrackColor, 0.35), size * 0.1);
        }
    }

    private void DrawGraph(SKCanvas canvas, GraphWidget g, SKRect rect)
    {
        using var bgPaint = new SKPaint { IsAntialias = true, Color = g.TrackColor.ToSk() };
        canvas.DrawRoundRect(rect, 6, 6, bgPaint);
        var points = _history?.Get(g.Metric, Math.Clamp(g.Points, 2, 600)) ?? [];
        if (points.Length < 2) return;
        var (min, max) = g.Range();
        if (g.AutoScale)
        {
            min = points.Min();
            max = points.Max();
            var pad = Math.Max(1, (max - min) * 0.1);
            min -= pad;
            max += pad;
        }
        var count = Math.Clamp(g.Points, 2, 600);
        var step = rect.Width / (count - 1);
        var startX = rect.Right - step * (points.Length - 1);
        using var lineBuilder = new SKPathBuilder();
        for (var i = 0; i < points.Length; i++)
        {
            var f = (float)Math.Clamp((points[i] - min) / (max - min), 0, 1);
            var p = new SKPoint(startX + i * step, rect.Bottom - 2 - f * (rect.Height - 4));
            if (i == 0) lineBuilder.MoveTo(p); else lineBuilder.LineTo(p);
        }
        using var line = lineBuilder.Snapshot();
        canvas.Save();
        canvas.ClipRect(rect);
        if (g.Fill)
        {
            using var areaBuilder = new SKPathBuilder(line);
            areaBuilder.LineTo(rect.Right, rect.Bottom);
            areaBuilder.LineTo(startX, rect.Bottom);
            areaBuilder.Close();
            using var area = areaBuilder.Detach();
            using var fill = new SKPaint { IsAntialias = true };
            fill.Shader = SKShader.CreateLinearGradient(new SKPoint(0, rect.Top), new SKPoint(0, rect.Bottom),
                [g.Color.ToSk(110), g.Color.ToSk(10)], SKShaderTileMode.Clamp);
            canvas.DrawPath(area, fill);
        }
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = (float)g.LineWidth, Color = g.Color.ToSk(), StrokeJoin = SKStrokeJoin.Round };
        canvas.DrawPath(line, stroke);
        canvas.Restore();
    }

    private static void DrawShape(SKCanvas canvas, ShapeWidget s, SKRect rect)
    {
        var r = (float)s.CornerRadius;
        if (s.Shape == ShapeKind.Line)
        {
            using var linePaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = (float)Math.Max(1, s.StrokeWidth), Color = (s.Stroke ?? s.Fill ?? Rgb.White).ToSk(), StrokeCap = SKStrokeCap.Round };
            canvas.DrawLine(rect.Left, rect.MidY, rect.Right, rect.MidY, linePaint);
            return;
        }
        if (s.Fill is { } fill)
        {
            using var paint = new SKPaint { IsAntialias = true, Color = fill.ToSk() };
            if (s.Shape == ShapeKind.Ellipse) canvas.DrawOval(rect, paint); else canvas.DrawRoundRect(rect, r, r, paint);
        }
        if (s.Stroke is { } stroke && s.StrokeWidth > 0)
        {
            var inset = rect;
            inset.Inflate(-(float)s.StrokeWidth / 2, -(float)s.StrokeWidth / 2);
            using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = (float)s.StrokeWidth, Color = stroke.ToSk() };
            if (s.Shape == ShapeKind.Ellipse) canvas.DrawOval(inset, paint); else canvas.DrawRoundRect(inset, r, r, paint);
        }
    }

    public void Dispose()
    {
        ReloadMedia();
        lock (_typefaces)
        {
            foreach (var tf in _typefaces.Values) if (!ReferenceEquals(tf, SKTypeface.Default)) tf.Dispose();
            _typefaces.Clear();
        }
    }
}
