using System.Buffers.Binary;
using TCC.Core.Transport;

namespace TCC.Protocols.Lcd;

/// <summary>One CDB-sized piece of a SCSI frame.</summary>
public readonly record struct ScsiFrameChunk(int Index, uint Command, int Offset, int Size);

/// <summary>
/// Wire format of Thermalright USB mass-storage LCDs (87CD:70DB, 0402:3922), spoken through SCSI pass-through.
/// <code>
/// CDB (16 bytes): command (LE32) | 00 × 8 | data length (LE32)          (no checksum reaches the wire)
/// Poll   0x000000F5  data-in  0xE100 bytes  → [0] = panel identity byte, [4..7] = A1 A2 A3 A4 while booting
/// Init   0x000001F5  data-out 0xE100 zero bytes (once per connection, before the first frame)
/// Frame  0x000101F5 | chunk &lt;&lt; 24  data-out  RGB565 in 0xE100-byte chunks (≤ 320×240) or 0x10000-byte chunks
/// </code>
/// Source: the TRCC Linux project's reverse engineering of USBLCD.exe (GPL-3.0,
/// https://github.com/Lexonight1/thermalright-trcc-linux: doc/REFERENCE_TECHNICAL.md, dev/decompiler/AUDIT_SCSI.md,
/// src/trcc/adapters/device/scsi_lcd.py). Independent C# implementation.
/// </summary>
public static class ScsiLcdProtocol
{
    public const int CdbLength = 16;
    public const uint PollCommand = 0xF5;
    public const uint InitCommand = 0x1F5;
    public const int PollSize = 0xE100;
    public const uint FrameCommandBase = 0x101F5;
    public const int LargeChunkSize = 0x10000;
    public const int SmallChunkSize = 0xE100;
    /// <summary>Panels of this many pixels or fewer use <see cref="SmallChunkSize"/>.</summary>
    public const int SmallDisplayPixels = 76_800;
    /// <summary>The vendor's SCSI path only ever emits chunk indices 0..3; more would be invented protocol.</summary>
    public const int MaxFrameChunks = 4;
    public const int HandshakeTimeoutMs = 10_000;
    public const int FrameTimeoutMs = 5_000;
    public const int MaxBootPolls = 5;

    /// <summary>Poll reply bytes 4..7 while the panel is still booting.</summary>
    public static ReadOnlySpan<byte> BootSignature => [0xA1, 0xA2, 0xA3, 0xA4];

    public static readonly TimeSpan BootWait = TimeSpan.FromSeconds(3);
    /// <summary>
    /// Pause between poll and init. The reference measured the storage stack resetting the USB link right after the
    /// poll on Windows; an init sent into that reset is lost and the panel then ignores every frame.
    /// </summary>
    public static readonly TimeSpan PostPollSettle = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan PostInitDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>Poll identity bytes the vendor software classifies, with the FBL each one means.</summary>
    public static IReadOnlyDictionary<byte, int> KnownIdentities { get; } = new Dictionary<byte, int>
    {
        [(byte)'$'] = 36,  // 240x240
        [(byte)'2'] = 50,  // 320x240
        [(byte)'3'] = 51,  // 320x240, big-endian on the SCSI wire
        [(byte)'d'] = 100, // 320x320
        [(byte)'e'] = 101, // 320x320
    };

    public static void WriteCdb(Span<byte> cdb, uint command, int dataLength)
    {
        if (cdb.Length < CdbLength) throw new ArgumentException("A CDB is 16 bytes.", nameof(cdb));
        ArgumentOutOfRangeException.ThrowIfNegative(dataLength);
        cdb[..CdbLength].Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(cdb, command);
        BinaryPrimitives.WriteUInt32LittleEndian(cdb[12..], (uint)dataLength);
    }

    public static byte[] BuildCdb(uint command, int dataLength)
    {
        var cdb = new byte[CdbLength];
        WriteCdb(cdb, command, dataLength);
        return cdb;
    }

    public static byte[] BuildPollCdb() => BuildCdb(PollCommand, PollSize);

    public static byte[] BuildInitCdb() => BuildCdb(InitCommand, PollSize);

    public static uint FrameChunkCommand(int index) => FrameCommandBase | ((uint)index << 24);

    /// <summary>Parses a CDB back into (command, data length); false when it is not this protocol's 16-byte layout.</summary>
    public static bool TryParseCdb(ReadOnlySpan<byte> cdb, out uint command, out int dataLength)
    {
        command = 0;
        dataLength = 0;
        if (cdb.Length != CdbLength || cdb[0] != 0xF5 || cdb[4..12].ContainsAnyExcept((byte)0)) return false;
        command = BinaryPrimitives.ReadUInt32LittleEndian(cdb);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(cdb[12..]);
        if (length > int.MaxValue) return false;
        dataLength = (int)length;
        return true;
    }

    /// <summary>The CDB sequence for one RGB565 frame of a <paramref name="width"/>×<paramref name="height"/> panel.</summary>
    /// <exception cref="NotSupportedException">The frame would need more than <see cref="MaxFrameChunks"/> chunks.</exception>
    public static IReadOnlyList<ScsiFrameChunk> GetFrameChunks(int width, int height)
    {
        var pixels = checked(width * height);
        var chunkSize = pixels <= SmallDisplayPixels ? SmallChunkSize : LargeChunkSize;
        var total = pixels * 2;
        var chunks = new List<ScsiFrameChunk>();
        for (int offset = 0, index = 0; offset < total; offset += chunkSize, index++)
            chunks.Add(new ScsiFrameChunk(index, FrameChunkCommand(index), offset, Math.Min(chunkSize, total - offset)));
        if (chunks.Count > MaxFrameChunks)
            throw new NotSupportedException(
                $"A {width}x{height} SCSI frame needs {chunks.Count} chunks; the documented protocol has at most {MaxFrameChunks}.");
        return chunks;
    }

    /// <summary>True when the poll reply carries the boot signature at bytes 4..7.</summary>
    public static bool IsBooting(ReadOnlySpan<byte> poll) => poll.Length >= 8 && poll[4..8].SequenceEqual(BootSignature);

    /// <summary>
    /// Whether a poll's data can be trusted. Besides a clean completion, panels are documented to answer the poll
    /// with an OS timeout while reporting SCSI status GOOD and delivering the full reply; such data is kept when it is
    /// not all zero (the transport zero-fills data-in buffers first, so all-zero means nothing arrived).
    /// </summary>
    public static bool IsPollDataUsable(ScsiCommandResult result, ReadOnlySpan<byte> data) =>
        result.Outcome switch
        {
            ScsiCommandOutcome.Success => true,
            ScsiCommandOutcome.TimedOut => result.ScsiStatus == 0 && data.ContainsAnyExcept((byte)0),
            _ => false,
        };

    /// <summary>Resolves a poll identity byte (reply byte 0) to the panel profile.</summary>
    public static bool TryResolvePanel(byte identity, out LcdPanelProfile? profile, out string? error)
    {
        profile = null;
        if (!KnownIdentities.TryGetValue(identity, out var fbl))
        {
            error = $"The SCSI panel answered its poll with identity byte 0x{identity:X2}, which the original software " +
                    "does not classify ('$', '2', '3', 'd' or 'e' are known). The panel will not be driven.";
            return false;
        }
        // FBL 51 is big-endian on the SCSI wire only (the HID wire's FBL 51 is little-endian).
        if (!LcdPanelCatalog.TryResolve(fbl, fbl, 0, out profile, out error, forceBigEndian: fbl == 51)) return false;
        GetFrameChunks(profile!.Width, profile.Height); // asserts the four-chunk ceiling
        return true;
    }
}
