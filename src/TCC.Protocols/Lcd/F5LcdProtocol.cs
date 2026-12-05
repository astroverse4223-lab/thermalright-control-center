using System.Buffers.Binary;

namespace TCC.Protocols.Lcd;

/// <summary>Parsed handshake reply of an F5 LCD.</summary>
/// <param name="Identity">Reply byte 0: 0x36 ('6'), 0x65 ('e') or 0x66 ('f') on known panels.</param>
/// <param name="Second">Reply byte 1 (meaning undocumented; the original software forwards it as the SUB slot).</param>
/// <param name="Serial">Reply bytes 10..13 as upper-case hex.</param>
public sealed record F5HandshakeReply(byte Identity, byte Second, string Serial)
{
    public bool IsKnownIdentity => F5LcdProtocol.IsKnownIdentity(Identity);
}

/// <summary>
/// Wire format of the F5 LCD family (0416:5406, 0418:5303, 0418:5304), raw bulk OUT 0x02 / IN 0x81.
/// <code>
/// Handshake host→dev (1040): F5 00 01 00 BC FF B6 C8 | 00 00 00 00 | 00 04 00 00 | 00 × 1024
///           dev→host (1024): [0] identity ('6' → 320×240, 'e'/'f' → 320×320) | [1] | ... | id[10..13]
/// Frame     host→dev: F5 01 01 00 BC FF B6 C8 | 00 00 00 00 | payload length LE32 | RGB565 payload   (one transfer)
///           dev→host: 16-byte acknowledgement
/// </code>
/// The payload size is fixed by the identity: 153,600 bytes for '6', 204,800 otherwise. Source: the TRCC Linux
/// project's reverse engineering of USBLCDNEW (GPL-3.0, https://github.com/Lexonight1/thermalright-trcc-linux:
/// doc/PROTOCOL_USBLCDNEW.md, dev/decompiler/AUDIT_WIRE.md, src/trcc/adapters/device/_f5.py). Independent C#
/// implementation.
/// </summary>
public static class F5LcdProtocol
{
    public const byte WriteEndpoint = 0x02;
    public const byte ReadEndpoint = 0x81;
    public const int HeaderSize = 16;
    public const int ResponseSize = 1024;
    public const int HandshakeSize = HeaderSize + ResponseSize;
    public const int AckSize = 16;
    public const int DefaultPayloadSize = 204_800;
    public const int SmallPayloadSize = 153_600;
    public const int MinReplyLength = 14;
    public const int DefaultHandshakeTimeoutMs = 5000;

    public static ReadOnlySpan<byte> CommandPrefix => [0xF5, 0x00, 0x01, 0x00, 0xBC, 0xFF, 0xB6, 0xC8];
    public static ReadOnlySpan<byte> FramePrefix => [0xF5, 0x01, 0x01, 0x00, 0xBC, 0xFF, 0xB6, 0xC8];

    public static bool IsKnownIdentity(byte identity) => identity is 0x36 or 0x65 or 0x66;

    public static byte[] BuildHandshake()
    {
        var packet = new byte[HandshakeSize];
        CommandPrefix.CopyTo(packet);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), ResponseSize);
        return packet;
    }

    /// <summary>Parses a handshake reply; null when it is shorter than 14 bytes.</summary>
    public static F5HandshakeReply? ParseHandshake(ReadOnlySpan<byte> reply) =>
        reply.Length < MinReplyLength ? null : new F5HandshakeReply(reply[0], reply[1], Convert.ToHexString(reply[10..14]));

    /// <summary>Frame payload bytes for a panel answering <paramref name="identity"/>.</summary>
    public static int PayloadSize(byte identity) => identity == 0x36 ? SmallPayloadSize : DefaultPayloadSize;

    /// <summary>Identity → FBL (identity − 1: 53, 100, 101) → profile.</summary>
    public static bool TryResolvePanel(byte identity, out LcdPanelProfile? profile, out string? error)
    {
        profile = null;
        if (!IsKnownIdentity(identity))
        {
            error = $"The F5 panel answered with identity byte 0x{identity:X2}; only 0x36, 0x65 and 0x66 are documented.";
            return false;
        }
        var fbl = identity - 1;
        if (!LcdPanelCatalog.TryResolve(fbl, fbl, 0, out profile, out error)) return false;
        if (profile!.Rgb565FrameBytes != PayloadSize(identity))
        {
            error = $"F5 identity 0x{identity:X2} resolves to {profile.Width}x{profile.Height}, which does not match its " +
                    $"documented {PayloadSize(identity)}-byte payload.";
            profile = null;
            return false;
        }
        return true;
    }

    public static void WriteFrameHeader(Span<byte> header, int payloadLength)
    {
        if (header.Length < HeaderSize) throw new ArgumentException("Header buffer is too small.", nameof(header));
        header[..HeaderSize].Clear();
        FramePrefix.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], (uint)payloadLength);
    }

    public static byte[] BuildFrameHeader(int payloadLength)
    {
        var header = new byte[HeaderSize];
        WriteFrameHeader(header, payloadLength);
        return header;
    }

    /// <summary>Header + payload in one buffer (the frame is sent as one transfer).</summary>
    public static byte[] BuildFramePacket(ReadOnlySpan<byte> payload)
    {
        var packet = new byte[HeaderSize + payload.Length];
        WriteFrameHeader(packet, payload.Length);
        payload.CopyTo(packet.AsSpan(HeaderSize));
        return packet;
    }
}
