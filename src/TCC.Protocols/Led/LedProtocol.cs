using System.Buffers.Binary;
using TCC.Core.Color;

namespace TCC.Protocols.Led;

/// <summary>Parsed handshake reply of an HID LED controller.</summary>
public sealed record LedHandshakeReply(byte[] Header, byte Sub, byte Pm, byte Command, bool MagicValid, byte[] Raw)
{
    public bool LooksValid => MagicValid || LedModelRegistry.IsFingerprintHeader(Header);
}

/// <summary>
/// Wire format of Thermalright HID LED controllers (0416:8001): 64-byte reports.
/// <code>
/// Handshake  host→dev: DA DB DC DD | 00×8 | 01 | 00×51
///            dev→host: DA DB DC DD | SUB | PM | ... | [12]=01 | ...
/// LED data   host→dev: DA DB DC DD | 00×8 | 02 | 00×3 | len(LE16) | 00 00 | R G B × N   (chunked into 64-byte reports)
/// </code>
/// Each channel is scaled by 0.4 before transmission (original TRCC SendHidVal behavior).
/// </summary>
public static class LedProtocol
{
    public const int ReportSize = 64;
    public const int HeaderSize = 20;
    public const byte CommandInit = 1;
    public const byte CommandData = 2;
    public const double ColorScale = 0.4;

    /// <summary>Firmware garbles frames that arrive less than this apart.</summary>
    public static readonly TimeSpan MinFrameGap = TimeSpan.FromMilliseconds(30);
    public static readonly TimeSpan PreHandshakeDelay = TimeSpan.FromMilliseconds(50);
    public static readonly TimeSpan PostHandshakeDelay = TimeSpan.FromMilliseconds(200);

    public static ReadOnlySpan<byte> Magic => [0xDA, 0xDB, 0xDC, 0xDD];

    public static byte[] BuildHandshakeReport()
    {
        var r = new byte[ReportSize];
        Magic.CopyTo(r);
        r[12] = CommandInit;
        return r;
    }

    public static LedHandshakeReply? ParseHandshake(ReadOnlySpan<byte> response)
    {
        if (response.Length < 13) return null;
        var header = response[..4].ToArray();
        return new LedHandshakeReply(header, response[4], response[5], response[12], response[..4].SequenceEqual(Magic), response.ToArray());
    }

    /// <summary>Builds the full LED data packet (header + scaled RGB payload) for colors already in wire order.</summary>
    public static byte[] BuildDataPacket(ReadOnlySpan<Rgb> wireColors)
    {
        var payloadLength = wireColors.Length * 3;
        if (payloadLength > ushort.MaxValue) throw new ArgumentException("Too many LEDs", nameof(wireColors));

        var packet = new byte[HeaderSize + payloadLength];
        Magic.CopyTo(packet);
        packet[12] = CommandData;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(16), (ushort)payloadLength);

        var body = packet.AsSpan(HeaderSize);
        for (var i = 0; i < wireColors.Length; i++)
        {
            body[i * 3] = Scale(wireColors[i].R);
            body[i * 3 + 1] = Scale(wireColors[i].G);
            body[i * 3 + 2] = Scale(wireColors[i].B);
        }
        return packet;
    }

    /// <summary>Splits a packet into 64-byte reports, zero-padding the last.</summary>
    public static IEnumerable<byte[]> ToReports(byte[] packet)
    {
        for (var offset = 0; offset < packet.Length; offset += ReportSize)
        {
            var report = new byte[ReportSize];
            var count = Math.Min(ReportSize, packet.Length - offset);
            Array.Copy(packet, offset, report, 0, count);
            yield return report;
        }
    }

    public static int ReportCount(int ledCount) => (HeaderSize + ledCount * 3 + ReportSize - 1) / ReportSize;

    internal static byte Scale(byte channel) => (byte)(int)(channel * ColorScale);
}
