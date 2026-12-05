using System.Globalization;
using System.Text;

namespace TCC.Lighting.Segments;

/// <summary>
/// Scrolling text on seven-segment digits: a marquee that enters on the right and leaves on the left.
/// A seven-segment digit cannot draw every letter, so K, M, V, W and X are approximations, and characters with no
/// usable shape (for example '!' or '%') show as a gap.
/// </summary>
public static class SegmentText
{
    public const int MaxLength = 100;

    // Segments a..g per character. Kept separate from SevenSegment's numeric glyphs, which other layouts rely on.
    private static readonly Dictionary<char, string> Glyphs = new()
    {
        ['0'] = "abcdef", ['1'] = "bc", ['2'] = "abdeg", ['3'] = "abcdg", ['4'] = "bcfg",
        ['5'] = "acdfg", ['6'] = "acdefg", ['7'] = "abc", ['8'] = "abcdefg", ['9'] = "abcdfg",
        ['A'] = "abcefg", ['B'] = "cdefg", ['C'] = "adef", ['D'] = "bcdeg", ['E'] = "adefg", ['F'] = "aefg",
        ['G'] = "acdef", ['H'] = "bcefg", ['I'] = "ef", ['J'] = "bcde", ['K'] = "acefg", ['L'] = "def",
        ['M'] = "abcef", ['N'] = "ceg", ['O'] = "abcdef", ['P'] = "abefg", ['Q'] = "abcfg", ['R'] = "eg",
        ['S'] = "acdfg", ['T'] = "defg", ['U'] = "bcdef", ['V'] = "cde", ['W'] = "bcdef", ['X'] = "bcefg",
        ['Y'] = "bcdfg", ['Z'] = "abdeg",
        [' '] = "", ['-'] = "g", ['_'] = "d", ['='] = "dg", ['\''] = "b", ['"'] = "bf", ['?'] = "abeg",
        ['°'] = "abfg", ['*'] = "abfg", ['('] = "adef", ['['] = "adef", [')'] = "abcd", [']'] = "abcd",
        ['/'] = "beg", ['\\'] = "cfg",
    };

    /// <summary>Segments (a..g) for a character; empty for a space or a character with no seven-segment shape.</summary>
    public static string SegmentsFor(char c) => Glyphs.GetValueOrDefault(char.ToUpperInvariant(c), "");

    /// <summary>True if the character has a seven-segment shape (or is a space).</summary>
    public static bool CanShow(char c) => Glyphs.ContainsKey(char.ToUpperInvariant(c));

    /// <summary>
    /// Makes user text displayable: accents removed (É → E), line breaks and tabs become spaces, length capped.
    /// Leading/trailing spaces are kept (they lengthen the gap), so this is safe to apply while the user types.
    /// </summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(Math.Min(text.Length, MaxLength));
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsWhiteSpace(ch) ? ' ' : ch);
            if (sb.Length == MaxLength) break;
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Scroll steps in one pass: the text crosses all cells, then one blank step as a gap.</summary>
    public static int Steps(string? text, int cells) => string.IsNullOrEmpty(text) || cells <= 0 ? 0 : text.Length + cells;

    /// <summary>
    /// The <paramref name="cells"/> characters visible at <paramref name="step"/> (wrapping after one pass). Step 0 shows
    /// the first character in the rightmost cell; the last step is blank.
    /// </summary>
    public static string Window(string? text, int cells, int step)
    {
        if (cells <= 0) return "";
        var steps = Steps(text, cells);
        if (steps == 0) return new string(' ', cells);
        step = ((step % steps) + steps) % steps;
        var padded = new string(' ', cells - 1) + text + new string(' ', cells);
        return padded.Substring(step, cells);
    }
}
