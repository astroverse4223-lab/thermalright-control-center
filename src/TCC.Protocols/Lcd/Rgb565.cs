using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace TCC.Protocols.Lcd;

/// <summary>Byte order of one RGB565 pixel on the wire.</summary>
public enum Rgb565ByteOrder
{
    /// <summary>Low byte first (green-low/blue bits first).</summary>
    LittleEndian,
    /// <summary>High byte first (red/green-high bits first).</summary>
    BigEndian,
}

/// <summary>
/// BGRA32 ⇄ RGB565 conversion. The packing is <c>((r &amp; 0xF8) &lt;&lt; 8) | ((g &amp; 0xFC) &lt;&lt; 3) | (b &gt;&gt; 3)</c>,
/// the formula documented for every Thermalright RGB565 panel by the TRCC Linux project
/// (https://github.com/Lexonight1/thermalright-trcc-linux, GPL-3.0). Alpha is ignored.
/// </summary>
public static class Rgb565
{
    public const int BytesPerPixel = 2;

    /// <summary>Packs one color into a 16-bit RGB565 value (host order).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort Pack(byte r, byte g, byte b) => (ushort)(((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3));

    /// <summary>Expands an RGB565 value to 8-bit channels (bit replication, so 0x1F → 0xFF).</summary>
    public static (byte R, byte G, byte B) Unpack(ushort value)
    {
        var r5 = value >> 11;
        var g6 = (value >> 5) & 0x3F;
        var b5 = value & 0x1F;
        return ((byte)((r5 << 3) | (r5 >> 2)), (byte)((g6 << 2) | (g6 >> 4)), (byte)((b5 << 3) | (b5 >> 2)));
    }

    /// <summary>Bytes needed for a <paramref name="width"/>×<paramref name="height"/> RGB565 image.</summary>
    public static int FrameLength(int width, int height) => checked(width * height * BytesPerPixel);

    /// <summary>
    /// Converts a BGRA32 image to RGB565, optionally rotating it clockwise by <paramref name="rotationDegrees"/>
    /// (0/90/180/270; 90 and 270 swap width and height of the output).
    /// </summary>
    public static void FromBgra32(ReadOnlySpan<byte> bgra, int width, int height, Span<byte> destination,
        Rgb565ByteOrder order, int rotationDegrees = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var pixels = checked(width * height);
        if (bgra.Length < pixels * 4) throw new ArgumentException("Source is smaller than width*height*4.", nameof(bgra));
        if (destination.Length < pixels * 2) throw new ArgumentException("Destination is smaller than width*height*2.", nameof(destination));

        var rotation = PixelRotation.Normalize(rotationDegrees);
        var src = MemoryMarshal.Cast<byte, uint>(bgra[..(pixels * 4)]);
        var dst = MemoryMarshal.Cast<byte, ushort>(destination[..(pixels * 2)]);
        // dst elements are stored in host order; swap when the requested wire order differs from it.
        var swap = (order == Rgb565ByteOrder.BigEndian) == BitConverter.IsLittleEndian;

        if (rotation == 0)
        {
            ConvertLinear(src, dst, swap);
            return;
        }

        for (var y = 0; y < height; y++)
        {
            var row = src.Slice(y * width, width);
            for (var x = 0; x < width; x++)
            {
                var v = PackBgra(row[x]);
                dst[PixelRotation.DestinationIndex(x, y, width, height, rotation)] = swap ? BinaryPrimitives.ReverseEndianness(v) : v;
            }
        }
    }

    /// <summary>Allocating convenience overload of <see cref="FromBgra32(ReadOnlySpan{byte}, int, int, Span{byte}, Rgb565ByteOrder, int)"/>.</summary>
    public static byte[] FromBgra32(ReadOnlySpan<byte> bgra, int width, int height, Rgb565ByteOrder order, int rotationDegrees = 0)
    {
        var result = new byte[FrameLength(width, height)];
        FromBgra32(bgra, width, height, result, order, rotationDegrees);
        return result;
    }

    /// <summary>
    /// Decodes an RGB565 image (<paramref name="width"/>×<paramref name="height"/> as stored) to opaque BGRA32,
    /// optionally rotating the decoded image clockwise.
    /// </summary>
    public static void ToBgra32(ReadOnlySpan<byte> rgb565, int width, int height, Span<byte> destination,
        Rgb565ByteOrder order, int rotationDegrees = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var pixels = checked(width * height);
        if (rgb565.Length < pixels * 2) throw new ArgumentException("Source is smaller than width*height*2.", nameof(rgb565));
        if (destination.Length < pixels * 4) throw new ArgumentException("Destination is smaller than width*height*4.", nameof(destination));

        var rotation = PixelRotation.Normalize(rotationDegrees);
        var dst = MemoryMarshal.Cast<byte, uint>(destination[..(pixels * 4)]);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 2;
                var value = order == Rgb565ByteOrder.BigEndian
                    ? BinaryPrimitives.ReadUInt16BigEndian(rgb565[offset..])
                    : BinaryPrimitives.ReadUInt16LittleEndian(rgb565[offset..]);
                var (r, g, b) = Unpack(value);
                // BGRA32 in memory is B,G,R,A, i.e. 0xAARRGGBB as a little-endian uint.
                var pixel = 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b;
                dst[PixelRotation.DestinationIndex(x, y, width, height, rotation)] =
                    BitConverter.IsLittleEndian ? pixel : BinaryPrimitives.ReverseEndianness(pixel);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort PackBgra(uint bgraLittleEndian)
    {
        // As a little-endian uint a BGRA32 pixel reads 0xAARRGGBB.
        var v = BitConverter.IsLittleEndian ? bgraLittleEndian : BinaryPrimitives.ReverseEndianness(bgraLittleEndian);
        return (ushort)(((v >> 8) & 0xF800) | ((v >> 5) & 0x07E0) | ((v >> 3) & 0x001F));
    }

    private static void ConvertLinear(ReadOnlySpan<uint> src, Span<ushort> dst, bool swap)
    {
        var i = 0;
        if (Vector256.IsHardwareAccelerated && BitConverter.IsLittleEndian && src.Length >= 16)
        {
            ref var s = ref MemoryMarshal.GetReference(src);
            ref var d = ref MemoryMarshal.GetReference(dst);
            var maskR = Vector256.Create(0xF800u);
            var maskG = Vector256.Create(0x07E0u);
            var maskB = Vector256.Create(0x001Fu);
            for (; i <= src.Length - 16; i += 16)
            {
                var a = Vector256.LoadUnsafe(ref s, (nuint)i);
                var b = Vector256.LoadUnsafe(ref s, (nuint)(i + 8));
                var pa = (Vector256.ShiftRightLogical(a, 8) & maskR) | (Vector256.ShiftRightLogical(a, 5) & maskG) | (Vector256.ShiftRightLogical(a, 3) & maskB);
                var pb = (Vector256.ShiftRightLogical(b, 8) & maskR) | (Vector256.ShiftRightLogical(b, 5) & maskG) | (Vector256.ShiftRightLogical(b, 3) & maskB);
                var packed = Vector256.Narrow(pa, pb);
                if (swap) packed = Vector256.ShiftLeft(packed, 8) | Vector256.ShiftRightLogical(packed, 8);
                packed.StoreUnsafe(ref d, (nuint)i);
            }
        }

        for (; i < src.Length; i++)
        {
            var v = PackBgra(src[i]);
            dst[i] = swap ? BinaryPrimitives.ReverseEndianness(v) : v;
        }
    }
}
