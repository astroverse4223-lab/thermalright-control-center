namespace TCC.Protocols.Lcd;

/// <summary>
/// Resolution-code ("FBL") and product-mode ("PM") tables that turn a handshake reply into panel geometry and encoding.
/// <para>
/// Table data are hardware facts documented by the TRCC Linux project
/// (https://github.com/Lexonight1/thermalright-trcc-linux, GPL-3.0, <c>src/trcc/core/protocol.py</c>:
/// <c>FBL_PROFILES</c>, <c>_PM_TO_FBL_OVERRIDES</c>, <c>_FBL_192_BY_PM</c>, <c>_FBL_224_BY_PM</c>, <c>_PM_SUB_TO_FBL</c>,
/// <c>ENCODE_ROTATIONS</c>), which reverse-engineered them from the original Windows TRCC FormCZTV.cs. This is an
/// independent C# implementation.
/// </para>
/// <para>
/// Unlike the reference, nothing here falls back to a default geometry: an unknown code yields an error, so a panel is
/// never driven at a guessed resolution.
/// </para>
/// </summary>
public static class LcdPanelCatalog
{
    private readonly record struct FblEntry(int Width, int Height, bool Jpeg = false, bool BigEndian = false, bool Rotate = false,
        int Rgb565Sub = -1, bool RowRepack = false);

    private static readonly Dictionary<int, FblEntry> Fbl = new()
    {
        [36] = new(240, 240),
        [37] = new(240, 240),
        [49] = new(320, 240, BigEndian: true, Rotate: true),
        [50] = new(320, 240, Rotate: true),
        [51] = new(320, 240, Rotate: true),
        [52] = new(320, 240, Rotate: true),
        [53] = new(320, 240, Rotate: true),
        [54] = new(360, 360, Jpeg: true, Rgb565Sub: 4),
        [58] = new(320, 240, Rotate: true),
        // 640x172 RGB565 with every 172-px row re-packed into a 176-px row: not implemented (see LCD_PROTOCOL_NOTES.md).
        [59] = new(640, 172, Rotate: true, RowRepack: true),
        [60] = new(320, 176, Rotate: true),
        [64] = new(640, 480, Rotate: true),
        [72] = new(480, 480),
        [100] = new(320, 320, BigEndian: true),
        [101] = new(320, 320, BigEndian: true),
        [102] = new(320, 320, BigEndian: true),
        [114] = new(1600, 720, Jpeg: true, Rotate: true),
        [128] = new(1280, 480, Jpeg: true, Rotate: true),
        [129] = new(480, 480),
        [192] = new(1920, 462, Jpeg: true, Rotate: true), // shared: resolution comes from FblSharedByPm
        [224] = new(854, 480, Jpeg: true, Rotate: true),  // shared: resolution comes from FblSharedByPm
    };

    private static readonly Dictionary<int, int> PmToFblOverrides = new()
    {
        [5] = 50, [7] = 64, [9] = 224, [10] = 224, [11] = 224, [12] = 224, [13] = 224, [14] = 64, [15] = 224,
        [16] = 224, [17] = 224, [18] = 224, [20] = 224, [32] = 100, [50] = 50, [63] = 114, [64] = 114, [65] = 192,
        [66] = 192, [68] = 192, [69] = 192,
    };

    private static readonly Dictionary<(int Pm, int Sub), int> PmSubToFbl = new()
    {
        [(1, 48)] = 114,
        [(1, 49)] = 192,
    };

    /// <summary>FBL codes shared by several panels; the PM byte selects the resolution.</summary>
    private static readonly Dictionary<int, Dictionary<int, (int W, int H)>> FblSharedByPm = new()
    {
        [192] = new()
        {
            [1] = (1920, 462), [65] = (1920, 462), [66] = (1920, 462), [68] = (1280, 480), [69] = (1920, 440),
        },
        [224] = new()
        {
            [9] = (854, 480), [10] = (960, 540), [11] = (854, 480), [12] = (800, 480), [13] = (960, 320),
            [15] = (640, 172), [16] = (960, 540), [17] = (960, 320), [18] = (960, 320), [20] = (854, 480),
        },
    };

    private readonly record struct Rotation(int Base, int AltBase = -1, int[]? AltSubs = null)
    {
        public int For(int sub) => AltSubs is not null && Array.IndexOf(AltSubs, sub) >= 0 ? AltBase : Base;
    }

