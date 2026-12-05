using TCC.Protocols.Led;

namespace TCC.Lighting.Segments;

/// <summary>A page of a rotating segment display (e.g. "CPU temperature").</summary>
/// <param name="SkipWhenUnavailable">Never shown while unavailable, even when the user turned off skipping (an empty
/// message has nothing to show, unlike a missing sensor, which shows dashes).</param>
public sealed record DisplayPage(string Id, string Name, Func<SegmentInput, bool> IsAvailable, bool SkipWhenUnavailable = false)
{
    /// <summary>Id of the scrolling-text page on layouts that support it (<see cref="SegmentLayout.TextCells"/> &gt; 0).</summary>
    public const string TextPageId = "text";
}

/// <summary>
/// A host-defined lighting zone: a set of LEDs that shares one effect configuration.
/// <paramref name="ColorGroups"/> partition the zone's LEDs: each group shows one color, so a whole digit stays one
/// color while a decoration strip can carry a spatial rainbow (one LED per group).
/// </summary>
public sealed record LightingZoneDef(string Id, string Name, IReadOnlyList<int[]> ColorGroups, bool SpreadFullSpectrum)
{
    public IEnumerable<int> Leds => ColorGroups.SelectMany(g => g);
}

/// <summary>Logical LED layout of one controller family: which LEDs show which digit, and how lighting is zoned.</summary>
public abstract class SegmentLayout
{
    public abstract LedStyle Style { get; }
    public abstract int LedCount { get; }
    public virtual bool HasDigits => true;

    /// <summary>Characters visible at once when scrolling text; 0 = the layout has no scrolling-text page.</summary>
    public virtual int TextCells => 0;

    public abstract IReadOnlyList<DisplayPage> Pages { get; }
    public abstract IReadOnlyList<LightingZoneDef> Zones { get; }

    /// <summary>Computes which LEDs are lit for the given page.</summary>
    public abstract bool[] Render(SegmentInput input, int page);

    protected static int[] R(int start, int count) => SevenSegment.Range(start, count);

    protected static int[][] Digits(int start, int count, int width = 7) =>
        Enumerable.Range(0, count).Select(i => R(start + i * width, width)).ToArray();

    protected static int[][] Singles(IEnumerable<int> leds) => leds.Select(l => new[] { l }).ToArray();

    protected static IReadOnlyList<IReadOnlyList<int>> D(params int[][] digits) => digits;

    // Page availability helpers.
    protected static readonly Func<SegmentInput, bool> HasCpuTemp = i => i.CpuTemp is not null;
    protected static readonly Func<SegmentInput, bool> HasCpuLoad = i => i.CpuLoad is not null;
    protected static readonly Func<SegmentInput, bool> HasGpuTemp = i => i.GpuTemp is not null;
    protected static readonly Func<SegmentInput, bool> HasGpuLoad = i => i.GpuLoad is not null;
    protected static readonly Func<SegmentInput, bool> Always = _ => true;
    protected static readonly Func<SegmentInput, bool> HasText = i => !string.IsNullOrWhiteSpace(i.ScrollText);

    /// <summary>The scrolling-text page, appended to the pages of layouts that support it.</summary>
    protected static DisplayPage TextPage { get; } = new(DisplayPage.TextPageId, "Scrolling text", HasText, SkipWhenUnavailable: true);
}

/// <summary>Registry of layouts by style.</summary>
public static class SegmentLayouts
{
    private static readonly Dictionary<LedStyle, SegmentLayout> All = new SegmentLayout[]
    {
        new Ax120Layout(), new Pa120Layout(), new Ak120Layout(), new Lc1Layout(), new Lf8Layout(LedStyle.LF8),
        new Lf8Layout(LedStyle.LF15), new Lf12Layout(), new Lf10Layout(), new Cz1Layout(), new Lc2Layout(), new Lf11Layout(),
        new Lf13Layout(), new MagicQubeLayout(),
    }.ToDictionary(l => l.Style);

