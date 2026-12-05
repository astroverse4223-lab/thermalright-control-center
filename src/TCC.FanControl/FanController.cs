using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TCC.Core.Sensors;

namespace TCC.FanControl;

/// <summary>What TCC is doing with a channel right now (for the UI).</summary>
public sealed record FanChannelStatus(FanChannel Channel, FanWriteBlocker Blocker, bool UnderControl, double? TargetPercent, string Description);

/// <summary>
/// Applies fan curves to verified, user-enabled channels. Safety rules:
/// <list type="bullet">
/// <item>Nothing is written unless fan control is enabled globally AND per channel AND the channel passed verification.</item>
/// <item>If the curve's temperature becomes unavailable the channel is returned to BIOS control (never left at a low duty).</item>
/// <item>At the emergency temperature every controlled channel runs at 100 %.</item>
/// <item>On stop, suspend, unhandled exception and process exit every channel is returned to BIOS control.</item>
/// <item>A marker file records that control is active, so a hard kill is detected and reported at the next start.</item>
/// </list>
/// </summary>
public sealed class FanController : IAsyncDisposable
{
    private readonly IFanBackend _backend;
    private readonly IHardwareMonitor _monitor;
    private readonly ILogger _log;
    private readonly string? _markerFile;
    private readonly Dictionary<string, FanCurveEngine.State> _states = new();
    private readonly HashSet<string> _controlled = new();
    private readonly object _gate = new();
    private FanControlSettings _settings = new();
    private IReadOnlyList<FanChannelStatus> _status = [];
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private DateTime _lastTick = DateTime.UtcNow;

    public FanController(IFanBackend backend, IHardwareMonitor monitor, string? markerFile = null, ILogger<FanController>? log = null)
    {
        _backend = backend;
        _monitor = monitor;
        _markerFile = markerFile;
        _log = log ?? NullLogger<FanController>.Instance;
        PreviousSessionNotRestored = markerFile is not null && File.Exists(markerFile);
        AppDomain.CurrentDomain.ProcessExit += OnProcessEnding;
        AppDomain.CurrentDomain.UnhandledException += OnProcessEnding;
    }

    private void OnProcessEnding(object? sender, EventArgs e) => RestoreAll();

    /// <summary>True when the previous session controlled fans and did not restore them (crash / forced kill).</summary>
    public bool PreviousSessionNotRestored { get; private set; }

    public event Action<IReadOnlyList<FanChannelStatus>>? StatusChanged;

    public IReadOnlyList<FanChannelStatus> Status => _status;

    public FanControlSettings Settings
    {
        get { lock (_gate) return _settings.Clone(); }
        set { lock (_gate) _settings = value.Clone(); }
    }

    public FanWriteBlocker BlockerFor(FanChannel channel, FanControlSettings settings)
    {
        if (!channel.HasControlInterface) return FanWriteBlocker.NoControlInterface;
        if (channel.IsGpu) return FanWriteBlocker.GpuManagedByDriver;
        if (!_backend.IsElevated) return FanWriteBlocker.RequiresElevation;
        if (!settings.Enabled) return FanWriteBlocker.NotEnabledByUser;
        var ch = settings.Channels.FirstOrDefault(c => c.ChannelId == channel.Id);
        if (ch?.VerifiedAt is null) return FanWriteBlocker.NotVerified;
        return FanWriteBlocker.None;
    }

