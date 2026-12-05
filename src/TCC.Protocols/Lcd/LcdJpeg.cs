using System.Buffers.Binary;

namespace TCC.Protocols.Lcd;

/// <summary>
/// JPEG encoder used for panels whose firmware takes JPEG frames (the large HID type 2 and LY panels). The protocol
/// layer has no imaging dependency, so the application supplies one (for example backed by SkiaSharp).
/// </summary>
public interface ILcdJpegEncoder
{
    /// <summary>
    /// Encodes an opaque BGRA32 image as a baseline JPEG of exactly <paramref name="width"/>×<paramref name="height"/>.
    /// The result must be smaller than <paramref name="maxBytes"/>; an encoder lowers its quality to get there and
    /// throws when it cannot.
    /// </summary>
    byte[] Encode(ReadOnlySpan<byte> bgra, int width, int height, int maxBytes);
}

/// <summary>Header-only JPEG inspection (no decoding).</summary>
public static class JpegInfo
{
    /// <summary>True when the data starts with the JPEG SOI marker FF D8.</summary>
    public static bool HasSignature(ReadOnlySpan<byte> data) => data.Length >= 2 && data[0] == 0xFF && data[1] == 0xD8;

    /// <summary>
    /// Reads width and height from the first start-of-frame segment (SOF0..SOF15 except DHT/JPG/DAC markers
    /// C4, C8, CC) by walking the marker segments.
    /// </summary>
    public static bool TryReadDimensions(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = height = 0;
        if (!HasSignature(data)) return false;
        var i = 2;
        while (i + 9 < data.Length)
        {
            if (data[i] != 0xFF) { i++; continue; }
            var marker = data[i + 1];
            if (marker is 0xFF) { i++; continue; } // fill byte
            if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) { i += 2; continue; } // markers without a length
            if (marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC))
            {
                height = BinaryPrimitives.ReadUInt16BigEndian(data[(i + 5)..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(data[(i + 7)..]);
                return width > 0 && height > 0;
            }
            if (marker == 0xD9 || marker == 0xDA) return false; // end of image / start of scan before any SOF
            i += 2 + BinaryPrimitives.ReadUInt16BigEndian(data[(i + 2)..]);
        }
        return false;
    }
}
