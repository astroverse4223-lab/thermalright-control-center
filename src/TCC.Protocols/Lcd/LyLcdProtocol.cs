using System.Buffers.Binary;

namespace TCC.Protocols.Lcd;

/// <summary>The two LY firmware variants, told apart by USB product id.</summary>
public enum LyVariant
{
    /// <summary>0416:5408 — OUT endpoint 0x09, chunk byte 8 = 1, chunk count padded to a multiple of 4.</summary>
    Ly,
    /// <summary>0416:5409 — OUT endpoint 0x02, chunk byte 8 = 2, no chunk padding.</summary>
    Ly1,
}

/// <summary>Parsed handshake reply of an LY LCD.</summary>
/// <param name="Raw20">Reply byte 20 (PM source).</param>
/// <param name="Raw22">Reply byte 22 (SUB source).</param>
/// <param name="Pm">Derived PM: LY 64 + byte 20 (values ≤ 3 read as 1); LY1 49 + byte 20.</param>
/// <param name="Sub">Derived SUB: LY byte 22 + 1; LY1 byte 22.</param>
/// <param name="IsValid">Byte 0 = 0x03, byte 1 = 0xFF and byte 8 = 0x01.</param>
/// <param name="Id">Reply bytes 16..19 as upper-case hex.</param>
public sealed record LyHandshakeReply(LyVariant Variant, byte Raw20, byte Raw22, int Pm, int Sub, bool IsValid, string Id);

/// <summary>
/// Wire format of the LY chunked-bulk LCDs (0416:5408 "LY", 0416:5409 "LY1"). IN endpoint 0x81.
/// <code>
/// Handshake host→dev: 02 FF 00 00 00 00 00 00 01 00 00 00 00 00 00 00 | zeros   (LY 2048 bytes, LY1 512 bytes)
///           dev→host: [0]=03 [1]=FF [8]=01 | id[16..19] | [20] PM source | [22] SUB source
/// Frame     payload split into 512-byte chunks, each:
///           01 FF | total payload LE32 | chunk data length LE16 (496, remainder in the last) | 01 (LY) / 02 (LY1) |
///           chunk count LE16 | chunk index LE16 | 00 00 00 | 496 data bytes
///           chunk count = payload / 496 + 1; LY pads with all-zero chunks to a multiple of 4.
///           Written in 4096-byte transfers (LY's last transfer 2048), then a 512-byte acknowledgement is read.
/// </code>
/// Source: the TRCC Linux project's reverse engineering of USBLCDNEW (GPL-3.0,
/// https://github.com/Lexonight1/thermalright-trcc-linux: doc/PROTOCOL_USBLCDNEW.md, doc/REFERENCE_TECHNICAL.md,
/// dev/decompiler/AUDIT_WIRE.md, src/trcc/adapters/device/ly_lcd.py). Independent C# implementation.
/// </summary>
public static class LyLcdProtocol
{
    public const ushort PidLy = 0x5408;
    public const ushort PidLy1 = 0x5409;
    public const byte ReadEndpoint = 0x81;
    public const int ChunkSize = 512;
    public const int ChunkHeaderSize = 16;
    public const int ChunkDataSize = ChunkSize - ChunkHeaderSize; // 496
    public const int UsbWriteSize = 4096;
    public const int LyTailWriteSize = 2048;
    /// <summary>Read buffer for replies and acknowledgements (LY1's documented 511-byte reads fit in it).</summary>
    public const int ResponseSize = 512;
    public const int MinReplyLength = 23;
    public const int DefaultHandshakeTimeoutMs = 1000;

    /// <summary>The firmware reverts to its logo ~2-3 s after the last frame; the original resends about every 150 ms.</summary>
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromMilliseconds(150);