    public void Start()
    {
        if (_loop is { IsCompleted: false }) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                try { Tick(); }
                catch (Exception ex) { _log.LogError(ex, "Fan control tick failed; restoring BIOS control"); RestoreAll(); }
            } while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }, ct);
    }

    public async Task StopAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            try { if (_loop is not null) await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
            _cts.Dispose();
            _cts = null;
        }
        RestoreAll();
    }

    /// <summary>One control iteration (public for tests).</summary>
    public void Tick()
    {
        IReadOnlyList<FanChannelStatus> status;
        lock (_gate) status = TickLocked();
        StatusChanged?.Invoke(status);
    }

    private IReadOnlyList<FanChannelStatus> TickLocked()
    {
        var now = DateTime.UtcNow;
        var elapsed = now - _lastTick;
        _lastTick = now;
        var settings = _settings;
        var snapshot = _monitor.Current;
        var channels = _backend.GetChannels();
        var status = new List<FanChannelStatus>(channels.Count);

        foreach (var channel in channels)
        {
            var blocker = BlockerFor(channel, settings);
            var cfg = settings.Channels.FirstOrDefault(c => c.ChannelId == channel.Id);
            if (blocker != FanWriteBlocker.None || cfg is not { Controlled: true })
            {
                Release(channel.Id);
                status.Add(new FanChannelStatus(channel, blocker, false, null, Describe(blocker, channel)));
                continue;
            }

            var temperature = snapshot.Get(cfg.Curve.Source);
            if (temperature is not { } t)
            {
                Release(channel.Id);
                status.Add(new FanChannelStatus(channel, blocker, false, null,
                    $"Failsafe: {MetricCatalog.Get(cfg.Curve.Source).Name} is unavailable — BIOS control restored."));
                continue;
            }

            if (!_states.TryGetValue(channel.Id, out var state)) _states[channel.Id] = state = new FanCurveEngine.State { Output = channel.CurrentPercent };
            var target = FanCurveEngine.Next(cfg.Curve, t, state, cfg.MinimumPercent, channel.IsPump, settings.EmergencyTemperature, elapsed);
            _backend.SetPercent(channel.Id, target);
            if (_controlled.Add(channel.Id)) WriteMarker();
            var emergency = t >= settings.EmergencyTemperature;
            status.Add(new FanChannelStatus(channel, blocker, true, target,
                emergency ? $"EMERGENCY: {t:0}° ≥ {settings.EmergencyTemperature:0}° — 100 %" : $"{cfg.Curve.Name} curve: {t:0}° → {target:0} %"));
        }

        _status = status;
        return status;
    }

    private static string Describe(FanWriteBlocker blocker, FanChannel channel) => blocker switch
    {
        FanWriteBlocker.NoControlInterface => "Read-only: no control interface.",
        FanWriteBlocker.GpuManagedByDriver => "Read-only: GPU fans are managed by the graphics driver.",
        FanWriteBlocker.RequiresElevation => "Read-only: fan control needs administrator rights and the PawnIO driver.",
        FanWriteBlocker.NotEnabledByUser => "BIOS control (fan control is turned off in Settings).",
        FanWriteBlocker.NotVerified => "BIOS control — run the write test before enabling a curve.",
        _ => $"BIOS control ({channel.ControlMode}).",
    };

    private void Release(string channelId)
    {
        _states.Remove(channelId);
        if (!_controlled.Remove(channelId)) return;
        _backend.Restore(channelId);
        _log.LogInformation("Fan channel {Channel} returned to BIOS control", channelId);
        if (_controlled.Count == 0) DeleteMarker();
    }

    /// <summary>Returns every channel TCC has touched to BIOS control. Safe to call repeatedly from any thread.</summary>
    public void RestoreAll()
    {
        lock (_gate)
        {
            foreach (var id in _controlled)
            {
                try { _backend.Restore(id); } catch { /* keep restoring others */ }
            }
            _controlled.Clear();
            _states.Clear();
            DeleteMarker();
        }
    }

    public Task<FanVerificationResult> VerifyAsync(string channelId, CancellationToken ct = default) => _backend.VerifyAsync(channelId, ct);

    private void WriteMarker()
    {
        if (_markerFile is null) return;
        try { File.WriteAllText(_markerFile, DateTimeOffset.Now.ToString("O")); } catch { /* non-critical */ }
    }

    private void DeleteMarker()
    {
        if (_markerFile is null) return;
        try { File.Delete(_markerFile); } catch { /* non-critical */ }
        PreviousSessionNotRestored = false;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        AppDomain.CurrentDomain.ProcessExit -= OnProcessEnding;
        AppDomain.CurrentDomain.UnhandledException -= OnProcessEnding;
    }
}
