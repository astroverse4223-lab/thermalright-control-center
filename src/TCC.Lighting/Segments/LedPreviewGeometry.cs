namespace TCC.Lighting.Segments;

public enum LedPreviewShape
{
    Dot,
    HorizontalBar,
    VerticalBar,
}

/// <summary>Position of one LED in a normalized (0..1) preview canvas.</summary>
public sealed record LedPreviewPoint(int Index, double X, double Y, LedPreviewShape Shape, string Zone);

/// <summary>
/// Schematic LED positions for on-screen previews. The Magic Qube preview reproduces its two 3-LED-per-segment digits,
/// four indicator pairs and border contour; other models are drawn as one row of LEDs per lighting zone.
/// The preview is schematic: it shows which LEDs are lit and their colors, not the exact physical shape.
/// </summary>
public static class LedPreviewGeometry
{
    public static double AspectRatio(SegmentLayout layout) => layout is MagicQubeLayout ? 1.0 : 2.2;

    public static IReadOnlyList<LedPreviewPoint> For(SegmentLayout layout) =>
        layout is MagicQubeLayout ? MagicQube() : ByZone(layout);

    /// <summary>Segment centre lines for a digit box of size 1×2: start/end points per segment letter.</summary>
    private static readonly Dictionary<char, (double X1, double Y1, double X2, double Y2)> SegmentLines = new()
    {
        ['a'] = (0.15, 0, 0.85, 0),
        ['b'] = (1, 0.15, 1, 0.85),
        ['c'] = (1, 1.15, 1, 1.85),
        ['d'] = (0.15, 2, 0.85, 2),
        ['e'] = (0, 1.15, 0, 1.85),
        ['f'] = (0, 0.15, 0, 0.85),
        ['g'] = (0.15, 1, 0.85, 1),
    };

    /// <summary>Points for a digit with <paramref name="perSegment"/> LEDs per segment in the given wire order.</summary>
    public static IEnumerable<LedPreviewPoint> Digit(int baseLed, string wireOrder, int perSegment, double x, double y, double scale, string zone)
    {
        for (var s = 0; s < wireOrder.Length; s++)
        {
            var (x1, y1, x2, y2) = SegmentLines[wireOrder[s]];
            var horizontal = y1 == y2;
            for (var k = 0; k < perSegment; k++)
            {
                var t = (k + 0.5) / perSegment;
                yield return new LedPreviewPoint(baseLed + s * perSegment + k,
                    x + (x1 + (x2 - x1) * t) * scale,
                    y + (y1 + (y2 - y1) * t) * scale,
                    horizontal ? LedPreviewShape.HorizontalBar : LedPreviewShape.VerticalBar, zone);
            }
        }
    }

    private static IReadOnlyList<LedPreviewPoint> MagicQube()
    {
        var points = new List<LedPreviewPoint>();
        const double scale = 0.2;
        points.AddRange(Digit(21, "cdegbaf", 3, 0.24, 0.28, scale, "digits")); // left digit
        points.AddRange(Digit(0, "cdegbaf", 3, 0.56, 0.28, scale, "digits"));  // right digit
        // Indicator pairs, clockwise from top-left: CPU °C, GPU °C, GPU %, CPU %. The lower pair sits inside the border arc.
        (int a, double x, double y)[] indicators = [(42, 0.12, 0.16), (44, 0.88, 0.16), (46, 0.70, 0.80), (48, 0.30, 0.80)];
        foreach (var (a, x, y) in indicators)
        {
            points.Add(new LedPreviewPoint(a, x - 0.025, y, LedPreviewShape.Dot, "indicators"));
            points.Add(new LedPreviewPoint(a + 1, x + 0.025, y, LedPreviewShape.Dot, "indicators"));
        }
        // Border contour: 15 LEDs around the lower edge and sides.
        for (var i = 0; i < 15; i++)
        {
            var t = i / 14.0;
            var angle = Math.PI * (1.05 - 1.1 * t);   // sweep from left to right underneath
            points.Add(new LedPreviewPoint(50 + i, 0.5 + 0.46 * Math.Cos(angle), 0.62 + 0.34 * Math.Sin(angle) * 1.0, LedPreviewShape.Dot, "border"));
        }
        return points;
    }

    private static IReadOnlyList<LedPreviewPoint> ByZone(SegmentLayout layout)
    {
        var points = new List<LedPreviewPoint>();
        var zones = layout.Zones;
        var seen = new HashSet<int>();
        var rows = zones.Count + 1;
        for (var z = 0; z < zones.Count; z++)
        {
            var leds = zones[z].Leds.Where(seen.Add).ToList();
            AddRow(points, leds, (z + 0.5) / rows, zones[z].Id);
        }
        var rest = Enumerable.Range(0, layout.LedCount).Where(seen.Add).ToList();
        if (rest.Count > 0) AddRow(points, rest, (zones.Count + 0.5) / rows, "other");
        return points;
    }

    private static void AddRow(List<LedPreviewPoint> points, IReadOnlyList<int> leds, double y, string zone)
    {
        var perLine = Math.Max(1, Math.Min(leds.Count, 40));
        for (var i = 0; i < leds.Count; i++)
        {
            var line = i / perLine;
            var col = i % perLine;
            points.Add(new LedPreviewPoint(leds[i], (col + 0.5) / perLine, y + line * 0.04, LedPreviewShape.Dot, zone));
        }
    }
}
