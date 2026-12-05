using TCC.Core.Color;
using TCC.Core.Sensors;

namespace TCC.LcdStudio;

/// <summary>
/// Themes shipped with the application. They are generated in code (no bundled third-party artwork), adapt to any
/// panel resolution and use only metrics; unavailable metrics show "--".
/// </summary>
public static class StarterThemes
{
    private static readonly Rgb Accent = new(64, 156, 255);
    private static readonly Rgb Muted = new(140, 150, 165);
    private static readonly Rgb Track = new(36, 40, 48);

    public static IReadOnlyList<ThemeDocument> Create(int width, int height) =>
    [
        Dashboard(width, height),
        Gauges(width, height),
        Minimal(width, height),
        Graphs(width, height),
        Clock(width, height),
    ];

    private static ThemeDocument New(string id, string name, string description, int w, int h) => new()
    {
        Id = id,
        Name = name,
        Description = description,
        Author = "Built-in",
        Width = w,
        Height = h,
        IsBuiltIn = true,
    };

    /// <summary>CPU and GPU temperature/usage with bars — the default.</summary>
    public static ThemeDocument Dashboard(int w, int h)
    {
        var doc = New("builtin-dashboard", "Dashboard", "CPU and GPU temperature and usage with bars.", w, h);
        doc.Background = new ThemeBackground { Kind = BackgroundKind.Gradient, Color = new(10, 12, 16), GradientEnd = new(16, 28, 52), GradientAngle = 60 };
        var half = h / 2.0;
        foreach (var (row, (tempId, loadId, title)) in new[]
                 {
                     (MetricId.CpuTemperature, MetricId.CpuLoad, "CPU"),
                     (MetricId.GpuTemperature, MetricId.GpuLoad, "GPU"),
                 }.Select((x, i) => (i, x)))
        {
            var top = row * half;
            doc.Widgets.Add(new TextWidget { Name = $"{title} title", Text = title, X = w * 0.06, Y = top + half * 0.08, Width = w * 0.4, Height = half * 0.2, FontSize = half * 0.16, Bold = true, Color = Accent, Align = TextAlign.Left });
            doc.Widgets.Add(new MetricWidget { Name = $"{title} temperature", Metric = tempId, X = w * 0.06, Y = top + half * 0.26, Width = w * 0.5, Height = half * 0.42, FontSize = half * 0.36, Bold = true, Align = TextAlign.Left, WarnAbove = 80, CriticalAbove = 90 });
            doc.Widgets.Add(new MetricWidget { Name = $"{title} usage", Metric = loadId, X = w * 0.54, Y = top + half * 0.30, Width = w * 0.4, Height = half * 0.34, FontSize = half * 0.26, Color = Muted, Align = TextAlign.Right });
            doc.Widgets.Add(new BarWidget { Name = $"{title} usage bar", Metric = loadId, X = w * 0.06, Y = top + half * 0.74, Width = w * 0.88, Height = half * 0.1, Color = Accent, HighColor = new(255, 90, 90), TrackColor = Track });
        }
        doc.Widgets.Add(new ShapeWidget { Name = "Divider", Shape = ShapeKind.Line, X = w * 0.06, Y = half - 1, Width = w * 0.88, Height = 2, Stroke = Track, StrokeWidth = 2 });
        return doc;
    }

    /// <summary>Two ring gauges.</summary>
    public static ThemeDocument Gauges(int w, int h)
    {
        var doc = New("builtin-gauges", "Twin gauges", "Ring gauges for CPU and GPU load.", w, h);
        doc.Background = new ThemeBackground { Kind = BackgroundKind.Color, Color = new(8, 9, 12) };
        var landscape = w >= h * 1.3;
        var size = landscape ? Math.Min(w / 2.0, h) * 0.86 : Math.Min(w, h / 2.0) * 0.86;
        for (var i = 0; i < 2; i++)
        {
            var cx = landscape ? w * (i == 0 ? 0.25 : 0.75) : w / 2.0;
            var cy = landscape ? h / 2.0 : h * (i == 0 ? 0.25 : 0.75);
            doc.Widgets.Add(new GaugeWidget
            {
                Name = i == 0 ? "CPU gauge" : "GPU gauge",
                Metric = i == 0 ? MetricId.CpuLoad : MetricId.GpuLoad,
                X = cx - size / 2, Y = cy - size / 2, Width = size, Height = size,
                Thickness = size * 0.09,
                Color = i == 0 ? Accent : new Rgb(120, 220, 160),
                HighColor = new Rgb(255, 90, 90),
                TrackColor = Track,
            });
        }
        return doc;
    }

