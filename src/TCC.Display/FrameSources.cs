using SkiaSharp;

namespace TCC.Display;

/// <summary>Produces the image to show at a playback time. Implementations own the returned image.</summary>
public interface IFrameSource : IDisposable
{
    /// <summary>Total length for animated/video content; null for still images.</summary>
    TimeSpan? Duration { get; }

    int Width { get; }
    int Height { get; }

    /// <summary>The frame for playback time <paramref name="t"/>. The image stays valid until the next call or disposal.</summary>
    SKImage? GetFrame(TimeSpan t);
}

public static class FrameSourceFactory
{
    public static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];
    public static readonly string[] VideoExtensions = [".mp4", ".m4v", ".mov", ".avi", ".wmv", ".webm", ".mkv"];

    public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Opens an image (still or animated) or a video file.</summary>
    public static IFrameSource Open(string path, VideoOptions? videoOptions = null)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Media file not found", path);
        if (IsVideo(path)) return new MediaFoundationVideoSource(path, videoOptions ?? new VideoOptions());
        return AnimatedImageSource.TryOpen(path) ?? (IFrameSource)StillImageSource.Open(path);
    }
}

/// <summary>A single still image.</summary>
public sealed class StillImageSource : IFrameSource
{
    private readonly SKImage _image;

    public StillImageSource(SKImage image) => _image = image;

    public static StillImageSource Open(string path)
    {
        using var data = SKData.Create(path) ?? throw new InvalidDataException($"Cannot read '{path}'");
        var image = SKImage.FromEncodedData(data) ?? throw new InvalidDataException($"Unsupported image format: '{Path.GetFileName(path)}'");
        return new StillImageSource(image);
    }

    public TimeSpan? Duration => null;
    public int Width => _image.Width;
    public int Height => _image.Height;
    public SKImage GetFrame(TimeSpan t) => _image;
    public void Dispose() => _image.Dispose();
}

/// <summary>Animated GIF / WebP decoded with Skia's codec; frames are decoded once and cached.</summary>
public sealed class AnimatedImageSource : IFrameSource
{
    private readonly SKImage[] _frames;
    private readonly TimeSpan[] _ends;

    private AnimatedImageSource(SKImage[] frames, TimeSpan[] ends)
    {
        _frames = frames;
        _ends = ends;
    }

    public TimeSpan? Duration => _ends[^1];
    public int Width => _frames[0].Width;
    public int Height => _frames[0].Height;
    public int FrameCount => _frames.Length;

    /// <summary>Returns null when the file is not animated (caller falls back to a still image).</summary>
    public static AnimatedImageSource? TryOpen(string path, int maxFrames = 1500)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null || codec.FrameCount <= 1) return null;

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var count = Math.Min(codec.FrameCount, maxFrames);
        var frames = new SKImage[count];
        var ends = new TimeSpan[count];
        var frameInfos = codec.FrameInfo;
        var elapsed = TimeSpan.Zero;
        using var canvasBitmap = new SKBitmap(info);

        for (var i = 0; i < count; i++)
        {
            var fi = frameInfos[i];
            // Frames may depend on earlier frames; decode on top of the required frame's pixels.
            if (fi.RequiredFrame < 0) canvasBitmap.Erase(SKColors.Transparent);
            var options = new SKCodecOptions(i, fi.RequiredFrame);
            codec.GetPixels(info, canvasBitmap.GetPixels(), options);
            frames[i] = SKImage.FromBitmap(canvasBitmap.Copy());
            // Browsers treat very short delays as 100 ms; follow that convention.
            elapsed += TimeSpan.FromMilliseconds(fi.Duration <= 10 ? 100 : fi.Duration);
            ends[i] = elapsed;
        }
        return new AnimatedImageSource(frames, ends);
    }

    public SKImage GetFrame(TimeSpan t)
    {
        var total = _ends[^1];
        var pos = TimeSpan.FromTicks(t.Ticks % Math.Max(1, total.Ticks));
        var idx = Array.FindIndex(_ends, e => pos < e);
        return _frames[idx < 0 ? ^1 : idx];
    }

    public void Dispose()
    {
        foreach (var f in _frames) f.Dispose();
    }
}

/// <summary>A solid color (theme backgrounds, tests).</summary>
public sealed class SolidColorSource(int width, int height, SKColor color) : IFrameSource
{
    private readonly SKImage _image = CreateImage(width, height, color);

    public TimeSpan? Duration => null;
    public int Width => width;
    public int Height => height;
    public SKImage GetFrame(TimeSpan t) => _image;
    public void Dispose() => _image.Dispose();

    private static SKImage CreateImage(int w, int h, SKColor c)
    {
        using var surface = SKSurface.Create(new SKImageInfo(w, h));
        surface.Canvas.Clear(c);
        return surface.Snapshot();
    }
}
