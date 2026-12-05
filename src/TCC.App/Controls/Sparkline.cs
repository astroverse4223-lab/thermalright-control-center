using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace TCC.App.Controls;

/// <summary>A lightweight line chart for metric history (vector, scales with the control).</summary>
public sealed class Sparkline : Grid
{
    private readonly Polyline _line = new() { StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
    private readonly Polygon _area = new();
    private double[] _values = [];
    private double _min, _max = 100;

    public Sparkline()
    {
        Children.Add(_area);
        Children.Add(_line);
        Stroke = Ui.Accent;
        SizeChanged += (_, _) => Redraw();
        MinHeight = 32;
    }

    public Color Stroke
    {
        set
        {
            _line.Stroke = new SolidColorBrush(value);
            _area.Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = value.WithAlpha(90), Offset = 0 },
                    new GradientStop { Color = value.WithAlpha(0), Offset = 1 },
                },
            };
        }
    }

    /// <summary>Number of points the full width represents.</summary>
    public int Capacity { get; set; } = 120;

    public void SetValues(double[] values, double min, double max)
    {
        _values = values;
        _min = min;
        _max = max > min ? max : min + 1;
        Redraw();
    }

    private void Redraw()
    {
        var w = ActualWidth;
        var h = ActualHeight;
        var line = new PointCollection();
        var area = new PointCollection();
        if (w <= 0 || h <= 0 || _values.Length < 2)
        {
            _line.Points = line;
            _area.Points = area;
            return;
        }
        var count = Math.Max(Capacity, _values.Length);
        var step = w / (count - 1);
        var start = w - step * (_values.Length - 1);
        for (var i = 0; i < _values.Length; i++)
        {
            var f = Math.Clamp((_values[i] - _min) / (_max - _min), 0, 1);
            line.Add(new Point(start + i * step, h - 1 - f * (h - 2)));
        }
        foreach (var p in line) area.Add(p);
        area.Add(new Point(w, h));
        area.Add(new Point(start, h));
        _line.Points = line;
        _area.Points = area;
    }
}
