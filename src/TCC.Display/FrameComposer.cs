using System.Runtime.InteropServices;
using SkiaSharp;

namespace TCC.Display;

/// <summary>
/// Places content onto a panel. Two orientations are involved:
/// <list type="bullet">
/// <item><b>Logical</b> — what the user sees (width/height swapped for 90°/270° rotation).</item>
/// <item><b>Native</b> — the panel's own pixel order, which is what is transmitted.</item>
/// </list>
/// </summary>
public static class FrameComposer
{
    /// <summary>Logical canvas size for a native panel size and rotation.</summary>
    public static (int Width, int Height) LogicalSize(int nativeWidth, int nativeHeight, int rotation) =>
        rotation is 90 or 270 ? (nativeHeight, nativeWidth) : (nativeWidth, nativeHeight);

    /// <summary>Draws <paramref name="source"/> onto a logical-orientation canvas according to the fit options.</summary>
    public static void DrawContent(SKCanvas canvas, SKImage source, int width, int height, DisplayOptions o)
    {
        canvas.Clear(o.Background.ToSk());
        var dest = ComputeDestination(source.Width, source.Height, width, height, o);
        using var paint = new SKPaint();
        canvas.DrawImage(source, dest, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
    }

    /// <summary>Destination rectangle for a source image (pure; unit-tested).</summary>
    public static SKRect ComputeDestination(int srcW, int srcH, int dstW, int dstH, DisplayOptions o)
    {
        double sx = (double)dstW / srcW, sy = (double)dstH / srcH;
        double w, h;
        switch (o.Fit)
        {
            case FitMode.Stretch: w = dstW; h = dstH; break;
            case FitMode.Fit: { var s = Math.Min(sx, sy); w = srcW * s; h = srcH * s; break; }
            case FitMode.Center: w = srcW; h = srcH; break;
            default: { var s = Math.Max(sx, sy); w = srcW * s; h = srcH * s; break; }
        }
        w *= o.Zoom;
        h *= o.Zoom;
        var overflowX = (w - dstW) / 2;
        var overflowY = (h - dstH) / 2;
        var left = (dstW - w) / 2 - o.OffsetX * Math.Abs(overflowX);
        var top = (dstH - h) / 2 - o.OffsetY * Math.Abs(overflowY);
        return new SKRect((float)left, (float)top, (float)(left + w), (float)(top + h));
    }

    /// <summary>
    /// Converts a logical-orientation frame into native panel orientation and applies brightness.
    /// Returns a new bitmap of <paramref name="nativeWidth"/>×<paramref name="nativeHeight"/> (BGRA, premultiplied opaque).
    /// </summary>
    public static SKBitmap ToNative(SKBitmap logical, int nativeWidth, int nativeHeight, DisplayOptions o)
    {
        var native = new SKBitmap(new SKImageInfo(nativeWidth, nativeHeight, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(native);
        canvas.Clear(SKColors.Black);
        canvas.Translate(nativeWidth / 2f, nativeHeight / 2f);
        // Content rotated clockwise on screen must be rotated counter-clockwise into panel coordinates.
        canvas.RotateDegrees(-o.Rotation);
        canvas.Translate(-logical.Width / 2f, -logical.Height / 2f);
        using var paint = new SKPaint();
        if (o.Brightness < 100)
        {
            var f = o.Brightness / 100f;
            paint.ColorFilter = SKColorFilter.CreateColorMatrix(
            [
                f, 0, 0, 0, 0,
                0, f, 0, 0, 0,
                0, 0, f, 0, 0,
                0, 0, 0, 1, 0,
            ]);
        }
        using var img = SKImage.FromBitmap(logical);
        canvas.DrawImage(img, 0, 0, new SKSamplingOptions(SKFilterMode.Linear), paint);
        return native;
    }

    /// <summary>Copies a BGRA bitmap's pixels into a tightly packed byte array (width*height*4).</summary>
    public static byte[] ToBgraBytes(SKBitmap bitmap)
    {
        if (bitmap.ColorType != SKColorType.Bgra8888) throw new ArgumentException("Bitmap must be BGRA8888", nameof(bitmap));
        var bytes = new byte[bitmap.Width * bitmap.Height * 4];
        var rowBytes = bitmap.RowBytes;
        var src = bitmap.GetPixels();
        for (var y = 0; y < bitmap.Height; y++)
            Marshal.Copy(src + y * rowBytes, bytes, y * bitmap.Width * 4, bitmap.Width * 4);
        return bytes;
    }
}
