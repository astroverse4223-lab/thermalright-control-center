using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TCC.Core.Color;
using TCC.Core.Devices;
using TCC.Core.Transport;

namespace TCC.Protocols.Led;

public sealed class LedIdentificationException(string message) : Exception(message);

public sealed record HidLedDeviceOptions
{
    /// <summary>Used when the handshake is unavailable and nothing is cached (user-selected model).</summary>
    public LedModelInfo? ManualModel { get; init; }

    /// <summary>Use <see cref="ManualModel"/> even if the device answers (for mis-identified hardware).</summary>
    public bool ForceManualModel { get; init; }

    public int HandshakeAttempts { get; init; } = 3;
    public int HandshakeReadTimeoutMs { get; init; } = 1000;
    public int WriteTimeoutMs { get; init; } = 500;
}

/// <summary>
/// Driver for Thermalright HID LED / digital-display controllers (0416:8001). All transport access happens on the
/// device's <see cref="DeviceCommandQueue"/> worker, so effects, profile changes and diagnostics can never interleave
/// writes.
/// </summary>
public sealed class HidLedDevice : ILedDevice, IQueueStatisticsSource
{
    private readonly Func<IHidTransport> _openTransport;
    private readonly ILedProbeCache _cache;
    private readonly string _cacheKey;
    private readonly HidLedDeviceOptions _options;
    private readonly ILogger _log;
    private readonly DeviceCommandQueue _queue;
    private IHidTransport? _transport;
    private LedModelInfo? _model;
    private DeviceConnectionState _state = DeviceConnectionState.Disconnected;

    public HidLedDevice(DeviceIdentity identity, Func<IHidTransport> openTransport, ILedProbeCache cache, string cacheKey,
        HidLedDeviceOptions? options = null, ILogger? logger = null)
    {
        Identity = identity;
        _openTransport = openTransport;
        _cache = cache;
        _cacheKey = cacheKey;
        _options = options ?? new HidLedDeviceOptions();
        _log = logger ?? NullLogger.Instance;
        _queue = new DeviceCommandQueue(identity.Key, LedProtocol.MinFrameGap);
        _queue.FrameError += OnFrameError;
    }

    public DeviceIdentity Identity { get; private set; }
    public LedDeviceLayout? Layout { get; private set; }
    public LedModelInfo? Model => _model;
    public LedHandshakeReply? LastHandshake { get; private set; }
    public string? LastError { get; private set; }
    public QueueStatistics Statistics => _queue.Statistics;
    public DeviceConnectionState State => _state;

    public DeviceCapabilities Capabilities
    {
        get
        {
            var caps = DeviceCapabilities.RgbLeds | DeviceCapabilities.LedEffects | DeviceCapabilities.Brightness;
            if (_model is null) return caps;
            if (_model.Style != LedStyle.LF13) caps |= DeviceCapabilities.SegmentDisplay;
            if (_model.Spec.ZoneCount > 1) caps |= DeviceCapabilities.LedZones;
            return caps;
        }
    }