    public static SegmentLayout For(LedStyle style) => All[style];

    /// <summary>Layout for a style and sub-variant (the PM/SUB byte can select a variant with extra LEDs).</summary>
    public static SegmentLayout For(LedStyle style, int styleSub) => (style, styleSub) switch
    {
        (LedStyle.LF8, 1) => Lf25,
        _ => All[style],
    };

    private static readonly SegmentLayout Lf25 = new Lf25Layout();
    public static IEnumerable<SegmentLayout> Every => All.Values;
}

// ───────────────────────────── Magic Qube (verified on hardware) ─────────────────────────────

/// <summary>
/// Thermalright Magic Qube: 65 LEDs. Two 7-segment digits with 3 LEDs per segment (right digit 0-20, left 21-41,
/// segment wire order c,d,e,g,b,a,f), four metric indicator pairs 42-49 (clockwise from top-left: CPU °C, GPU °C,
/// GPU %, CPU %) and a 15-LED contour border 50-64.
/// </summary>
public sealed class MagicQubeLayout : SegmentLayout
{
    private const string Wire = "cdegbaf";
    private static readonly int[] IndCpuTemp = [42, 43], IndGpuTemp = [44, 45], IndGpuLoad = [46, 47], IndCpuLoad = [48, 49];
    public static readonly int[] Border = R(50, 15);
    public static readonly int[] RightDigit = R(0, 21), LeftDigit = R(21, 21);

    public override LedStyle Style => LedStyle.MagicQube;
    public override int LedCount => 65;
    public override int TextCells => 2;

    public override IReadOnlyList<DisplayPage> Pages { get; } =
    [
        new("cpu-temp", "CPU temperature", HasCpuTemp),
        new("gpu-temp", "GPU temperature", HasGpuTemp),
        new("gpu-load", "GPU load", HasGpuLoad),
        new("cpu-load", "CPU load", HasCpuLoad),
        TextPage,
    ];

    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
    [
        new("digits", "Digits", [LeftDigit, RightDigit], false),
        new("indicators", "Indicators", [IndCpuTemp, IndGpuTemp, IndGpuLoad, IndCpuLoad], false),
        new("border", "Border", Singles(Border), true),
    ];

    public override bool[] Render(SegmentInput input, int page)
    {
        var mask = new bool[LedCount];
        foreach (var i in Border) mask[i] = true;
        var id = Pages[((page % Pages.Count) + Pages.Count) % Pages.Count].Id;

        if (id == DisplayPage.TextPageId)
        {
            // No indicator: the pairs label sensor readings, and the text is not one.
            var window = SegmentText.Window(input.ScrollText, TextCells, input.ScrollStep);
            EncodeQube(SegmentText.SegmentsFor(window[0]), 21, mask);
            EncodeQube(SegmentText.SegmentsFor(window[1]), 0, mask);
            return mask;
        }

        var (value, indicator) = id switch
        {
            "cpu-temp" => (input.Temp(input.CpuTemp), IndCpuTemp),
            "gpu-temp" => (input.Temp(input.GpuTemp), IndGpuTemp),
            "gpu-load" => (input.GpuLoad, IndGpuLoad),
            _ => (input.CpuLoad, IndCpuLoad),
        };
        foreach (var i in indicator) mask[i] = true;

        var text = SevenSegment.Format(value, 2);
        EncodeQube(SevenSegment.SegmentsFor(text[0]), 21, mask);
        EncodeQube(SevenSegment.SegmentsFor(text[1]), 0, mask);
        return mask;
    }

    private static void EncodeQube(string segments, int baseLed, bool[] mask)
    {
        foreach (var seg in segments)
        {
            var pos = Wire.IndexOf(seg);
            for (var k = 0; k < 3; k++) mask[baseLed + pos * 3 + k] = true;
        }
    }
}

// ───────────────────────────── Documented layouts (not hardware-verified here) ─────────────────────────────

