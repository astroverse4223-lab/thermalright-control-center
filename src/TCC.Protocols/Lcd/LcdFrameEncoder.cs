using System.Buffers;

namespace TCC.Protocols.Lcd;

/// <summary>Turns a logical BGRA32 canvas into the payload bytes a panel expects (RGB565 or JPEG). Pure.</summary>
public static class LcdFrameEncoder
{
    /// <summary>
    /// The largest JPEG the original software ever sends is 449,999 bytes: its encoder discards anything of 450,000
    /// bytes or more, and panels have been observed to silently ignore larger frames.
    /// </summary>
    public const int MaxJpegBytesExclusive = 450_000;

    /// <summary>Validates that a submitted frame matches the panel's logical canvas.</summary>
    public static void ValidateCanvas(LcdPanelProfile profile, int bgraLength, int width, int height)
    {
        if (width != profile.Width || height != profile.Height)
            throw new ArgumentException(
                $"Frame is {width}x{height} but the panel expects {profile.Width}x{profile.Height}; frames are not scaled.");
        var needed = checked(width * height * 4);
        if (bgraLength < needed)
            throw new ArgumentException($"Frame buffer holds {bgraLength} bytes; {width}x{height} BGRA32 needs {needed}.");
    }

    /// <summary>
    /// Writes the RGB565 payload (<see cref="LcdPanelProfile.Rgb565FrameBytes"/> bytes) for a logical canvas, applying
    /// the profile's wire rotation when <paramref name="applyWireRotation"/> is set.
    /// </summary>
    public static void EncodeRgb565(LcdPanelProfile profile, ReadOnlySpan<byte> bgra, Span<byte> destination, bool applyWireRotation = true)
    {
        if (profile.IsJpeg) throw new InvalidOperationException("This panel takes JPEG frames, not RGB565.");
        Rgb565.FromBgra32(bgra, profile.Width, profile.Height, destination, profile.ByteOrder,
            applyWireRotation ? profile.WireRotation : 0);
    }

    /// <summary>Encodes a logical canvas as the panel's JPEG payload, applying the wire rotation first.</summary>
    /// <exception cref="InvalidDataException">The encoder produced something that is not an acceptable JPEG.</exception>
    public static byte[] EncodeJpeg(LcdPanelProfile profile, ReadOnlySpan<byte> bgra, ILcdJpegEncoder encoder,
        int maxBytesExclusive = MaxJpegBytesExclusive, bool applyWireRotation = true)
    {
        if (!profile.IsJpeg) throw new InvalidOperationException("This panel takes RGB565 frames, not JPEG.");
        ArgumentNullException.ThrowIfNull(encoder);
        var rotation = applyWireRotation ? PixelRotation.Normalize(profile.WireRotation) : 0;
        byte[] jpeg;
        if (rotation == 0)
        {
            jpeg = encoder.Encode(bgra, profile.Width, profile.Height, maxBytesExclusive);
        }
        else
        {
            var length = checked(profile.Width * profile.Height * 4);
            var rotated = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                PixelRotation.RotateBgra32(bgra, profile.Width, profile.Height, rotated, rotation);
                var (w, h) = PixelRotation.RotatedSize(profile.Width, profile.Height, rotation);
                jpeg = encoder.Encode(rotated.AsSpan(0, length), w, h, maxBytesExclusive);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rotated);
            }
        }

        if (!JpegInfo.HasSignature(jpeg))
            throw new InvalidDataException("The JPEG encoder returned data without a JPEG signature (FF D8).");
        if (jpeg.Length >= maxBytesExclusive)
            throw new InvalidDataException(
                $"The encoded JPEG is {jpeg.Length} bytes; panels ignore frames of {maxBytesExclusive} bytes or more.");
        return jpeg;
    }
}