    public event EventHandler<DeviceConnectionState>? StateChanged;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (_state == DeviceConnectionState.Connected) return;
        SetState(DeviceConnectionState.Connecting);
        try
        {
            await _queue.EnqueueAsync("connect", token =>
            {
                CloseTransport();
                _transport = _openTransport();
                var (model, reply, fromCache) = Identify(_transport, token);
                _model = model;
                LastHandshake = reply;
                Layout = new LedDeviceLayout(model.ModelCode, model.DisplayName, (int)model.Style, model.StyleSub,
                    model.Spec.LedCount, model.Spec.ZoneCount, reply?.Pm ?? 0, reply?.Sub ?? 0, fromCache);
                Identity = Identity with { DisplayName = $"Thermalright {model.DisplayName}", ModelCode = model.ModelCode };
            }, ct).ConfigureAwait(false);
            LastError = null;
            SetState(DeviceConnectionState.Connected);
            _log.LogInformation("Connected {Key}: {Model} ({Leds} LEDs, {Zones} zones, source={Source})", Identity.Key,
                Layout!.DisplayName, Layout.LedCount, Layout.ZoneCount, Layout.FromCache ? "cache" : "handshake");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _log.LogWarning(ex, "Connect failed for {Key}", Identity.Key);
            await _queue.EnqueueAsync("close-after-failure", _ => CloseTransport(), CancellationToken.None).ConfigureAwait(false);
            SetState(ex is DeviceDisconnectedException ? DeviceConnectionState.Disconnected : DeviceConnectionState.Faulted);
            throw;
        }
    }

    /// <summary>Identification: live handshake, then the probe cache, then a user-selected model.</summary>
    private (LedModelInfo Model, LedHandshakeReply? Reply, bool FromCache) Identify(IHidTransport transport, CancellationToken ct)
    {
        if (_options is { ForceManualModel: true, ManualModel: { } forced })
        {
            _log.LogInformation("Using user-selected model {Model} for {Key} (forced)", forced.ModelCode, Identity.Key);
            return (forced, null, false);
        }

        var cached = _cache.Get(_cacheKey);
        LedHandshakeReply? reply = null;
        for (var attempt = 1; attempt <= _options.HandshakeAttempts && reply is null; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            reply = TryHandshake(transport, ct);
            if (reply is null)
            {
                _log.LogDebug("Handshake attempt {Attempt} for {Key}: no valid reply", attempt, Identity.Key);
                // If the device already identified itself this power cycle it will never answer: stop early when cached.
                if (cached is not null) break;
            }
        }

        if (reply is not null)
        {
            var model = LedModelRegistry.Resolve(reply.Header, reply.Pm)
                ?? throw new LedIdentificationException(
                    $"The controller reported an unknown model byte (PM=0x{reply.Pm:X2}, SUB=0x{reply.Sub:X2}). " +
                    "No LED data will be sent until a model is selected manually.");
            _cache.Put(_cacheKey, new LedProbeEntry(reply.Pm, reply.Sub, Convert.ToHexString(reply.Header), model.ModelCode,
                (int)model.Style, model.StyleSub, DateTimeOffset.Now));
            _log.LogInformation("Handshake {Key}: header={Header} PM=0x{Pm:X2} SUB=0x{Sub:X2} -> {Model}", Identity.Key,
                Convert.ToHexString(reply.Header), reply.Pm, reply.Sub, model.ModelCode);
            return (model, reply, false);
        }

        if (cached is not null)
        {
            var model = LedModelRegistry.ResolveModelCode(cached.ModelCode, (LedStyle)cached.Style) ?? LedModelRegistry.ResolvePm(cached.Pm);
            if (model is not null)
            {
                _log.LogInformation("Handshake unavailable for {Key}; using cached identity {Model} from {When}", Identity.Key,
                    model.ModelCode, cached.IdentifiedAt);
                return (model, new LedHandshakeReply(Convert.FromHexString(cached.HeaderHex), cached.Sub, cached.Pm, LedProtocol.CommandInit, true, []), true);
            }
        }

        if (_options.ManualModel is { } manual)
        {
            _log.LogInformation("Handshake unavailable for {Key}; using user-selected model {Model}", Identity.Key, manual.ModelCode);
            return (manual, null, false);
        }

        throw new LedIdentificationException(
            "The controller did not answer its identification handshake. The firmware answers only once per power cycle, so " +
            "another program (for example the original TRCC) may already have identified it. Fully power the PC off and on, " +
            "or select your cooler model manually in Device Manager.");
    }

    private LedHandshakeReply? TryHandshake(IHidTransport transport, CancellationToken ct)
    {
        transport.FlushInput();
        Thread.Sleep(LedProtocol.PreHandshakeDelay);
        transport.Write(LedProtocol.BuildHandshakeReport(), _options.WriteTimeoutMs);
        Thread.Sleep(LedProtocol.PostHandshakeDelay);

        var buffer = new byte[Math.Max(transport.ReportSize, LedProtocol.ReportSize)];
        var deadline = Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < _options.HandshakeReadTimeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = (int)(_options.HandshakeReadTimeoutMs - deadline.ElapsedMilliseconds);
            var n = transport.Read(buffer, Math.Max(remaining, 1));
            if (n == 0) return null;
            var reply = LedProtocol.ParseHandshake(buffer.AsSpan(0, n));
            if (reply is { LooksValid: true }) return reply;
            _log.LogDebug("Ignoring unrecognised report {Hex}", Convert.ToHexString(buffer, 0, Math.Min(n, 16)));
        }
        return null;
    }

    public void SubmitFrame(IReadOnlyList<Rgb> logicalColors)
    {
        if (!TryBuildPacket(logicalColors, out var packet)) return;
        _queue.SubmitFrame(_ => WritePacket(packet));
    }

    public Task SendFrameAsync(IReadOnlyList<Rgb> logicalColors, CancellationToken ct = default)
    {
        if (!TryBuildPacket(logicalColors, out var packet)) return Task.CompletedTask;
        return _queue.SubmitFrameAsync(_ => WritePacket(packet)).WaitAsync(ct);
    }

    private bool TryBuildPacket(IReadOnlyList<Rgb> logicalColors, out byte[] packet)
    {
        packet = [];
        if (_state != DeviceConnectionState.Connected || _model is null) return false;
        var wire = LedWireOrder.ToWire(logicalColors, _model.Style, _model.StyleSub);
        packet = LedProtocol.BuildDataPacket(wire);
        return true;
    }

    private void WritePacket(byte[] packet)
    {
        var transport = _transport ?? throw new DeviceDisconnectedException("Device is not open");
        foreach (var report in LedProtocol.ToReports(packet))
            transport.Write(report, _options.WriteTimeoutMs);
    }

    private void OnFrameError(Exception ex)
    {
        LastError = ex.Message;
        if (ex is DeviceDisconnectedException)
        {
            _log.LogWarning("Device {Key} disconnected: {Message}", Identity.Key, ex.Message);
            CloseTransport();
            SetState(DeviceConnectionState.Disconnected);
        }
        else
        {
            _log.LogWarning(ex, "Frame write failed for {Key}", Identity.Key);
            if (ex is TimeoutException) SetState(DeviceConnectionState.Faulted);
        }
    }

    public async Task DisconnectAsync()
    {
        _queue.ClearPendingFrame();
        try
        {
            await _queue.EnqueueAsync("disconnect", _ => CloseTransport()).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) { }
        SetState(DeviceConnectionState.Disconnected);
    }

    private void CloseTransport()
    {
        try { _transport?.Dispose(); } catch { /* best effort */ }
        _transport = null;
    }

    private void SetState(DeviceConnectionState state)
    {
        if (_state == state) return;
        _state = state;
        StateChanged?.Invoke(this, state);
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        await _queue.DisposeAsync().ConfigureAwait(false);
    }
}
