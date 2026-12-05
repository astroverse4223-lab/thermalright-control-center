using System.Buffers.Binary;
using TCC.Core.Devices;
using TCC.Core.Transport;
using TCC.Protocols.Lcd;

namespace TCC.Protocols.Tests;

/// <summary>Helpers shared by the LCD tests. Nothing here touches hardware.</summary>
internal static class LcdTestSupport
{
    public static readonly LcdDeviceOptions FastOptions = new() { UseProtocolDelays = false, AckTimeoutMs = 10, HandshakeTimeoutMs = 10 };

    public static DeviceIdentity Identity(ushort vid, ushort pid, DeviceFamily family) =>
        new($"sim:{vid:X4}:{pid:X4}", new UsbId(vid, pid), family, "Simulated LCD", null, null, null, true);

    /// <summary>A deterministic BGRA32 test pattern with distinct pixels.</summary>
    public static byte[] Pattern(int width, int height, int seed = 0)
    {
        var bgra = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = (y * width + x) * 4;
            bgra[i] = (byte)(x * 7 + seed);          // B
            bgra[i + 1] = (byte)(y * 5 + seed * 3);  // G
            bgra[i + 2] = (byte)((x + y) * 3 + seed); // R
            bgra[i + 3] = 255;
        }
        return bgra;
    }

    /// <summary>Independent reference: RGB565 wire bytes of a canvas turned clockwise by <paramref name="rotation"/>.</summary>
    public static byte[] ExpectedRgb565(byte[] bgra, int width, int height, int rotation, bool bigEndian)
    {
        var (ww, wh) = rotation is 90 or 270 ? (height, width) : (width, height);
        var result = new byte[ww * wh * 2];
        for (var wy = 0; wy < wh; wy++)
        for (var wx = 0; wx < ww; wx++)
        {
            // Inverse of the clockwise turn: which source pixel lands at (wx, wy)?
            var (x, y) = rotation switch
            {
                0 => (wx, wy),
                90 => (wy, height - 1 - wx),
                180 => (width - 1 - wx, height - 1 - wy),
                270 => (width - 1 - wy, wx),
                _ => throw new ArgumentOutOfRangeException(nameof(rotation)),
            };
            var s = (y * width + x) * 4;
            var (b, g, r) = (bgra[s], bgra[s + 1], bgra[s + 2]);
            var v = (ushort)(((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3));
            var d = (wy * ww + wx) * 2;
            if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(d), v);
            else BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(d), v);
        }
        return result;
    }

    /// <summary>The canvas after RGB565 quantization (what a decoded frame should equal).</summary>
    public static byte[] Quantized(byte[] bgra)
    {
        var result = new byte[bgra.Length];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            var (r, g, b) = Rgb565.Unpack(Rgb565.Pack(bgra[i + 2], bgra[i + 1], bgra[i]));
            result[i] = b;
            result[i + 1] = g;
            result[i + 2] = r;
            result[i + 3] = 255;
        }
        return result;
    }

    public static string Hex(ReadOnlySpan<byte> data) => Convert.ToHexString(data);
}

/// <summary>
/// Stand-in JPEG encoder: emits SOI, an APP0 segment, a SOF0 segment with the real dimensions, a digest of the input and
/// EOI. Records what it was asked to encode.
/// </summary>
internal sealed class FakeJpegEncoder : ILcdJpegEncoder
{
    public int Calls { get; private set; }
    public int LastWidth { get; private set; }
    public int LastHeight { get; private set; }
    public byte[]? LastInput { get; private set; }

    /// <summary>When set, the encoder returns this instead of a valid stream.</summary>
    public byte[]? Override { get; set; }

    public byte[] Encode(ReadOnlySpan<byte> bgra, int width, int height, int maxBytes)
    {
        Calls++;
        LastWidth = width;
        LastHeight = height;
        LastInput = bgra.ToArray();
        if (Override is not null) return Override;
        return Build(width, height, bgra[..Math.Min(bgra.Length, 64)]);
    }

    public static byte[] Build(int width, int height, ReadOnlySpan<byte> body)
    {
        var data = new List<byte> { 0xFF, 0xD8 };
        data.AddRange([0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        data.AddRange([0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width,
            0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01]);
        data.AddRange(body.ToArray());
        data.AddRange([0xFF, 0xD9]);
        return [.. data];
    }
}

/// <summary>An HID report channel that forwards reports to simulated bulk firmware (for the HID adapter path).</summary>
internal sealed class LoopbackHidTransport(IBulkTransport firmware, byte writeEndpoint, byte readEndpoint, int reportSize) : IHidTransport
{
    public int ReportsWritten { get; private set; }
    public int ReportSize => reportSize;
    public bool IsOpen => firmware.IsOpen;
    public bool IsSimulated => true;

    public void Write(ReadOnlySpan<byte> report, int timeoutMs)
    {
        if (report.Length != reportSize) throw new IOException("Report size mismatch");
        ReportsWritten++;
        firmware.Write(writeEndpoint, report, timeoutMs);
    }

    public int Read(Span<byte> buffer, int timeoutMs) => firmware.Read(readEndpoint, buffer, timeoutMs);

    public void FlushInput() { }

    public void Dispose() => firmware.Dispose();
}