    public static ReadOnlySpan<byte> HandshakeHeader =>
        [0x02, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

    public static LyVariant? VariantFor(ushort pid) => pid switch
    {
        PidLy => LyVariant.Ly,
        PidLy1 => LyVariant.Ly1,
        _ => null,
    };

    public static byte WriteEndpoint(LyVariant variant) => variant == LyVariant.Ly ? (byte)0x09 : (byte)0x02;

    public static int HandshakeSize(LyVariant variant) => variant == LyVariant.Ly ? 2048 : 512;

    /// <summary>Bytes the original software reads for the handshake reply and the acknowledgement.</summary>
    public static int DocumentedReplySize(LyVariant variant) => variant == LyVariant.Ly ? 512 : 511;

    public static byte ChunkCommand(LyVariant variant) => variant == LyVariant.Ly ? (byte)1 : (byte)2;

    public static byte[] BuildHandshake(LyVariant variant)
    {
        var packet = new byte[HandshakeSize(variant)];
        HandshakeHeader.CopyTo(packet);
        return packet;
    }

    /// <summary>Parses a handshake reply; null when it is too short to carry bytes 20 and 22.</summary>
    public static LyHandshakeReply? ParseHandshake(LyVariant variant, ReadOnlySpan<byte> reply)
    {
        if (reply.Length < MinReplyLength) return null;
        var valid = reply[0] == 0x03 && reply[1] == 0xFF && reply[8] == 0x01;
        var raw20 = reply[20];
        var raw22 = reply[22];
        var (pm, sub) = variant == LyVariant.Ly
            ? (64 + (raw20 <= 3 ? 1 : raw20), raw22 + 1)
            : (49 + raw20, (int)raw22);
        return new LyHandshakeReply(variant, raw20, raw22, pm, sub, valid, Convert.ToHexString(reply[16..20]));
    }

    /// <summary>Resolves PM/SUB through the same "mode 2" path as raw-bulk panels.</summary>
    public static bool TryResolvePanel(LyHandshakeReply reply, out LcdPanelProfile? profile, out string? error)
    {
        if (LcdPanelCatalog.TryResolveMode2(reply.Pm, reply.Sub, out profile, out error)) return true;
        error = $"The LY panel reported PM {reply.Pm} / SUB {reply.Sub}: {error}";
        return false;
    }

    /// <summary>Data chunks for a payload: payload / 496 + 1 (an exact multiple of 496 ends with an empty chunk).</summary>
    public static int ChunkCount(int payloadLength) => payloadLength / ChunkDataSize + 1;

    /// <summary>Chunks actually written: LY pads to a multiple of 4.</summary>
    public static int PaddedChunkCount(LyVariant variant, int chunkCount) =>
        variant == LyVariant.Ly ? (chunkCount + 3) / 4 * 4 : chunkCount;

    /// <summary>Total bytes written for a payload.</summary>
    public static int TransferLength(LyVariant variant, int payloadLength) =>
        checked(PaddedChunkCount(variant, ChunkCount(payloadLength)) * ChunkSize);

    public static void WriteChunkHeader(Span<byte> header, LyVariant variant, int totalLength, int dataLength, int chunkCount, int index)
    {
        if (header.Length < ChunkHeaderSize) throw new ArgumentException("Header buffer is too small.", nameof(header));
        header[..ChunkHeaderSize].Clear();
        header[0] = 0x01;
        header[1] = 0xFF;
        BinaryPrimitives.WriteUInt32LittleEndian(header[2..], (uint)totalLength);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)dataLength);
        header[8] = ChunkCommand(variant);
        BinaryPrimitives.WriteUInt16LittleEndian(header[9..], (ushort)chunkCount);
        BinaryPrimitives.WriteUInt16LittleEndian(header[11..], (ushort)index);
    }

    /// <summary>Writes the complete chunk stream for a payload into <paramref name="destination"/>; returns its length.</summary>
    public static int WriteChunks(Span<byte> destination, LyVariant variant, ReadOnlySpan<byte> payload)
    {
        var count = ChunkCount(payload.Length);
        if (count > ushort.MaxValue) throw new ArgumentException("Payload is too large for 16-bit chunk counters.", nameof(payload));
        var length = TransferLength(variant, payload.Length);
        if (destination.Length < length) throw new ArgumentException("Destination is too small.", nameof(destination));

        destination[..length].Clear();
        var lastLength = payload.Length % ChunkDataSize;
        for (var i = 0; i < count; i++)
        {
            var chunk = destination.Slice(i * ChunkSize, ChunkSize);
            var dataLength = i == count - 1 ? lastLength : ChunkDataSize;
            WriteChunkHeader(chunk, variant, payload.Length, dataLength, count, i);
            payload.Slice(i * ChunkDataSize, dataLength).CopyTo(chunk[ChunkHeaderSize..]);
        }
        return length;
    }

    public static byte[] BuildChunks(LyVariant variant, ReadOnlySpan<byte> payload)
    {
        var buffer = new byte[TransferLength(variant, payload.Length)];
        WriteChunks(buffer, variant, payload);
        return buffer;
    }

    /// <summary>Sizes of the bulk writes that carry <paramref name="transferLength"/> bytes.</summary>
    public static IReadOnlyList<int> WriteSizes(LyVariant variant, int transferLength)
    {
        var sizes = new List<int>();
        for (var position = 0; position < transferLength; position += UsbWriteSize)
        {
            var remaining = transferLength - position;
            sizes.Add(remaining >= UsbWriteSize ? UsbWriteSize
                : variant == LyVariant.Ly ? Math.Min(LyTailWriteSize, remaining) : remaining);
        }
        return sizes;
    }
}