    /// <summary>Wire rotation at user orientation 0, keyed by (width, height, jpeg). Default for unlisted panels: 90.</summary>
    private static readonly Dictionary<(int W, int H, bool Jpeg), Rotation> EncodeRotations = new()
    {
        // JPEG encoder (ImageToJpg)
        [(320, 320, true)] = new(0),
        [(480, 480, true)] = new(0),
        [(320, 240, true)] = new(0),
        [(1600, 720, true)] = new(180, 0, [3]),
        [(854, 480, true)] = new(0),
        [(800, 480, true)] = new(0),
        [(1280, 480, true)] = new(0, 90, [2]),
        [(960, 320, true)] = new(180, 0, [0, 1, 2, 3, 4]),
        [(960, 540, true)] = new(0, 180, [5, 7]),
        [(1920, 462, true)] = new(180, 0, [2, 3, 4]),
        [(1920, 440, true)] = new(180, 0, [2, 3, 4]),
        [(640, 480, true)] = new(0),
        [(360, 360, true)] = new(0),
        [(640, 172, true)] = new(0),
        // RGB565 encoder (ImageTo565)
        [(240, 240, false)] = new(0),
        [(320, 320, false)] = new(0),
        [(360, 360, false)] = new(0),
        [(480, 480, false)] = new(0),
        [(640, 172, false)] = new(270, 90, [5]),
    };

    private const int DefaultEncodeRotation = 90;

    /// <summary>Base FBL every "mode 2" (bulk / LY) panel starts from before its PM is looked up (480x480).</summary>
    public const int Mode2BaseFbl = 72;

    /// <summary>Whether the original software's PM ladder names this (PM, SUB) fingerprint.</summary>
    public static bool InPmLadder(int pm, int sub) => PmSubToFbl.ContainsKey((pm, sub)) || PmToFblOverrides.ContainsKey(pm);

    /// <summary>PM → FBL. A PM without an override is its own FBL (the SCSI convention).</summary>
    public static int PmToFbl(int pm, int sub) =>
        PmSubToFbl.TryGetValue((pm, sub), out var fbl) ? fbl : PmToFblOverrides.GetValueOrDefault(pm, pm);

    /// <summary>Wire rotation at user orientation 0 for a panel of this size and encoder.</summary>
    public static int EncodeRotation(int width, int height, bool jpeg, int sub) =>
        EncodeRotations.TryGetValue((width, height, jpeg), out var r) ? r.For(sub) : DefaultEncodeRotation;

    /// <summary>
    /// Resolves an FBL (with PM/SUB for the shared codes and the sub-dependent encoders) to a panel profile.
    /// </summary>
    /// <param name="forceJpeg">Overrides the table's encoder (bulk/LY panels pick it from the PM).</param>
    /// <param name="forceBigEndian">Forces big-endian RGB565 (SCSI FBL 51, bulk/LY PM 50).</param>
    public static bool TryResolve(int fbl, int pm, int sub, out LcdPanelProfile? profile, out string? error,
        bool? forceJpeg = null, bool forceBigEndian = false)
    {
        profile = null;
        if (!Fbl.TryGetValue(fbl, out var entry))
        {
            error = $"Unknown panel resolution code FBL {fbl} (PM {pm}, SUB {sub}); no catalogued geometry.";
            return false;
        }

        var (width, height) = (entry.Width, entry.Height);
        if (FblSharedByPm.TryGetValue(fbl, out var byPm))
        {
            if (!byPm.TryGetValue(pm, out var size))
            {
                error = $"FBL {fbl} is shared by several panel sizes and PM {pm} is not catalogued for it.";
                return false;
            }
            (width, height) = size;
        }

        if (entry.RowRepack)
        {
            error = $"FBL {fbl} ({width}x{height} RGB565 with a 176-pixel row re-pack) is not implemented.";
            return false;
        }

        var jpeg = forceJpeg ?? (entry.Jpeg && sub != entry.Rgb565Sub);
        var rotation = entry.Rotate ? EncodeRotation(width, height, jpeg, sub) : 0;
        var encoding = jpeg ? LcdPixelEncoding.Jpeg
            : entry.BigEndian || forceBigEndian ? LcdPixelEncoding.Rgb565BigEndian
            : LcdPixelEncoding.Rgb565LittleEndian;
        profile = new LcdPanelProfile(width, height, encoding, rotation, fbl, pm, sub);
        error = null;
        return true;
    }

    /// <summary>
    /// The original software's single resolution path for "mode 2" panels (raw bulk and LY): start at FBL 72
    /// (480x480), take the PM ladder's FBL when it names the PM, encode JPEG except for PM 32 and 50 (RGB565, PM 50
    /// big-endian), and add the documented 180° mount baseline of PM 6 on 480x480.
    /// </summary>
    public static bool TryResolveMode2(int pm, int sub, out LcdPanelProfile? profile, out string? error)
    {
        var fbl = InPmLadder(pm, sub) ? PmToFbl(pm, sub) : Mode2BaseFbl;
        var jpeg = pm is not (32 or 50);
        if (!TryResolve(fbl, pm, sub, out profile, out error, forceJpeg: jpeg, forceBigEndian: pm == 50)) return false;
        if (fbl is 72 or 129 && pm == 6)
            profile = profile! with { WireRotation = (profile.WireRotation + 180) % 360 };
        return true;
    }
}
