using System.Buffers.Binary;

namespace TCC.Protocols.Lcd;

/// <summary>Parsed handshake reply of a HID type 2 ("H") LCD.</summary>
/// <param name="Pm">Product-mode byte (reply byte 5).</param>
/// <param name="Sub">SUB byte (reply byte 4).</param>
/// <param name="MagicValid">Reply opens with DA DB DC DD.</param>
/// <param name="StatusOk">Reply is at least 20 bytes and byte 12 is 0x01.</param>
/// <param name="HasSerial">Byte 16 is 0x10 (the "data present" flag) and the reply carries bytes 20..35.</param>
/// <param name="Serial">Bytes 20..35 as upper-case hex when <paramref name="HasSerial"/>.</param>
public sealed record HidType2HandshakeReply(byte Pm, byte Sub, bool MagicValid, bool StatusOk, bool HasSerial, string? Serial)
{
    public bool IsValid => MagicValid && StatusOk;
}

/// <summary>
/// Wire format of the HID type 2 ("H") LCD family (0416:5302), raw bulk OUT 0x02 / IN 0x81.
/// <code>
/// Handshake host→dev (512): DA DB DC DD | 00×8 | 01 | 00×499
///           dev→host (512): DA DB DC DD | SUB | PM | ... | [12]=01 | ... | [16]=10 | serial[20..35]
/// Frame     host→dev: DA DB DC DD | 02 00 | mode (00 00 JPEG / 01 00 RGB565) | width LE16 | height LE16 |
///                     02 00 00 00 | payload length LE32 | payload | zero padding to a multiple of 512
/// </code>
/// RGB565 frames always declare 240×320 in the header (hard-coded by the original software); JPEG frames declare the
/// panel resolution. Source: the TRCC Linux project's reverse engineering of USBLCDNEW / TRCC (GPL-3.0,
/// https://github.com/Lexonight1/thermalright-trcc-linux: doc/PROTOCOL_USBLCDNEW.md, src/trcc/adapters/device/hid_lcd.py).
/// Independent C# implementation.
/// </summary>
public static class HidType2LcdProtocol
{
    public const byte WriteEndpoint = 0x02;
    public const byte ReadEndpoint = 0x81;
    public const int HandshakeSize = 512;
    public const int ResponseSize = 512;
    public const int HeaderSize = 20;
    public const int Alignment = 512;
    public const byte CommandDeviceInfo = 0x01;
    public const byte CommandPicture = 0x02;
    public const int Rgb565HeaderWidth = 240;
    public const int Rgb565HeaderHeight = 320;
    public const int DefaultHandshakeTimeoutMs = 5000;

    /// <summary>The original software sleeps 1 ms after each frame.</summary>
    public static readonly TimeSpan MinFrameGap = TimeSpan.FromMilliseconds(1);

    public static ReadOnlySpan<byte> Magic => [0xDA, 0xDB, 0xDC, 0xDD];

    public static byte[] BuildHandshake()
    {
        var packet = new byte[HandshakeSize];
        Magic.CopyTo(packet);
        packet[12] = CommandDeviceInfo;
        return packet;
    }

    /// <summary>Parses a handshake reply; null when it is too short to carry PM/SUB.</summary>
    public static HidType2HandshakeReply? ParseHandshake(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 6) return null;
        var magic = reply[..4].SequenceEqual(Magic);
        var status = reply.Length >= 20 && reply[12] == CommandDeviceInfo;
        var hasSerial = reply.Length >= 36 && reply[16] == 0x10;
        return new HidType2HandshakeReply(reply[5], reply[4], magic, status, hasSerial,
            hasSerial ? Convert.ToHexString(reply[20..36]) : null);
    }

    /// <summary>PM → FBL → profile (the panel's own PM and SUB select size, encoder and rotation).</summary>
    public static bool TryResolvePanel(HidType2HandshakeReply reply, out LcdPanelProfile? profile, out string? error)
    {
        var fbl = LcdPanelCatalog.PmToFbl(reply.Pm, reply.Sub);
        if (LcdPanelCatalog.TryResolve(fbl, reply.Pm, reply.Sub, out profile, out error)) return true;
        error = $"The HID LCD reported PM {reply.Pm} / SUB {reply.Sub}: {error}";
        return false;
    }

    /// <summary>Rounds up to the next multiple of 512.</summary>
    public static int AlignedLength(int length) => checked((length + Alignment - 1) / Alignment * Alignment);

    /// <summary>Total packet length (header + payload, 512-aligned) for a payload.</summary>
    public static int PacketLength(int payloadLength) => AlignedLength(checked(HeaderSize + payloadLength));

    /// <summary>Writes the 20-byte frame header. <paramref name="width"/>/<paramref name="height"/> are used for JPEG only.</summary>
    public static void WriteFrameHeader(Span<byte> header, bool jpeg, int width, int height, int payloadLength)
    {
        if (header.Length < HeaderSize) throw new ArgumentException("Header buffer is too small.", nameof(header));
        header[..HeaderSize].Clear();
        Magic.CopyTo(header);
        header[4] = CommandPicture;
        header[6] = jpeg ? (byte)0x00 : (byte)0x01;
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)(jpeg ? width : Rgb565HeaderWidth));
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], (ushort)(jpeg ? height : Rgb565HeaderHeight));
        header[12] = 0x02;
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], (uint)payloadLength);
    }

    /// <summary>Builds the full 512-aligned frame packet into <paramref name="packet"/>; returns its length.</summary>
    public static int WriteFramePacket(Span<byte> packet, ReadOnlySpan<byte> payload, bool jpeg, int width, int height)
    {
        var length = PacketLength(payload.Length);
        if (packet.Length < length) throw new ArgumentException("Packet buffer is too small.", nameof(packet));
        WriteFrameHeader(packet, jpeg, width, height, payload.Length);
        payload.CopyTo(packet[HeaderSize..]);
        packet[(HeaderSize + payload.Length)..length].Clear();
        return length;
    }

    public static byte[] BuildFramePacket(ReadOnlySpan<byte> payload, bool jpeg, int width, int height)
    {
        var packet = new byte[PacketLength(payload.Length)];
        WriteFramePacket(packet, payload, jpeg, width, height);
        return packet;
    }
}