public sealed class Ax120Layout : SegmentLayout
{
    private static readonly int[][] Dg = Digits(9, 3);
    public override LedStyle Style => LedStyle.AX120;
    public override int LedCount => 30;
    public override IReadOnlyList<DisplayPage> Pages { get; } =
    [
        new("cpu-temp", "CPU temperature", HasCpuTemp), new("cpu-load", "CPU load", HasCpuLoad),
        new("gpu-temp", "GPU temperature", HasGpuTemp), new("gpu-load", "GPU load", HasGpuLoad),
    ];
    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
        [new("digits", "Digits", Dg, false), new("indicators", "Indicators", [R(0, 9)], false)];

    public override bool[] Render(SegmentInput input, int page)
    {
        var m = new bool[LedCount];
        m[0] = m[1] = true;
        var p = page % 4;
        var src = p < 2 ? new[] { 2, 3 } : new[] { 4, 5 };
        foreach (var i in src) m[i] = true;
        var isTemp = p is 0 or 2;
        if (isTemp) m[input.Unit == TemperatureUnit.Fahrenheit ? 7 : 6] = true; else m[8] = true;
        var v = p switch { 0 => input.Temp(input.CpuTemp), 1 => input.CpuLoad, 2 => input.Temp(input.GpuTemp), _ => input.GpuLoad };
        SevenSegment.EncodeNumber(v, Dg, m);
        return m;
    }
}

public sealed class Pa120Layout : SegmentLayout
{
    private static readonly int[][] CpuTemp = Digits(10, 3), CpuUse = Digits(31, 2), GpuTemp = Digits(45, 3), GpuUse = Digits(66, 2);
    public override LedStyle Style => LedStyle.PA120;
    public override int LedCount => 84;
    public override IReadOnlyList<DisplayPage> Pages { get; } = [new("all", "CPU + GPU", Always)];
    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
    [
        new("cpu-temp", "CPU temperature", [[0, 1, 4, 5], .. CpuTemp], false),
        new("cpu-load", "CPU usage", [[6, 80, 81], .. CpuUse], false),
        new("gpu-temp", "GPU temperature", [[2, 3, 7, 8], .. GpuTemp], false),
        new("gpu-load", "GPU usage", [[9, 82, 83], .. GpuUse], false),
    ];

    public override bool[] Render(SegmentInput input, int page)
    {
        var m = new bool[LedCount];
        foreach (var i in new[] { 0, 1, 2, 3, 6, 9 }) m[i] = true;
        if (input.Unit == TemperatureUnit.Celsius) m[4] = m[7] = true; else m[5] = m[8] = true;
        SevenSegment.EncodeNumber(input.Temp(input.CpuTemp), CpuTemp, m);
        SevenSegment.EncodePercent(input.CpuLoad, CpuUse, (80, 81), m);
        SevenSegment.EncodeNumber(input.Temp(input.GpuTemp), GpuTemp, m);
        SevenSegment.EncodePercent(input.GpuLoad, GpuUse, (82, 83), m);
        return m;
    }
}

public sealed class Ak120Layout : SegmentLayout
{
    private static readonly int[][] Watt = Digits(6, 3), Temp = Digits(27, 3), Use = Digits(48, 2);
    public override LedStyle Style => LedStyle.AK120;
    public override int LedCount => 64;
    public override IReadOnlyList<DisplayPage> Pages { get; } =
        [new("cpu", "CPU", i => i.CpuTemp is not null || i.CpuLoad is not null), new("gpu", "GPU", i => i.GpuTemp is not null || i.GpuLoad is not null)];
    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
        [new("digits", "Digits", [.. Watt, .. Temp, .. Use, [62, 63]], false), new("indicators", "Indicators", [R(0, 6)], false)];

