using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TCC.Core.Color;
using TCC.Core.Devices;
using TCC.Core.Sensors;
using TCC.Lighting.Segments;

namespace TCC.Lighting;

/// <summary>
/// Drives one LED device: renders frames from settings + live metrics at a fixed rate and hands them to the device
/// queue. Works without a device attached (preview / simulator) and survives device reconnection via <see cref="Device"/>.
/// </summary>
public sealed class LedController : IAsyncDisposable
{
    private readonly IHardwareMonitor _monitor;
    private readonly ILogger _log;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Func<double>? _clockSeconds;
    private readonly object _gate = new();
    private readonly MetricSmoother _smoother = new();
    private LedDeviceSettings _settings;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private int _page;
    private double _pageStartedAt;
    private Rgb[]? _lastSent;
    private double _lastSentAt = double.NegativeInfinity;
    private (Rgb[] Colors, double Until)? _override;

    /// <param name="clockSeconds">Time source in seconds, for deterministic tests; default is a monotonic stopwatch.</param>
    public LedController(SegmentLayout layout, IHardwareMonitor monitor, LedDeviceSettings settings, ILogger? logger = null,
        Func<double>? clockSeconds = null)
    {
        Layout = layout;
        _clockSeconds = clockSeconds;
        _monitor = monitor;
        _settings = settings.Clone();
        _settings.Normalize();
        _log = logger ?? NullLogger.Instance;
    }

    public SegmentLayout Layout { get; }

    /// <summary>The device frames are sent to; null = preview only. Swap freely (reconnection).</summary>
    public ILedDevice? Device { get; set; }

    public TimeSpan FrameInterval { get; set; } = TimeSpan.FromMilliseconds(50);

    /// <summary>Re-send an unchanged frame at least this often (protects against a controller that reset).</summary>
    public TimeSpan KeepAliveInterval { get; set; } = TimeSpan.FromSeconds(1);

    public bool Paused { get; set; }
    public LedFrame? LastFrame { get; private set; }
    public LedDeviceSettings Settings { get { lock (_gate) return _settings.Clone(); } }

    /// <summary>Raised on the render thread for every frame (≈20 Hz). Subscribers must be cheap.</summary>
    public event Action<LedFrame>? FrameRendered;