    /// <summary>One large number, ideal for small square panels.</summary>
    public static ThemeDocument Minimal(int w, int h)
    {
        var doc = New("builtin-minimal", "Minimal", "A single large GPU temperature readout.", w, h);
        doc.Background = new ThemeBackground { Kind = BackgroundKind.Color, Color = Rgb.Black };
        doc.Widgets.Add(new MetricWidget { Name = "Value", Metric = MetricId.GpuTemperature, X = 0, Y = h * 0.22, Width = w, Height = h * 0.5, FontSize = Math.Min(w, h) * 0.34, Bold = true, WarnAbove = 80, CriticalAbove = 90 });
        doc.Widgets.Add(new TextWidget { Name = "Caption", Text = "GPU", X = 0, Y = h * 0.7, Width = w, Height = h * 0.12, FontSize = Math.Min(w, h) * 0.08, Color = Accent });
        return doc;
    }

    /// <summary>History graphs.</summary>
    public static ThemeDocument Graphs(int w, int h)
    {
        var doc = New("builtin-graphs", "History", "Sixty-second history graphs for CPU and GPU load.", w, h);
        doc.Background = new ThemeBackground { Kind = BackgroundKind.Color, Color = new(10, 11, 14) };
        var pad = Math.Min(w, h) * 0.05;
        var rowH = (h - pad * 3) / 2;
        var items = new[] { (MetricId.CpuLoad, "CPU", Accent), (MetricId.GpuLoad, "GPU", new Rgb(120, 220, 160)) };
        for (var i = 0; i < items.Length; i++)
        {
            var (metric, label, color) = items[i];
            var top = pad + i * (rowH + pad);
            doc.Widgets.Add(new GraphWidget { Name = $"{label} graph", Metric = metric, X = pad, Y = top, Width = w - pad * 2, Height = rowH, Color = color, TrackColor = new(20, 22, 28) });
            doc.Widgets.Add(new TextWidget { Name = $"{label} label", Text = label, X = pad * 1.6, Y = top + pad * 0.4, Width = w * 0.3, Height = rowH * 0.22, FontSize = rowH * 0.16, Bold = true, Color = color, Align = TextAlign.Left });
            doc.Widgets.Add(new MetricWidget { Name = $"{label} value", Metric = metric, X = w * 0.5, Y = top + pad * 0.4, Width = w * 0.5 - pad * 1.6, Height = rowH * 0.22, FontSize = rowH * 0.16, Align = TextAlign.Right });
        }
        return doc;
    }

    /// <summary>Clock and date with a small status line.</summary>
    public static ThemeDocument Clock(int w, int h)
    {
        var doc = New("builtin-clock", "Clock", "Time and date with CPU and GPU usage.", w, h);
        doc.Background = new ThemeBackground { Kind = BackgroundKind.Gradient, Color = new(12, 14, 20), GradientEnd = new(28, 20, 48), GradientAngle = 120 };
        var s = Math.Min(w, h);
        doc.Widgets.Add(new ClockWidget { Name = "Time", Format = "HH:mm", X = 0, Y = h * 0.18, Width = w, Height = h * 0.36, FontSize = s * 0.28, Bold = true });
        doc.Widgets.Add(new ClockWidget { Name = "Date", Format = "dddd d MMMM", X = 0, Y = h * 0.52, Width = w, Height = h * 0.12, FontSize = s * 0.075, Color = Muted });
        doc.Widgets.Add(new MetricWidget { Name = "CPU", Metric = MetricId.CpuLoad, Label = "CPU", X = w * 0.1, Y = h * 0.7, Width = w * 0.38, Height = h * 0.2, FontSize = s * 0.08, LabelSize = s * 0.05, LabelColor = Accent });
        doc.Widgets.Add(new MetricWidget { Name = "GPU", Metric = MetricId.GpuLoad, Label = "GPU", X = w * 0.52, Y = h * 0.7, Width = w * 0.38, Height = h * 0.2, FontSize = s * 0.08, LabelSize = s * 0.05, LabelColor = Accent });
        return doc;
    }
}
