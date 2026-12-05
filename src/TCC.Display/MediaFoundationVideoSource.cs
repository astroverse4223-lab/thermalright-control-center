using SkiaSharp;
using Vortice.MediaFoundation;

namespace TCC.Display;

public sealed class VideoOptions
{
    public TimeSpan TrimStart { get; set; } = TimeSpan.Zero;
    /// <summary>Null = play to the end.</summary>
    public TimeSpan? TrimEnd { get; set; }
    public bool Loop { get; set; } = true;
    /// <summary>Frames larger than this are downscaled while decoding to save memory (0 = no limit).</summary>
    public int MaxDecodeDimension { get; set; } = 1280;
}

/// <summary>
/// Video decoding through Windows Media Foundation (built into Windows, no external codecs bundled).
/// Supports whatever Media Foundation can decode: H.264/HEVC in MP4/MOV, WMV, many AVI files and — with the
/// "VP9 Video Extensions" from the Microsoft Store — WebM. Frames are decoded sequentially as playback advances.
/// </summary>
public sealed class MediaFoundationVideoSource : IFrameSource
{
    private static readonly Guid MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid MF_PD_DURATION = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
    private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    private static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00AA00389B71");
    private const uint MF_VERSION = 0x00020070;

    private static readonly object StartupGate = new();
    private static bool _started;

    private readonly IMFSourceReader _reader;
    private readonly VideoOptions _options;
    private readonly int _frameWidth, _frameHeight, _stride;
    private SKImage? _current;
    private long _currentTime = -1;     // 100-ns units, absolute media time of _current
    private long _loopBase;            // playback time at which the current loop started (100-ns)
    private bool _ended;

    public MediaFoundationVideoSource(string path, VideoOptions options)
    {
        _options = options;
        EnsureStarted();
        using var attrs = MediaFactory.MFCreateAttributes(1);
        attrs.Set(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1u);
        _reader = MediaFactory.MFCreateSourceReaderFromURL(path, attrs);

        using (var type = MediaFactory.MFCreateMediaType())
        {
            type.Set(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            type.Set(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
            _reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
        }

        using (var current = _reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
        {
            var size = current.GetUInt64(MF_MT_FRAME_SIZE);
            _frameWidth = (int)(size >> 32);
            _frameHeight = (int)(size & 0xFFFFFFFF);
            _stride = _frameWidth * 4;
            try
            {
                var s = (int)current.GetUInt32(MF_MT_DEFAULT_STRIDE);
                if (s != 0) _stride = s;
            }
            catch { /* attribute absent: tightly packed */ }
        }

        try
        {
            var v = _reader.GetPresentationAttribute(SourceReaderIndex.MediaSource, MF_PD_DURATION);
            if (v.Value is ulong d && d > 0) MediaDuration = TimeSpan.FromTicks((long)d);
        }
        catch { /* live / unknown duration */ }

        var scale = options.MaxDecodeDimension > 0 ? Math.Min(1.0, (double)options.MaxDecodeDimension / Math.Max(_frameWidth, _frameHeight)) : 1.0;
        Width = Math.Max(1, (int)(_frameWidth * scale));
        Height = Math.Max(1, (int)(_frameHeight * scale));
        Seek(options.TrimStart);
    }

    /// <summary>Full length of the media file.</summary>
    public TimeSpan? MediaDuration { get; }

    public TimeSpan? Duration => MediaDuration is { } d ? (_options.TrimEnd ?? d) - _options.TrimStart : null;
    public int Width { get; }
    public int Height { get; }

    private static void EnsureStarted()
    {
        lock (StartupGate)
        {
            if (_started) return;
            MediaFactory.MFStartup();
            _started = true;
        }
    }

    private void Seek(TimeSpan position)
    {
        _reader.SetCurrentPosition(position.Ticks);
        _currentTime = -1;
        _ended = false;
    }

    public SKImage? GetFrame(TimeSpan t)
    {
        var start = _options.TrimStart.Ticks;
        var end = _options.TrimEnd?.Ticks ?? long.MaxValue;
        var target = start + (t.Ticks - _loopBase);

        if (target < _currentTime)
        {
            // Playback clock went backwards (restart): seek.
            _loopBase = t.Ticks;
            Seek(_options.TrimStart);
            target = start;
        }

        // Advance until the decoded frame covers the target time.
        var guard = 0;
        while (!_ended && (_current is null || _currentTime < target) && guard++ < 240)
        {
            using var sample = _reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None,
                out _, out var flags, out var timestamp);
            if ((flags & SourceReaderFlag.EndOfStream) != 0 || timestamp > end)
            {
                _ended = true;
                break;
            }
            if (sample is null) continue;
            // Skip decode-to-image work for frames we will immediately pass (catching up).
            if (timestamp + 400_000 < target && _current is not null) { _currentTime = timestamp; continue; }
            ReplaceCurrent(sample, timestamp);
        }

        if (_ended && _options.Loop)
        {
            _loopBase = t.Ticks;
            Seek(_options.TrimStart);
        }
        return _current;
    }

    private unsafe void ReplaceCurrent(IMFSample sample, long timestamp)
    {
        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out var ptr, out _, out var length);
        try
        {
            var stride = Math.Abs(_stride);
            if (length < stride * _frameHeight) return;
            var info = new SKImageInfo(_frameWidth, _frameHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
            // Bottom-up buffers have a negative default stride.
            var origin = _stride < 0 ? ptr + stride * (_frameHeight - 1) : ptr;
            using var pixmap = new SKPixmap(info, origin, _stride);
            using var full = SKImage.FromPixelCopy(pixmap);
            SKImage next;
            if (Width != _frameWidth || Height != _frameHeight)
            {
                using var surface = SKSurface.Create(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                surface.Canvas.DrawImage(full, new SKRect(0, 0, Width, Height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                next = surface.Snapshot();
            }
            else
            {
                next = SKImage.FromPixelCopy(pixmap);
            }
            _current?.Dispose();
            _current = next;
            _currentTime = timestamp;
        }
        finally
        {
            buffer.Unlock();
        }
    }

    public void Dispose()
    {
        _current?.Dispose();
        _reader.Dispose();
    }
}