    public void UpdateSettings(LedDeviceSettings settings)
    {
        var copy = settings.Clone();
        copy.Normalize();
        lock (_gate) _settings = copy;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_loop is { IsCompleted: false }) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loop = Task.Factory.StartNew(() => Run(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    /// <summary>Shows fixed colors (all LEDs) for a while, e.g. to identify a device.</summary>
    public void ShowOverride(Rgb color, TimeSpan duration)
    {
        lock (_gate) _override = (Enumerable.Repeat(color, Layout.LedCount).ToArray(), Now + duration.TotalSeconds);
    }

    public void NextPage()
    {
        lock (_gate) { _page = NextEligiblePage(_settings, BuildInput(_settings)); _pageStartedAt = Now; }
    }

    private SegmentInput BuildInput(LedDeviceSettings s) =>
        SegmentInput.From(_smoother.Smooth(_monitor.Current, TimeSpan.FromSeconds(s.ReadingSmoothing)), s.Unit, CpuMetric(s.CpuTemperature)) with
    {
        Clock24h = s.Clock24h,
        WeekStartsSunday = s.WeekStartsSunday,
        MemoryRatio = s.MemoryRatio,
        ScrollText = Layout.TextCells > 0 ? s.ScrollText : "",
    };

    public static MetricId CpuMetric(CpuTemperatureReading reading) => reading switch
    {
        CpuTemperatureReading.Motherboard => MetricId.MotherboardCpuTemperature,
        CpuTemperatureReading.CoreAverage => MetricId.CpuCoreAverageTemperature,
        _ => MetricId.CpuTemperature,
    };

    private bool IsTextPage(int page) => page >= 0 && page < Layout.Pages.Count && Layout.Pages[page].Id == DisplayPage.TextPageId;

    /// <summary>How long a page stays: the text page lasts exactly one scroll pass, other pages <c>PageSeconds</c>.</summary>
    private double PageDuration(LedDeviceSettings s, SegmentInput input, int page) =>
        IsTextPage(page) ? SegmentText.Steps(input.ScrollText, Layout.TextCells) / s.ScrollSpeed : s.PageSeconds;

    private double Now => _clockSeconds?.Invoke() ?? _clock.Elapsed.TotalSeconds;

    private void Run(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(FrameInterval);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "LED render tick failed");
            }
            try
            {
                if (!timer.WaitForNextTickAsync(ct).AsTask().GetAwaiter().GetResult()) break;
            }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Renders and (if needed) submits one frame. Public for deterministic tests.</summary>
    public LedFrame Tick()
    {
        LedDeviceSettings s;
        lock (_gate) s = _settings;
        var now = Now;
        var input = BuildInput(s);
        if (Layout is Lc1Layout lc1) lc1.SubMode = s.SubMode;

        int page;
        var fixedPage = FixedPageIndex(s);
        lock (_gate)
        {
            if (fixedPage >= 0)
            {
                // One page chosen: stay on it, whatever its sensor reports. The text page starts its next pass.
                if (_page != fixedPage) { _page = fixedPage; _pageStartedAt = now; }
                else if (now - _pageStartedAt >= PageDuration(s, input, _page)) _pageStartedAt = now;
            }
            else if (!IsEligible(s, input, _page)) { _page = NextEligiblePage(s, input); _pageStartedAt = now; }
            else if (now - _pageStartedAt >= PageDuration(s, input, _page)) { _page = NextEligiblePage(s, input); _pageStartedAt = now; }
            page = _page;
            if (IsTextPage(page)) input = input with { ScrollStep = (int)Math.Floor((now - _pageStartedAt) * s.ScrollSpeed) };
        }

        var frame = EffectEngine.Render(Layout, s, input, now, page);
        lock (_gate)
        {
            if (_override is { } o)
            {
                if (now < o.Until) frame = frame with { Colors = o.Colors, Lit = Enumerable.Repeat(true, Layout.LedCount).ToArray() };
                else _override = null;
            }
        }

        LastFrame = frame;
        try { FrameRendered?.Invoke(frame); } catch (Exception ex) { _log.LogDebug(ex, "Frame subscriber threw"); }

        var device = Device;
        if (!Paused && device is { State: DeviceConnectionState.Connected })
        {
            var changed = _lastSent is null || !_lastSent.AsSpan().SequenceEqual(frame.Colors);
            if (changed || now - _lastSentAt >= KeepAliveInterval.TotalSeconds)
            {
                device.SubmitFrame(frame.Colors);
                _lastSent = frame.Colors;
                _lastSentAt = now;
            }
        }
        return frame;
    }

    /// <summary>Forces the next tick to re-send even if the frame is unchanged (after reconnect / resume).</summary>
    public void Invalidate()
    {
        _lastSent = null;
    }

    /// <summary>Index of the page the settings fix the digits on, or -1 to rotate (also for an id this layout lacks).</summary>
    private int FixedPageIndex(LedDeviceSettings s)
    {
        if (string.IsNullOrEmpty(s.FixedPage)) return -1;
        for (var i = 0; i < Layout.Pages.Count; i++)
            if (Layout.Pages[i].Id == s.FixedPage) return i;
        return -1;
    }

    private bool IsEligible(LedDeviceSettings s, SegmentInput input, int page)
    {
        if (page < 0 || page >= Layout.Pages.Count) return false;
        var p = Layout.Pages[page];
        if (s.EnabledPages.Count > 0 && !s.EnabledPages.Contains(p.Id)) return false;
        if (p.SkipWhenUnavailable && !p.IsAvailable(input)) return false;
        return !s.SkipUnavailablePages || p.IsAvailable(input) || !AnyAvailable(s, input);
    }

    private bool AnyAvailable(LedDeviceSettings s, SegmentInput input) =>
        Layout.Pages.Any(p => (s.EnabledPages.Count == 0 || s.EnabledPages.Contains(p.Id)) && p.IsAvailable(input));

    private int NextEligiblePage(LedDeviceSettings s, SegmentInput input)
    {
        var n = Layout.Pages.Count;
        for (var step = 1; step <= n; step++)
        {
            var candidate = (_page + step) % n;
            if (IsEligible(s, input, candidate)) return candidate;
        }
        return 0;
    }

    public async Task StopAsync()
    {
        Task? loop;
        lock (_gate) { _cts?.Cancel(); loop = _loop; }
        if (loop is not null)
        {
            try { await loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* shutting down */ }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts?.Dispose();
    }
}