    public override bool[] Render(SegmentInput input, int page)
    {
        var m = new bool[LedCount];
        m[1] = m[4] = true;
        var gpu = page % 2 == 1;
        m[gpu ? 5 : 0] = true;
        m[input.Unit == TemperatureUnit.Celsius ? 2 : 3] = true;
        SevenSegment.EncodeNumber(gpu ? input.GpuPower : input.CpuPower, Watt, m);
        SevenSegment.EncodeNumber(input.Temp(gpu ? input.GpuTemp : input.CpuTemp), Temp, m);
        SevenSegment.EncodePercent(gpu ? input.GpuLoad : input.CpuLoad, Use, (62, 63), m);
        return m;
    }
}

public sealed class Lc1Layout : SegmentLayout
{
    private static readonly int[][] Three = Digits(3, 3), Four = Digits(3, 4);
    private static readonly int[] Unit = R(24, 7);
    public override LedStyle Style => LedStyle.LC1;
    public override int LedCount => 31;
    public override IReadOnlyList<DisplayPage> Pages { get; } =
        [new("temp", "Temperature", i => i.MemTemp is not null || i.DiskTemp is not null), new("clock", "Clock / read", Always), new("used", "Used / activity", Always)];
    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
        [new("digits", "Digits", Four, false), new("indicators", "Indicators", [[0, 1, 2]], false)];

    /// <summary>Set via settings: 0 = memory readout, 1 = disk readout.</summary>
    public int SubMode { get; set; }

    public override bool[] Render(SegmentInput input, int page)
    {
        var m = new bool[LedCount];
        var p = page % 3;
        m[p] = true;
        if (p == 0)
        {
            SevenSegment.EncodeNumber(input.Temp(SubMode == 1 ? input.DiskTemp : input.MemTemp), Three, m);
            SevenSegment.Encode(input.Unit == TemperatureUnit.Fahrenheit ? 'F' : 'C', Unit, m);
        }
        else
        {
            double? v = (SubMode, p) switch
            {
                (1, 1) => input.DiskRead,
                (1, _) => input.DiskActivity,
                (_, 1) => input.MemClock * input.MemoryRatio,
                _ => input.MemUsedMb is { } mb ? mb / 1000 : null,
            };
            SevenSegment.EncodeNumber(v, Four, m);
        }
        return m;
    }
}

public class Lf8Layout(LedStyle style) : SegmentLayout
{
    protected static readonly int[][] Temp = Digits(7, 3), Watt = Digits(28, 3), Mhz = Digits(49, 4), Use = Digits(77, 2);
    public override LedStyle Style { get; } = style;
    public override int LedCount => 93;
    public override IReadOnlyList<DisplayPage> Pages { get; } =
        [new("cpu", "CPU", i => i.CpuTemp is not null || i.CpuLoad is not null), new("gpu", "GPU", i => i.GpuTemp is not null || i.GpuLoad is not null)];
    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
        [new("digits", "Digits", [.. Temp, .. Watt, .. Mhz, .. Use, [91, 92]], false), new("indicators", "Indicators", [R(0, 7)], false)];

    public override bool[] Render(SegmentInput input, int page) => RenderInto(new bool[LedCount], input, page);

    protected static bool[] RenderInto(bool[] m, SegmentInput input, int page)
    {
        m[4] = m[5] = m[6] = true;
        var gpu = page % 2 == 1;
        m[gpu ? 1 : 0] = true;
        m[input.Unit == TemperatureUnit.Celsius ? 2 : 3] = true;
        SevenSegment.EncodeNumber(input.Temp(gpu ? input.GpuTemp : input.CpuTemp), Temp, m);
        SevenSegment.EncodeNumber(gpu ? input.GpuPower : input.CpuPower, Watt, m);
        SevenSegment.EncodeNumber(gpu ? input.GpuClock : input.CpuClock, Mhz, m);
        SevenSegment.EncodePercent(gpu ? input.GpuLoad : input.CpuLoad, Use, (91, 92), m);
        return m;
    }
}

