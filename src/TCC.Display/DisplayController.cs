using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using TCC.Core.Devices;

namespace TCC.Display;

/// <summary>Something that can draw a frame onto a logical-orientation canvas.</summary>
public interface IDisplayContent : IDisposable
{
    string Name { get; }

    /// <summary>
    /// How often the content changes: null = static (rendered once, then refreshed every few seconds as a keep-alive),
    /// <see cref="TimeSpan.Zero"/> = every frame (video, animation), otherwise the given interval (live sensor widgets).
    /// </summary>
    TimeSpan? RefreshInterval { get; }

    void Render(SKCanvas canvas, int width, int height, TimeSpan time, DisplayOptions options);
}

/// <summary>Shows an image, animation or video through <see cref="FrameComposer"/>.</summary>
public sealed class MediaContent(IFrameSource source, string name) : IDisplayContent
{
    public string Name { get; } = name;
    public IFrameSource Source { get; } = source;
    public TimeSpan? RefreshInterval => Source.Duration is not null ? TimeSpan.Zero : null;

    public void Render(SKCanvas canvas, int width, int height, TimeSpan time, DisplayOptions options)
    {
        var frame = Source.GetFrame(time);
        if (frame is null) { canvas.Clear(options.Background.ToSk()); return; }
        FrameComposer.DrawContent(canvas, frame, width, height, options);
    }

    public void Dispose() => Source.Dispose();
}

/// <summary>A rendered frame in logical orientation, for UI previews (tightly packed BGRA, premultiplied).</summary>
public sealed record PreviewFrame(byte[] Bgra, int Width, int Height, TimeSpan Time, double RenderMs);

/// <summary>
/// Drives one LCD: renders the current content at the configured frame rate, raises a preview of every frame
/// and — when a device is attached — converts it to the panel's native orientation and submits it.
/// The device's own queue drops stale frames, so a slow USB link never builds up latency.
/// Works without a device (preview-only), which is how LCD Studio edits themes when no panel is connected.
/// </summary>
public sealed class DisplayController : IAsyncDisposable
{
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private IDisplayContent? _content;
    private ILcdDevice? _device;
    private DisplayOptions _options = new();
    private int _nativeWidth, _nativeHeight;
    private TimeSpan _contentStart;
    private bool _dirty = true;
    private long _framesRendered, _framesSubmitted;

    public DisplayController(int nativeWidth, int nativeHeight, ILogger? log = null)
    {
        _log = log ?? NullLogger.Instance;
        SetPanelSize(nativeWidth, nativeHeight);
    }

    public event Action<PreviewFrame>? PreviewRendered;

    public int NativeWidth => _nativeWidth;
    public int NativeHeight => _nativeHeight;
    public (int Width, int Height) LogicalSize => FrameComposer.LogicalSize(_nativeWidth, _nativeHeight, _options.Rotation);
    public IDisplayContent? Content => _content;
    public ILcdDevice? Device => _device;
    public bool IsRunning => _loop is { IsCompleted: false };
    public bool Paused { get; set; }

    /// <summary>
    /// Maximum time between frames even for static content. Some panels (LY family) fall back to their logo after a
    /// few seconds without data and need a frame every ~150 ms.
    /// </summary>
    public TimeSpan KeepAliveInterval { get; set; } = TimeSpan.FromSeconds(2);
    public long FramesRendered => Interlocked.Read(ref _framesRendered);
    public long FramesSubmitted => Interlocked.Read(ref _framesSubmitted);

    public DisplayOptions Options
    {
        get { lock (_gate) return _options.Clone(); }
        set
        {
            var copy = value.Clone();
            copy.Normalize();
            lock (_gate) { _options = copy; _dirty = true; }
        }
    }

    public void SetPanelSize(int nativeWidth, int nativeHeight)
    {
        if (nativeWidth <= 0 || nativeHeight <= 0) throw new ArgumentOutOfRangeException(nameof(nativeWidth));
        lock (_gate) { _nativeWidth = nativeWidth; _nativeHeight = nativeHeight; _dirty = true; }
    }

    /// <summary>Attaches (or detaches with null) the physical panel. The panel size follows the device.</summary>
    public void AttachDevice(ILcdDevice? device)
    {
        lock (_gate)
        {
            _device = device;
            if (device is { Width: > 0, Height: > 0 })
            {
                _nativeWidth = device.Width;
                _nativeHeight = device.Height;
            }
            _dirty = true;
        }
    }

    /// <summary>Replaces the content; the previous content is disposed.</summary>
    public void SetContent(IDisplayContent? content)
    {
        IDisplayContent? old;
        lock (_gate)
        {
            old = _content;
            _content = content;
            _contentStart = _clock.Elapsed;
            _dirty = true;
        }
        if (!ReferenceEquals(old, content)) old?.Dispose();
    }

    /// <summary>Forces the next tick to render even for static content (e.g. after a widget edit).</summary>
    public void Invalidate() => _dirty = true;

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Factory.StartNew(() => RunAsync(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
    }

    public async Task StopAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync().ConfigureAwait(false);
        try { if (_loop is not null) await _loop.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { _log.LogWarning("Display loop did not stop within 3 s"); }
        _cts.Dispose();
        _cts = null;
        _loop = null;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var lastRender = TimeSpan.FromDays(-1);
        while (!ct.IsCancellationRequested)
        {
            DisplayOptions options;
            lock (_gate) options = _options;
            var interval = TimeSpan.FromSeconds(1.0 / Math.Max(1, options.FrameRate));
            var started = _clock.Elapsed;
            try
            {
                var refresh = _content?.RefreshInterval;
                var sinceLast = started - lastRender;
                // Static content is re-sent every 2 s so a panel that was power-cycled gets its image back.
                var due = _dirty || sinceLast >= KeepAliveInterval || (refresh is { } r && sinceLast >= r);
                if (!Paused && due)
                {
                    _dirty = false;
                    lastRender = started;
                    RenderOnce();
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Display frame failed");
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
            var wait = interval - (_clock.Elapsed - started);
            if (wait > TimeSpan.Zero)
            {
                try { await Task.Delay(wait, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>Renders the current content once (public for tests and the diagnostics tool).</summary>
    public PreviewFrame? RenderOnce()
    {
        IDisplayContent? content;
        ILcdDevice? device;
        DisplayOptions options;
        int nw, nh;
        TimeSpan start;
        lock (_gate)
        {
            content = _content;
            device = _device;
            options = _options;
            nw = _nativeWidth;
            nh = _nativeHeight;
            start = _contentStart;
        }

        var sw = Stopwatch.StartNew();
        var (lw, lh) = FrameComposer.LogicalSize(nw, nh, options.Rotation);
        var t = _clock.Elapsed - start;
        using var logical = new SKBitmap(new SKImageInfo(lw, lh, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(logical))
        {
            if (content is null) canvas.Clear(options.Background.ToSk());
            else content.Render(canvas, lw, lh, t, options);
        }

        if (device is { State: DeviceConnectionState.Connected })
        {
            using var native = FrameComposer.ToNative(logical, nw, nh, options);
            device.SubmitFrame(FrameComposer.ToBgraBytes(native), nw, nh);
            Interlocked.Increment(ref _framesSubmitted);
        }

        var preview = new PreviewFrame(FrameComposer.ToBgraBytes(logical), lw, lh, t, sw.Elapsed.TotalMilliseconds);
        Interlocked.Increment(ref _framesRendered);
        PreviewRendered?.Invoke(preview);
        return preview;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        SetContent(null);
    }
}
