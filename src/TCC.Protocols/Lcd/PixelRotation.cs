using System.Runtime.InteropServices;

namespace TCC.Protocols.Lcd;

/// <summary>
/// Clockwise quarter-turn rotation of 32-bit pixel images (BGRA32). Rotating by 90 or 270 degrees swaps the image's
/// width and height.
/// </summary>
public static class PixelRotation
{
    /// <summary>Normalizes an angle to 0, 90, 180 or 270. Anything that is not a multiple of 90 is rejected.</summary>
    public static int Normalize(int degrees)
    {
        var d = ((degrees % 360) + 360) % 360;
        if (d % 90 != 0) throw new ArgumentOutOfRangeException(nameof(degrees), degrees, "Rotation must be a multiple of 90 degrees.");
        return d;
    }

    /// <summary>Size of a <paramref name="width"/>×<paramref name="height"/> image after a clockwise rotation.</summary>
    public static (int Width, int Height) RotatedSize(int width, int height, int degrees) =>
        Normalize(degrees) is 90 or 270 ? (height, width) : (width, height);

    /// <summary>
    /// Index in the rotated image of source pixel (<paramref name="x"/>, <paramref name="y"/>) of a
    /// <paramref name="width"/>×<paramref name="height"/> image rotated clockwise by an already-normalized angle.
    /// </summary>
    public static int DestinationIndex(int x, int y, int width, int height, int normalizedDegrees) => normalizedDegrees switch
    {
        0 => y * width + x,
        // 90° clockwise: x' = H-1-y, y' = x, rotated width = H.
        90 => x * height + (height - 1 - y),
        // 180°: x' = W-1-x, y' = H-1-y.
        180 => (height - 1 - y) * width + (width - 1 - x),
        // 270° clockwise: x' = y, y' = W-1-x, rotated width = H.
        270 => (width - 1 - x) * height + y,
        _ => throw new ArgumentOutOfRangeException(nameof(normalizedDegrees)),
    };

    /// <summary>Rotates a BGRA32 image clockwise into <paramref name="destination"/> (same byte length as the source).</summary>
    public static void RotateBgra32(ReadOnlySpan<byte> source, int width, int height, Span<byte> destination, int degrees)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var pixels = checked(width * height);
        if (source.Length < pixels * 4) throw new ArgumentException("Source is smaller than width*height*4.", nameof(source));
        if (destination.Length < pixels * 4) throw new ArgumentException("Destination is smaller than width*height*4.", nameof(destination));

        var rotation = Normalize(degrees);
        var src = MemoryMarshal.Cast<byte, uint>(source[..(pixels * 4)]);
        var dst = MemoryMarshal.Cast<byte, uint>(destination[..(pixels * 4)]);
        if (rotation == 0)
        {
            src.CopyTo(dst);
            return;
        }

        for (var y = 0; y < height; y++)
        {
            var row = src.Slice(y * width, width);
            for (var x = 0; x < width; x++)
                dst[DestinationIndex(x, y, width, height, rotation)] = row[x];
        }
    }
}
