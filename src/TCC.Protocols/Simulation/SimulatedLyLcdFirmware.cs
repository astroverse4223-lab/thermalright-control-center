using System.Buffers.Binary;
using TCC.Protocols.Lcd;

namespace TCC.Protocols.Simulation;

/// <summary>
/// Simulated LY / LY1 chunked-bulk LCD firmware (0416:5408 / 0416:5409) as documented: answers the handshake with its
/// PM/SUB source bytes, checks every 512-byte chunk header, the LY padding chunks and the transfer sizes, and
/// acknowledges each frame. Used by tests and simulator mode; never touches hardware.
/// </summary>
public sealed class SimulatedLyLcdFirmware : SimulatedBulkLcdFirmwareBase
{
    private byte[]? _transfer;
    private int _filled;
    private IReadOnlyList<int> _writeSizes = [];
    private int _writeIndex;

    /// <param name="variant">LY (0416:5408) or LY1 (0416:5409).</param>
    /// <param name="raw20">Reply byte 20 (PM source).</param>
    /// <param name="raw22">Reply byte 22 (SUB source).</param>
    /// <param name="id">Four identifier bytes at reply offset 16.</param>
    public SimulatedLyLcdFirmware(LyVariant variant, byte raw20, byte raw22, byte[]? id = null)
        : base(LyLcdProtocol.WriteEndpoint(variant), LyLcdProtocol.ReadEndpoint)
    {
        if (id is not null && id.Length != 4) throw new ArgumentException("Identifier must be 4 bytes.", nameof(id));
        Variant = variant;
        Raw20 = raw20;
        Raw22 = raw22;
        Id = id ?? [0xA1, 0xB2, 0xC3, 0xD4];
        var reply = LyLcdProtocol.ParseHandshake(variant, BuildReply())!;
        (Pm, Sub) = (reply.Pm, reply.Sub);
        Profile = LyLcdProtocol.TryResolvePanel(reply, out var profile, out _) ? profile : null;
    }

    /// <summary>Firmware whose reply encodes the given PM/SUB (inverting the variant's documented formulas).</summary>
    public static SimulatedLyLcdFirmware FromPm(LyVariant variant, int pm, int sub)
    {
        if (variant == LyVariant.Ly)
        {
            var raw20 = pm == 65 ? 1 : pm - 64;
            if (raw20 is < 4 and not 1 || raw20 > 255 || sub is < 1 or > 256)
                throw new ArgumentOutOfRangeException(nameof(pm), $"LY cannot report PM {pm} / SUB {sub}.");
            return new SimulatedLyLcdFirmware(variant, (byte)raw20, (byte)(sub - 1));
        }
        if (pm is < 49 or > 49 + 255 || sub is < 0 or > 255)
            throw new ArgumentOutOfRangeException(nameof(pm), $"LY1 cannot report PM {pm} / SUB {sub}.");
        return new SimulatedLyLcdFirmware(variant, (byte)(pm - 49), (byte)sub);
    }

    public LyVariant Variant { get; }
    public byte Raw20 { get; }
    public byte Raw22 { get; }
    public byte[] Id { get; }
    public int Pm { get; }
    public int Sub { get; }
    public LcdPanelProfile? Profile { get; }

    /// <summary>When false, frames are taken but not acknowledged.</summary>
    public bool SendAcks { get; set; } = true;

    public byte[] BuildReply()
    {
        var r = new byte[LyLcdProtocol.DocumentedReplySize(Variant)];
        r[0] = 0x03;
        r[1] = 0xFF;
        r[8] = 0x01;
        Id.CopyTo(r, 16);
        r[20] = Raw20;
        r[22] = Raw22;
        return r;
    }

    protected override SimulatedLcdFrame? OnWrite(ReadOnlySpan<byte> data)
    {
        if (_transfer is null && !BeginTransfer(data)) return null;

        if (Variant == LyVariant.Ly)
        {
            var expected = _writeIndex < _writeSizes.Count ? _writeSizes[_writeIndex] : 0;
            if (data.Length != expected) Error($"LY write {_writeIndex} is {data.Length} bytes; expected {expected}");
        }
        else if (data.Length % LyLcdProtocol.ChunkSize != 0)
        {
            Error($"LY1 write of {data.Length} bytes is not a whole number of 512-byte chunks");
        }
        _writeIndex++;

        var take = Math.Min(data.Length, _transfer!.Length - _filled);
        data[..take].CopyTo(_transfer.AsSpan(_filled));
        _filled += take;
        if (take < data.Length) Error($"{data.Length - take} bytes written past the end of the frame");
        if (_filled < _transfer.Length) return null;

        var transfer = _transfer;
        _transfer = null;
        return CompleteFrame(transfer);
    }