public sealed class Lf12Layout() : Lf8Layout(LedStyle.LF12)
{
    private static readonly int[] Decoration = R(93, 31);
    public override int LedCount => 124;
    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
    [
        new("digits", "Digits", [.. Temp, .. Watt, .. Mhz, .. Use, [91, 92]], false),
        new("indicators", "Indicators", [R(0, 7)], false),
        new("decoration", "Decoration strip", Singles(Decoration), true),
    ];

    public override bool[] Render(SegmentInput input, int page)
    {
        var m = RenderInto(new bool[LedCount], input, page);
        foreach (var i in Decoration) m[i] = true;
        return m;
    }
}

/// <summary>LF25: the LF8 readout (LEDs 0-92) plus a 77-LED decoration strip (93-169), per the LF8 sub-1 wire table.</summary>
public sealed class Lf25Layout() : Lf8Layout(LedStyle.LF8)
{
    private static readonly int[] Decoration = R(93, 77);
    public override int LedCount => 170;
    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
    [
        new("digits", "Digits", [.. Temp, .. Watt, .. Mhz, .. Use, [91, 92]], false),
        new("indicators", "Indicators", [R(0, 7)], false),
        new("decoration", "Decoration strip", Singles(Decoration), true),
    ];

    public override bool[] Render(SegmentInput input, int page)
    {
        var m = RenderInto(new bool[LedCount], input, page);
        foreach (var i in Decoration) m[i] = true;
        return m;
    }
}

public sealed class Lf10Layout : SegmentLayout
{
    private static readonly int[][] Dg = Digits(6, 6, 13);
    public override LedStyle Style => LedStyle.LF10;
    public override int LedCount => 116;
    public override IReadOnlyList<DisplayPage> Pages { get; } = [new("all", "CPU + GPU temperature", Always)];
    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
    [
        new("cpu", "CPU side", [[0, 1, 2], Dg[0], Dg[1], Dg[2], .. Singles(R(84, 10))], false),
        new("gpu", "GPU side", [[3, 4, 5], Dg[3], Dg[4], Dg[5], .. Singles(R(94, 10))], false),
        new("ring", "Decoration", Singles(R(104, 12)), true),
    ];

    public override bool[] Render(SegmentInput input, int page)
    {
        var m = new bool[LedCount];
        m[0] = m[3] = true;
        if (input.Unit == TemperatureUnit.Celsius) m[1] = m[4] = true; else m[2] = m[5] = true;
        Encode13(input.Temp(input.CpuTemp), Dg[..3], m);
        Encode13(input.Temp(input.GpuTemp), Dg[3..], m);
        for (var i = 84; i < 116; i++) m[i] = true;
        return m;
    }

    private static void Encode13(double? value, int[][] digits, bool[] m)
    {
        var text = SevenSegment.Format(value, 3);
        for (var i = 0; i < 3; i++) SevenSegment.Encode13(text[i], digits[i], m);
    }
}

public sealed class Cz1Layout : SegmentLayout
{
    private static readonly int[][] Dg = Digits(4, 2);
    public override LedStyle Style => LedStyle.CZ1;
    public override int LedCount => 18;
    public override IReadOnlyList<DisplayPage> Pages { get; } =
    [
        new("cpu-temp", "CPU temperature", HasCpuTemp), new("cpu-load", "CPU load", HasCpuLoad),
        new("gpu-temp", "GPU temperature", HasGpuTemp), new("gpu-load", "GPU load", HasGpuLoad),
    ];
    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
        [new("digits", "Digits", Dg, false), new("indicators", "Indicators", [[0], [1], [2], [3]], false)];

    public override bool[] Render(SegmentInput input, int page)
    {
        var m = new bool[LedCount];
        var (v, ind) = (page % 4) switch
        {
            0 => (input.Temp(input.CpuTemp), 0), 1 => (input.CpuLoad, 2), 2 => (input.Temp(input.GpuTemp), 1), _ => (input.GpuLoad, 3),
        };
        m[ind] = true;
        SevenSegment.EncodeNumber(v, Dg, m);
        return m;
    }
}

