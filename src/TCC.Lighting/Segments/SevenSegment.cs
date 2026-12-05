namespace TCC.Lighting.Segments;

/// <summary>7- and 13-segment glyph encoding plus digit helpers shared by all layouts.</summary>
public static class SevenSegment
{
    /// <summary>Wire order of a standard digit's 7 LEDs: a, b, c, d, e, f, g.</summary>
    public const string WireOrder = "abcdefg";

    private static readonly Dictionary<char, string> Glyphs = new()
    {
        ['0'] = "abcdef", ['1'] = "bc", ['2'] = "abdeg", ['3'] = "abcdg", ['4'] = "bcfg",
        ['5'] = "acdfg", ['6'] = "acdefg", ['7'] = "abc", ['8'] = "abcdefg", ['9'] = "abcdfg",
        [' '] = "", ['-'] = "g", ['C'] = "adef", ['F'] = "aefg", ['H'] = "bcefg", ['G'] = "abcdfg",
    };

    private static readonly Dictionary<char, string> Glyphs13 = new()
    {
        ['0'] = "abcdefhijkl", ['1'] = "cdefg", ['2'] = "abcdeghijkm", ['3'] = "abcdefghikm", ['4'] = "acdefgklm",
        ['5'] = "abcefghiklm", ['6'] = "abcefghijklm", ['7'] = "abcdefg", ['8'] = "abcdefghijklm", ['9'] = "abcdefghiklm",
        [' '] = "", ['-'] = "m",
    };

    public static string SegmentsFor(char c) => Glyphs.GetValueOrDefault(char.ToUpperInvariant(c), "");

    /// <summary>Lights a glyph on a digit whose 7 LEDs are given in a..g order.</summary>
    public static void Encode(char c, IReadOnlyList<int> digitLeds, bool[] mask)
    {
        var segs = SegmentsFor(c);
        for (var i = 0; i < WireOrder.Length && i < digitLeds.Count; i++)
            if (segs.Contains(WireOrder[i])) mask[digitLeds[i]] = true;
    }

    /// <summary>Lights a glyph on a 13-segment digit whose LEDs are given in a..m order.</summary>
    public static void Encode13(char c, IReadOnlyList<int> digitLeds, bool[] mask)
    {
        const string order = "abcdefghijklm";
        var segs = Glyphs13.GetValueOrDefault(c, "");
        for (var i = 0; i < order.Length && i < digitLeds.Count; i++)
            if (segs.Contains(order[i])) mask[digitLeds[i]] = true;
    }

    /// <summary>
    /// Formats a value right-aligned into <paramref name="digits"/> characters, clamped to the displayable range.
    /// Leading zeros become blanks. A null value renders as dashes.
    /// </summary>
    public static string Format(double? value, int digits)
    {
        if (value is not { } v || double.IsNaN(v)) return new string('-', digits);
        var max = (int)Math.Pow(10, digits) - 1;
        var n = Math.Clamp((int)Math.Truncate(v), 0, max);
        return n.ToString().PadLeft(digits, ' ');
    }

    public static void EncodeNumber(double? value, IReadOnlyList<IReadOnlyList<int>> digits, bool[] mask)
    {
        var text = Format(value, digits.Count);
        for (var i = 0; i < digits.Count; i++) Encode(text[i], digits[i], mask);
    }

    /// <summary>
    /// 0-199 on two full digits plus a partial "1" (segments b,c) for the hundreds, used by usage readouts.
    /// </summary>
    public static void EncodePercent(double? value, IReadOnlyList<IReadOnlyList<int>> twoDigits, (int B, int C) hundreds, bool[] mask)
    {
        if (value is not { } v) { EncodeNumber(null, twoDigits, mask); return; }
        var n = Math.Clamp((int)v, 0, 199);
        if (n >= 100)
        {
            mask[hundreds.B] = mask[hundreds.C] = true;
            var rest = (n - 100).ToString("00");
            Encode(rest[0], twoDigits[0], mask);
            Encode(rest[1], twoDigits[1], mask);
        }
        else
        {
            EncodeNumber(n, twoDigits, mask);
        }
    }

    public static int[] Range(int start, int count) => Enumerable.Range(start, count).ToArray();
}