    private bool BeginTransfer(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 2 && data[0] == 0x02 && data[1] == 0xFF)
        {
            if (data.Length != LyLcdProtocol.HandshakeSize(Variant))
                Error($"{Variant} handshake is {data.Length} bytes; documented size is {LyLcdProtocol.HandshakeSize(Variant)}");
            if (!data[..Math.Min(data.Length, LyLcdProtocol.ChunkHeaderSize)].SequenceEqual(LyLcdProtocol.HandshakeHeader) ||
                !AllZero(data[Math.Min(data.Length, LyLcdProtocol.ChunkHeaderSize)..]))
                Error("handshake bytes differ from the documented header + zeros");
            Reply(BuildReply(), isHandshake: true);
            return false;
        }
        if (data.Length < LyLcdProtocol.ChunkSize || data[0] != 0x01 || data[1] != 0xFF)
        {
            Error($"unexpected {data.Length}-byte write starting {Convert.ToHexString(data[..Math.Min(data.Length, 8)])}");
            return false;
        }

        var total = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[2..]);
        if (total > 16 * 1024 * 1024)
        {
            Error($"implausible payload length {total}");
            return false;
        }
        var length = LyLcdProtocol.TransferLength(Variant, total);
        _transfer = new byte[length];
        _filled = 0;
        _writeSizes = LyLcdProtocol.WriteSizes(Variant, length);
        _writeIndex = 0;
        return true;
    }

    private SimulatedLcdFrame? CompleteFrame(byte[] transfer)
    {
        var total = (int)BinaryPrimitives.ReadUInt32LittleEndian(transfer.AsSpan(2));
        var count = LyLcdProtocol.ChunkCount(total);
        var padded = LyLcdProtocol.PaddedChunkCount(Variant, count);
        var payload = new byte[total];
        var errors = 0;
        void Fail(string message) { Error(message); errors++; }

        if (_writeIndex != _writeSizes.Count && Variant == LyVariant.Ly)
            Fail($"LY frame arrived in {_writeIndex} writes; expected {_writeSizes.Count}");

        for (var i = 0; i < padded; i++)
        {
            var chunk = transfer.AsSpan(i * LyLcdProtocol.ChunkSize, LyLcdProtocol.ChunkSize);
            if (i >= count)
            {
                if (!AllZero(chunk)) Fail($"padding chunk {i} is not all zero");
                continue;
            }
            var dataLength = i == count - 1 ? total % LyLcdProtocol.ChunkDataSize : LyLcdProtocol.ChunkDataSize;
            if (chunk[0] != 0x01 || chunk[1] != 0xFF) Fail($"chunk {i} does not start with 01 FF");
            if (BinaryPrimitives.ReadUInt32LittleEndian(chunk[2..]) != total) Fail($"chunk {i} total length differs");
            if (BinaryPrimitives.ReadUInt16LittleEndian(chunk[6..]) != dataLength) Fail($"chunk {i} data length is not {dataLength}");
            if (chunk[8] != LyLcdProtocol.ChunkCommand(Variant)) Fail($"chunk {i} byte 8 is 0x{chunk[8]:X2}");
            if (BinaryPrimitives.ReadUInt16LittleEndian(chunk[9..]) != count) Fail($"chunk {i} chunk count is not {count}");
            if (BinaryPrimitives.ReadUInt16LittleEndian(chunk[11..]) != i) Fail($"chunk {i} carries the wrong index");
            if (!AllZero(chunk[13..16])) Fail($"chunk {i} header bytes 13..15 are not zero");
            if (!AllZero(chunk[(LyLcdProtocol.ChunkHeaderSize + dataLength)..])) Fail($"chunk {i} has bytes after its data");
            chunk.Slice(LyLcdProtocol.ChunkHeaderSize, dataLength).CopyTo(payload.AsSpan(i * LyLcdProtocol.ChunkDataSize));
        }

        if (Profile is null) { Fail($"frame received, but PM {Pm} / SUB {Sub} has no catalogued geometry"); return null; }
        if (Profile.IsJpeg)
        {
            if (!JpegInfo.TryReadDimensions(payload, out var w, out var h)) Fail("JPEG payload has no readable SOF segment");
            else if (w != Profile.WireWidth || h != Profile.WireHeight)
                Fail($"JPEG image is {w}x{h}; the wire image should be {Profile.WireWidth}x{Profile.WireHeight}");
        }
        else if (total != Profile.Rgb565FrameBytes)
        {
            Fail($"RGB565 payload is {total} bytes; the panel needs {Profile.Rgb565FrameBytes}");
        }

        if (SendAcks) Reply(new byte[LyLcdProtocol.DocumentedReplySize(Variant)]);
        return errors == 0 ? new SimulatedLcdFrame(payload, Profile) : null;
    }
}
