using TCC.Core.Color;
using TCC.Lighting.Segments;

namespace TCC.Lighting;

/// <summary>One rendered LED frame in logical order, plus what is shown on the digits.</summary>
public sealed record LedFrame(Rgb[] Colors, bool[] Lit, int Page, string PageName, DateTimeOffset RenderedAt);

/// <summary>
/// Stateless, time-based effect renderer. Timing matches the original software at speed 1.0
/// (breathing ≈ 2 s, color cycle ≈ 5 s, rainbow ≈ 5.8 s per revolution) but is computed from wall-clock time,
/// so speed is adjustable and independent of the frame rate.
/// </summary>
public static class EffectEngine
{
    public const double BreathingPeriod = 2.0;
    public const double ColorCyclePeriod = 5.04;
    public const double RainbowPeriod = 5.76;

    /// <summary>Temperature / load gradient (°C or %): cyan → green → yellow → orange → red.</summary>
    public static readonly (double Value, Rgb Color)[] LinkedGradient =
    [
        (30, new Rgb(0, 255, 255)),
        (50, new Rgb(0, 255, 0)),
        (70, new Rgb(255, 255, 0)),
        (90, new Rgb(255, 110, 0)),
        (100, new Rgb(255, 0, 0)),
    ];

    public static readonly Rgb[] Presets =
    [
        new(255, 0, 42), new(255, 110, 0), new(255, 255, 0), new(0, 255, 0),
        new(0, 255, 255), new(0, 91, 255), new(214, 0, 255), new(255, 255, 255),
    ];

    public static LedFrame Render(SegmentLayout layout, LedDeviceSettings settings, SegmentInput input, double timeSeconds, int page)
    {
        var colors = new Rgb[layout.LedCount];
        var showsReading = settings.ShowMetrics && layout.HasDigits;
        var lit = showsReading ? layout.Render(input, page) : Enumerable.Repeat(true, layout.LedCount).ToArray();
        // The reading on the digits, for UI captions; empty when the digits show no reading.
        var pageName = showsReading && layout.Pages.Count > 0 ? layout.Pages[page % layout.Pages.Count].Name : "";

        if (!settings.Enabled)
            return new LedFrame(colors, new bool[layout.LedCount], page, "", DateTimeOffset.Now);

        foreach (var zone in layout.Zones)
        {
            var z = settings.ForZone(zone.Id);
            var brightness = z.Brightness / 100.0 * settings.Brightness / 100.0;
            var groups = zone.ColorGroups;
            for (var gi = 0; gi < groups.Count; gi++)
            {
                var offset = zone.SpreadFullSpectrum ? (double)gi / groups.Count : gi * 0.05;
                var c = ColorFor(z, timeSeconds, offset, input).Scale(brightness);
                foreach (var led in groups[gi])
                    if (led < colors.Length) colors[led] = c;
            }
        }

        for (var i = 0; i < colors.Length; i++)
            if (!lit[i]) colors[i] = Rgb.Black;

        return new LedFrame(colors, lit, page, pageName, DateTimeOffset.Now);
    }

    /// <summary>Color of one color group at time <paramref name="t"/>. <paramref name="offset"/> is a 0-1 phase offset.</summary>
    public static Rgb ColorFor(ZoneLighting z, double t, double offset, SegmentInput input)
    {
        var speed = Math.Clamp(z.Speed, 0.25, 4);
        switch (z.Mode)
        {
            case LedEffectMode.Static:
                return z.Color;
            case LedEffectMode.Breathing:
            {
                var phase = Frac(t * speed / BreathingPeriod);
                var wave = (1 - Math.Cos(2 * Math.PI * phase)) / 2;   // smooth 0→1→0
                return z.Color.Scale(0.2 + 0.8 * wave);                // never fully dark, like the original
            }
            case LedEffectMode.ColorCycle:
                return Rgb.FromHsv(360 * Frac(t * speed / ColorCyclePeriod + offset * 0.2), 1, 1);
            case LedEffectMode.Rainbow:
                return Rgb.FromHsv(360 * Frac(t * speed / RainbowPeriod + offset), 1, 1);
            case LedEffectMode.TemperatureLinked:
            {
                var v = z.LinkedSource == LinkedSource.Cpu ? input.CpuTemp : input.GpuTemp;
                return v is { } temp ? Gradient(temp) : z.Color;
            }
            case LedEffectMode.LoadLinked:
            {
                var v = z.LinkedSource == LinkedSource.Cpu ? input.CpuLoad : input.GpuLoad;
                return v is { } load ? Gradient(load) : z.Color;
            }
            default:
                return Rgb.Black;
        }
    }

    public static Rgb Gradient(double value)
    {
        var g = LinkedGradient;
        if (value <= g[0].Value) return g[0].Color;
        for (var i = 0; i < g.Length - 1; i++)
        {
            if (value <= g[i + 1].Value)
                return Rgb.Lerp(g[i].Color, g[i + 1].Color, (value - g[i].Value) / (g[i + 1].Value - g[i].Value));
        }
        return g[^1].Color;
    }

    private static double Frac(double x) => x - Math.Floor(x);
}
