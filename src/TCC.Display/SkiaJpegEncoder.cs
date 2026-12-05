using System.Runtime.InteropServices;
using SkiaSharp;
using TCC.Protocols.Lcd;

namespace TCC.Display;

/// <summary>JPEG encoder for panels whose firmware takes JPEG frames. Lowers quality until the size limit is met.</summary>
public sealed class SkiaJpegEncoder : ILcdJpegEncoder
{
    private static readonly int[] Qualities = [90, 82, 74, 65, 55, 45, 35];

    public byte[] Encode(ReadOnlySpan<byte> bgra, int width, int height, int maxBytes)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        if (bgra.Length < info.BytesSize) throw new ArgumentException("Pixel buffer is smaller than the image.", nameof(bgra));
        var handle = GCHandle.Alloc(bgra.ToArray(), GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, handle.AddrOfPinnedObject(), info.RowBytes);
            foreach (var q in Qualities)
            {
                using var data = pixmap.Encode(SKEncodedImageFormat.Jpeg, q);
                if (data is not null && data.Size < maxBytes) return data.ToArray();
            }
        }
        finally
        {
            handle.Free();
        }
        throw new InvalidOperationException($"Frame could not be compressed below {maxBytes} bytes.");
    }
}
