namespace TCC.Protocols.Led;

/// <summary>
/// LED controller layout families. Numeric values equal the original TRCC "style" ids (FormLED nowLedStyle),
/// except <see cref="MagicQube"/> which has no original id.
/// </summary>
public enum LedStyle
{
    AX120 = 1,
    PA120 = 2,
    AK120 = 3,
    LC1 = 4,
    LF8 = 5,
    LF12 = 6,
    LF10 = 7,
    CZ1 = 8,
    LC2 = 9,
    LF11 = 10,
    LF15 = 11,
    LF13 = 12,
    MagicQube = 13,
}

/// <summary>Static facts about one LED layout family.</summary>
public sealed record LedStyleSpec(LedStyle Style, int LedCount, int ZoneCount, string LayoutName, string Description);

/// <summary>One identified product: a style plus the product name reported by the PM byte.</summary>
public sealed record LedModelInfo(LedStyle Style, string ModelCode, string DisplayName, int StyleSub = 0)
{
    public LedStyleSpec Spec => LedModelRegistry.Styles[Style];
}

/// <summary>
/// PM-byte → model registry and per-style layout facts for Thermalright HID LED controllers (0416:8001).
/// <para>
/// Hardware facts (PM assignments, LED counts, zone counts) originate from the reverse-engineering work of the
/// TRCC Linux project (https://github.com/Lexonight1/thermalright-trcc-linux, GPL-3.0), which documented them
/// from the original Windows TRCC FormLED.cs. This is an independent C# implementation.
/// </para>
/// </summary>
public static class LedModelRegistry
{
    public static readonly IReadOnlyDictionary<LedStyle, LedStyleSpec> Styles = new Dictionary<LedStyle, LedStyleSpec>
    {
        [LedStyle.AX120] = new(LedStyle.AX120, 30, 4, "AX120", "3-digit display rotating CPU/GPU temperature and load"),
        [LedStyle.PA120] = new(LedStyle.PA120, 84, 4, "PA120", "Dual readout: CPU and GPU temperature + usage shown simultaneously"),
        [LedStyle.AK120] = new(LedStyle.AK120, 64, 2, "AK120", "Watts, temperature and usage, alternating CPU/GPU"),
        [LedStyle.LC1] = new(LedStyle.LC1, 31, 3, "LC1", "Memory/disk readout with unit digit"),
        [LedStyle.LF8] = new(LedStyle.LF8, 93, 2, "LF8", "Temperature, watts, MHz and usage, alternating CPU/GPU"),
        [LedStyle.LF12] = new(LedStyle.LF12, 124, 2, "LF12", "LF8 readout plus a 31-LED decoration strip"),
        [LedStyle.LF10] = new(LedStyle.LF10, 116, 3, "LF10", "13-segment CPU and GPU temperature plus decoration strip"),
        [LedStyle.CZ1] = new(LedStyle.CZ1, 18, 4, "CZ1", "2-digit display rotating four metrics"),
        [LedStyle.LC2] = new(LedStyle.LC2, 61, 0, "LC2", "Clock and date display"),
        [LedStyle.LF11] = new(LedStyle.LF11, 38, 4, "LF11", "5-digit disk readout"),
        [LedStyle.LF15] = new(LedStyle.LF15, 93, 2, "LF15", "LF8-compatible readout"),
        [LedStyle.LF13] = new(LedStyle.LF13, 62, 0, "LF13", "RGB lighting only (no digits)"),
        [LedStyle.MagicQube] = new(LedStyle.MagicQube, 65, 4, "Magic Qube", "2-digit display with metric indicators and border"),
    };

    private static readonly Dictionary<byte, LedModelInfo> ByPm = BuildPmTable();

    private static readonly Dictionary<uint, LedModelInfo> ByHeaderFingerprint = new()
    {
        // The Magic Qube reuses PM 208 (CZ1) but answers with this distinct header.
        [0xDCDDAA01] = new LedModelInfo(LedStyle.MagicQube, "MAGIC_QUBE", "Magic Qube"),
    };

    private static Dictionary<byte, LedModelInfo> BuildPmTable()
    {
        var t = new Dictionary<byte, LedModelInfo>
        {
            [1] = new(LedStyle.AX120, "FROZEN_HORIZON_PRO", "Frozen Horizon PRO"),
            [2] = new(LedStyle.AX120, "FROZEN_MAGIC_PRO", "Frozen Magic PRO"),
            [3] = new(LedStyle.AX120, "AX120_DIGITAL", "AX120 DIGITAL"),
            [23] = new(LedStyle.PA120, "RK120_DIGITAL", "RK120 DIGITAL"),
            [32] = new(LedStyle.AK120, "AK120_DIGITAL", "AK120 DIGITAL"),
            [48] = new(LedStyle.LF8, "LF8", "LF8"),
            [49] = new(LedStyle.LF8, "LF10", "LF10 (LF8 layout)"),
            [80] = new(LedStyle.LF12, "LF12", "LF12"),
            [96] = new(LedStyle.LF10, "LF10", "LF10"),
            [112] = new(LedStyle.LC2, "LC2", "LC2"),
            [128] = new(LedStyle.LC1, "LC1", "LC1"),
            [129] = new(LedStyle.LF11, "LF11", "LF11", StyleSub: 1),
            [144] = new(LedStyle.LF15, "LF15", "LF15"),
            [160] = new(LedStyle.LF13, "LF13", "LF13"),
            [176] = new(LedStyle.LF8, "LF25", "LF25", StyleSub: 1),
            [208] = new(LedStyle.CZ1, "CZ1", "CZ1"),
        };
        for (byte pm = 16; pm <= 31; pm++)
            t.TryAdd(pm, new LedModelInfo(LedStyle.PA120, "PA120_DIGITAL", "PA120 DIGITAL series"));
        return t;
    }

    /// <summary>All models, for manual selection when automatic identification is impossible.</summary>
    public static IEnumerable<LedModelInfo> AllModels =>
        ByPm.Values.Concat(ByHeaderFingerprint.Values).DistinctBy(m => (m.ModelCode, m.Style, m.StyleSub));

    /// <summary>Resolves a handshake: header fingerprint first (shared-PM products), then the PM byte.</summary>
    public static LedModelInfo? Resolve(ReadOnlySpan<byte> header4, byte pm)
    {
        if (header4.Length >= 4)
        {
            var fp = (uint)(header4[0] << 24 | header4[1] << 16 | header4[2] << 8 | header4[3]);
            if (ByHeaderFingerprint.TryGetValue(fp, out var byHeader)) return byHeader;
        }
        return ByPm.GetValueOrDefault(pm);
    }

    public static LedModelInfo? ResolvePm(byte pm) => ByPm.GetValueOrDefault(pm);

    public static LedModelInfo? ResolveModelCode(string code, LedStyle? style = null) =>
        AllModels.FirstOrDefault(m => string.Equals(m.ModelCode, code, StringComparison.OrdinalIgnoreCase) && (style is null || m.Style == style));

    public static bool IsFingerprintHeader(ReadOnlySpan<byte> header4) =>
        header4.Length >= 4 && ByHeaderFingerprint.ContainsKey((uint)(header4[0] << 24 | header4[1] << 16 | header4[2] << 8 | header4[3]));
}
