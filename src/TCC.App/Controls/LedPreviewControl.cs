using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TCC.Lighting;
using TCC.Lighting.Segments;
using Windows.UI;

namespace TCC.App.Controls;

/// <summary>
/// Live schematic of an LED device: every LED is drawn at its preview position and colored from the latest frame.
/// Unlit LEDs (segments switched off by the digit renderer) are drawn as dim outlines.
/// </summary>
public sealed class LedPreviewControl : Grid
{
    private readonly Canvas _canvas = new();
    private readonly Dictionary<int, Shape> _shapes = new();
    private readonly SolidColorBrush _offBrush = new(Color.FromArgb(255, 0x24, 0x28, 0x30));
    private IReadOnlyList<LedPreviewPoint> _points = [];
    private double _aspect = 1;

    public LedPreviewControl()
    {
        Children.Add(_canvas);
        SizeChanged += (_, _) => Layout();
    }

    public void SetLayout(SegmentLayout? layout)
    {
        _canvas.Children.Clear();
        _shapes.Clear();
        if (layout is null)
        {
            _points = [];
            return;
        }
        _points = LedPreviewGeometry.For(layout);
        _aspect = LedPreviewGeometry.AspectRatio(layout);
        foreach (var p in _points)
        {
            Shape shape = p.Shape == LedPreviewShape.Dot
                ? new Ellipse()
                : new Rectangle { RadiusX = 3, RadiusY = 3 };
            shape.Fill = _offBrush;
            _shapes[p.Index] = shape;
            _canvas.Children.Add(shape);
        }
        Layout();
    }

    private void Layout()
    {
        if (_points.Count == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        var w = Math.Min(ActualWidth, ActualHeight * _aspect);
        var h = w / _aspect;
        var ox = (ActualWidth - w) / 2;
        var oy = (ActualHeight - h) / 2;
        var dot = Math.Max(4, Math.Min(w, h) * (_aspect > 1.5 ? 0.025 : 0.04));
        foreach (var p in _points)
        {
            var shape = _shapes[p.Index];
            var (sw, sh) = p.Shape switch
            {
                LedPreviewShape.HorizontalBar => (dot * 1.25, dot * 0.7),
                LedPreviewShape.VerticalBar => (dot * 0.7, dot * 1.25),
                _ => (dot, dot),
            };
            shape.Width = sw;
            shape.Height = sh;
            Canvas.SetLeft(shape, ox + p.X * w - sw / 2);
            Canvas.SetTop(shape, oy + p.Y * h - sh / 2);
        }
    }

    public void Update(LedFrame frame)
    {
        for (var i = 0; i < frame.Colors.Length; i++)
        {
            if (!_shapes.TryGetValue(i, out var shape)) continue;
            var lit = i < frame.Lit.Length && frame.Lit[i];
            var c = frame.Colors[i];
            if (!lit || (c.R | c.G | c.B) == 0)
            {
                if (!ReferenceEquals(shape.Fill, _offBrush)) shape.Fill = _offBrush;
                continue;
            }
            if (shape.Fill is SolidColorBrush b && b != _offBrush) b.Color = c.ToColor();
            else shape.Fill = new SolidColorBrush(c.ToColor());
        }
    }
}