public sealed class Lc2Layout : SegmentLayout
{
    private static readonly int[][] Dg = Digits(3, 7);
    private static readonly int[] Week = R(54, 7);
    public override LedStyle Style => LedStyle.LC2;
    public override int LedCount => 61;
    public override IReadOnlyList<DisplayPage> Pages { get; } = [new("clock", "Clock", Always)];
    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
    [
        new("digits", "Digits", [.. Dg, [52, 53]], false),
        new("separators", "Separators", [[0, 1, 2]], false),
        new("weekday", "Weekday bar", Singles(Week), true),
    ];

    public override bool[] Render(SegmentInput input, int page)
    {
        var m = new bool[LedCount];
        m[0] = m[1] = m[2] = true;
        var now = input.Now;
        var hour = input.Clock24h ? now.Hour : (now.Hour % 12 == 0 ? 12 : now.Hour % 12);
        if (input.Clock24h || hour / 10 != 0) SevenSegment.Encode((char)('0' + hour / 10), Dg[0], m);
        SevenSegment.Encode((char)('0' + hour % 10), Dg[1], m);
        SevenSegment.Encode((char)('0' + now.Minute / 10), Dg[2], m);
        SevenSegment.Encode((char)('0' + now.Minute % 10), Dg[3], m);
        if (now.Month / 10 == 1) m[52] = m[53] = true;
        SevenSegment.Encode((char)('0' + now.Month % 10), Dg[4], m);
        if (now.Day / 10 != 0) SevenSegment.Encode((char)('0' + now.Day / 10), Dg[5], m);
        SevenSegment.Encode((char)('0' + now.Day % 10), Dg[6], m);
        var monday0 = ((int)now.DayOfWeek + 6) % 7;
        var w = input.WeekStartsSunday ? (int)now.DayOfWeek : monday0;
        for (var i = 0; i < Week.Length; i++) m[Week[i]] = i == 0 || w > i - 1;
        return m;
    }
}

public sealed class Lf11Layout : SegmentLayout
{
    private static readonly int[][] Dg = Digits(3, 5);
    public override LedStyle Style => LedStyle.LF11;
    public override int LedCount => 38;
    public override IReadOnlyList<DisplayPage> Pages { get; } =
    [
        new("disk-temp", "Disk temperature", i => i.DiskTemp is not null), new("disk-activity", "Disk activity", i => i.DiskActivity is not null),
        new("disk-read", "Disk read", i => i.DiskRead is not null), new("disk-write", "Disk write", i => i.DiskWrite is not null),
    ];
    public override IReadOnlyList<LightingZoneDef> Zones { get; } =
        [new("digits", "Digits", Dg, false), new("indicators", "Indicators", [[0, 1, 2]], false)];

    public override bool[] Render(SegmentInput input, int page)
    {
        var m = new bool[LedCount];
        switch (page % 4)
        {
            case 0:
                m[0] = true;
                SevenSegment.EncodeNumber(input.Temp(input.DiskTemp), Dg[..3], m);
                SevenSegment.Encode(input.Unit == TemperatureUnit.Fahrenheit ? 'F' : 'C', Dg[3], m);
                break;
            case 1:
                m[1] = true;
                SevenSegment.EncodeNumber(input.DiskActivity, Dg, m);
                break;
            default:
                m[2] = true;
                SevenSegment.EncodeNumber(page % 4 == 2 ? input.DiskRead : input.DiskWrite, Dg, m);
                break;
        }
        return m;
    }
}

public sealed class Lf13Layout : SegmentLayout
{
    public override LedStyle Style => LedStyle.LF13;
    public override int LedCount => 62;
    public override bool HasDigits => false;
    public override IReadOnlyList<DisplayPage> Pages { get; } = [new("lighting", "Lighting", Always)];
    public override IReadOnlyList<LightingZoneDef> Zones { get; } = [new("leds", "LEDs", Singles(R(0, 62)), true)];
    public override bool[] Render(SegmentInput input, int page) => Enumerable.Repeat(true, LedCount).ToArray();
}
