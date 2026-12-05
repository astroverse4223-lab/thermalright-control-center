using System.Buffers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TCC.Core.Devices;
using TCC.Core.Transport;

namespace TCC.Protocols.Lcd;

/// <summary>The panel did not identify itself, or identified itself as something this implementation cannot drive.</summary>
public sealed class LcdHandshakeException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What a successful handshake established.</summary>
/// <param name="Profile">Resolved panel geometry and encoding.</param>
/// <param name="Serial">Device-reported identifier (hex), when the protocol carries one.</param>
/// <param name="ReplyHead">The first bytes of the raw handshake reply (at most 64), for diagnostics.</param>
public sealed record LcdHandshakeInfo(LcdPanelProfile Profile, string? Serial, byte[] ReplyHead)
{
    public const int ReplyHeadLength = 64;

    public static byte[] Head(ReadOnlySpan<byte> reply) => reply[..Math.Min(reply.Length, ReplyHeadLength)].ToArray();
}

/// <summary>Options shared by every LCD device implementation.</summary>
public sealed record LcdDeviceOptions
{
    /// <summary>Required for panels that take JPEG frames; connecting to such a panel without one fails.</summary>
    public ILcdJpegEncoder? JpegEncoder { get; init; }

    /// <summary>
    /// Apply the panel's documented wire rotation (<see cref="LcdPanelProfile.WireRotation"/>) while encoding.
    /// Disable only when the caller already submits frames in wire orientation.
    /// </summary>
    public bool ApplyWireRotation { get; init; } = true;

    /// <summary>
    /// Honor the documented settle delays and boot waits around handshakes. Tests and simulator mode may disable them;
    /// real hardware should keep them.
    /// </summary>
    public bool UseProtocolDelays { get; init; } = true;

    public int HandshakeAttempts { get; init; } = 3;

    /// <summary>Handshake reply timeout; null uses the family's documented value.</summary>
    public int? HandshakeTimeoutMs { get; init; }

    public int WriteTimeoutMs { get; init; } = 5000;

    /// <summary>How long to wait for a per-frame acknowledgement on families that send one (F5, LY).</summary>
    public int AckTimeoutMs { get; init; } = 1000;

    /// <summary>JPEG frames must be strictly smaller than this.</summary>
    public int MaxJpegBytes { get; init; } = LcdFrameEncoder.MaxJpegBytesExclusive;
}

/// <summary>
/// Shared lifecycle of every pixel-LCD driver: connect/handshake, frame submission and disconnect handling.
/// All transport access happens on the device's <see cref="DeviceCommandQueue"/> worker, so frames, handshakes and
/// diagnostics can never interleave on the wire. Nothing is sent before <see cref="ConnectAsync"/> is called.
/// </summary>
public abstract class LcdDeviceBase<TTransport> : ILcdDevice, IQueueStatisticsSource where TTransport : class, IDisposable
{
    private readonly Func<TTransport> _openTransport;
    private readonly DeviceCommandQueue _queue;
    private TTransport? _transport; // touched only on the queue worker
    private volatile LcdPanelProfile? _profile;
    private DeviceConnectionState _state = DeviceConnectionState.Disconnected;

    protected LcdDeviceBase(DeviceIdentity identity, Func<TTransport> openTransport, LcdDeviceOptions? options,
        ILogger? logger, TimeSpan minFrameGap)
    {
        Identity = identity;
        _openTransport = openTransport;
        Options = options ?? new LcdDeviceOptions();
        Log = logger ?? NullLogger.Instance;
        _queue = new DeviceCommandQueue(identity.Key, minFrameGap);
        _queue.FrameError += OnFrameError;
    }

    protected LcdDeviceOptions Options { get; }
    protected ILogger Log { get; }

    /// <summary>Short protocol name for messages, e.g. "SCSI".</summary>
    protected abstract string ProtocolName { get; }

    public DeviceIdentity Identity { get; private set; }
    public LcdPanelProfile? Profile => _profile;
    public LcdHandshakeInfo? LastHandshake { get; private set; }
    public int Width => _profile?.Width ?? 0;
    public int Height => _profile?.Height ?? 0;
    public string? LastError { get; private set; }
    public QueueStatistics Statistics => _queue.Statistics;
    public DeviceConnectionState State => _state;

    /// <summary>Brightness and rotation are host-side: the caller applies them to the canvas before submitting.</summary>
    public DeviceCapabilities Capabilities =>
        DeviceCapabilities.PixelDisplay | DeviceCapabilities.FrameStreaming | DeviceCapabilities.Brightness | DeviceCapabilities.Rotation;

    public event EventHandler<DeviceConnectionState>? StateChanged;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (_state == DeviceConnectionState.Connected) return;
        SetState(DeviceConnectionState.Connecting);
        try
        {
            var info = await _queue.EnqueueAsync("connect", token =>
            {
                _profile = null;
                CloseTransport();
                var transport = _openTransport();
                _transport = transport;
                var handshake = PerformHandshake(transport, token);
                if (handshake.Profile.IsJpeg && Options.JpegEncoder is null)
                    throw new LcdHandshakeException(
                        $"The {ProtocolName} panel ({handshake.Profile.Describe()}) takes JPEG frames, but no JPEG encoder is " +
                        "configured (LcdDeviceOptions.JpegEncoder). No frames will be sent.");
                _profile = handshake.Profile;
                return handshake;
            }, ct).ConfigureAwait(false);

            LastHandshake = info;
            Identity = Identity with { ModelCode = info.Profile.ModelCode, SerialNumber = Identity.SerialNumber ?? info.Serial };
            LastError = null;
            SetState(DeviceConnectionState.Connected);
            Log.LogInformation("Connected {Key} ({Protocol}): {Panel}, handshake {Head}", Identity.Key, ProtocolName,
                info.Profile.Describe(), Convert.ToHexString(info.ReplyHead));
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log.LogWarning(ex, "Connect failed for {Key} ({Protocol})", Identity.Key, ProtocolName);
            try
            {
                await _queue.EnqueueAsync("close-after-failure", _ => { _profile = null; CloseTransport(); }, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { }
            SetState(ex is DeviceDisconnectedException ? DeviceConnectionState.Disconnected : DeviceConnectionState.Faulted);
            throw;
        }
    }

    /// <summary>Runs the family's handshake on the queue worker. Throw <see cref="LcdHandshakeException"/> on failure.</summary>
    protected abstract LcdHandshakeInfo PerformHandshake(TTransport transport, CancellationToken ct);

    /// <summary>Writes one encoded payload (RGB565 or JPEG bytes, without protocol framing) on the queue worker.</summary>
    protected abstract void WriteFrame(TTransport transport, LcdPanelProfile profile, ReadOnlySpan<byte> payload, CancellationToken ct);

    /// <summary>
    /// Queues a BGRA32 frame of exactly <see cref="Width"/>×<see cref="Height"/>. Newest frame wins if the device is
    /// busy. Ignored while not connected.
    /// </summary>
    /// <exception cref="ArgumentException">The frame does not match the panel's canvas (frames are never scaled).</exception>
    public void SubmitFrame(ReadOnlyMemory<byte> bgra, int width, int height)
    {
        if (!TryCapture(bgra, width, height, out var job)) return;
        _queue.SubmitFrame(job.Run);
    }

    /// <summary>Sends a frame and waits until it was written (or superseded by a newer one).</summary>
    public Task SendFrameAsync(ReadOnlyMemory<byte> bgra, int width, int height, CancellationToken ct = default)
    {
        if (!TryCapture(bgra, width, height, out var job)) return Task.CompletedTask;
        return _queue.SubmitFrameAsync(job.Run).WaitAsync(ct);
    }

    private bool TryCapture(ReadOnlyMemory<byte> bgra, int width, int height, out FrameJob job)
    {
        job = null!;
        var profile = _profile;
        if (_state != DeviceConnectionState.Connected || profile is null) return false;
        LcdFrameEncoder.ValidateCanvas(profile, bgra.Length, width, height);
        // Copy now: the caller may reuse its buffer, and encoding happens on the worker (only for frames actually sent).
        var length = width * height * 4;
        var copy = ArrayPool<byte>.Shared.Rent(length);
        bgra.Span[..length].CopyTo(copy);
        job = new FrameJob(this, profile, copy, length);
        return true;
    }

    private sealed class FrameJob(LcdDeviceBase<TTransport> owner, LcdPanelProfile profile, byte[] bgra, int length)
    {
        public void Run(CancellationToken ct)
        {
            try
            {
                owner.EncodeAndWrite(profile, bgra.AsSpan(0, length), ct);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(bgra);
            }
        }
    }

    private void EncodeAndWrite(LcdPanelProfile profile, ReadOnlySpan<byte> bgra, CancellationToken ct)
    {
        // A reconnect may have changed the panel since this frame was captured: drop stale frames.
        if (!ReferenceEquals(profile, _profile)) return;
        var transport = _transport ?? throw new DeviceDisconnectedException("Device is not open");

        if (profile.IsJpeg)
        {
            var encoder = Options.JpegEncoder ?? throw new InvalidOperationException("No JPEG encoder configured.");
            var jpeg = LcdFrameEncoder.EncodeJpeg(profile, bgra, encoder, Options.MaxJpegBytes, Options.ApplyWireRotation);
            WriteFrame(transport, profile, jpeg, ct);
            return;
        }

        var size = profile.Rgb565FrameBytes;
        var buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            LcdFrameEncoder.EncodeRgb565(profile, bgra, buffer, Options.ApplyWireRotation);
            WriteFrame(transport, profile, buffer.AsSpan(0, size), ct);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void OnFrameError(Exception ex)
    {
        LastError = ex.Message;
        if (ex is DeviceDisconnectedException)
        {
            Log.LogWarning("Device {Key} disconnected: {Message}", Identity.Key, ex.Message);
            _profile = null;
            CloseTransport();
            SetState(DeviceConnectionState.Disconnected);
        }
        else
        {
            Log.LogWarning(ex, "Frame write failed for {Key}", Identity.Key);
            if (ex is TimeoutException) SetState(DeviceConnectionState.Faulted);
        }
    }

    /// <summary>Sleeps for a documented protocol delay unless delays are disabled.</summary>
    protected void Delay(TimeSpan delay, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Options.UseProtocolDelays || delay <= TimeSpan.Zero) return;
        ct.WaitHandle.WaitOne(delay);
        ct.ThrowIfCancellationRequested();
    }

    public async Task DisconnectAsync()
    {
        _queue.ClearPendingFrame();
        try
        {
            await _queue.EnqueueAsync("disconnect", _ => { _profile = null; CloseTransport(); }).ConfigureAwait(false);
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
        GC.SuppressFinalize(this);
    }
}

/// <summary>Base for the LCD families that speak raw USB bulk endpoints (HID type 2, F5, LY).</summary>
public abstract class BulkLcdDeviceBase(DeviceIdentity identity, Func<IBulkTransport> openTransport, LcdDeviceOptions? options,
    ILogger? logger, TimeSpan minFrameGap) : LcdDeviceBase<IBulkTransport>(identity, openTransport, options, logger, minFrameGap)
{
    /// <summary>Every USBLCDNEW sender sleeps 50 ms before its handshake write and 200 ms after it.</summary>
    public static readonly TimeSpan PreHandshakeDelay = TimeSpan.FromMilliseconds(50);
    public static readonly TimeSpan PostHandshakeDelay = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan HandshakeRetryDelay = TimeSpan.FromMilliseconds(500);

    protected abstract int DefaultHandshakeTimeoutMs { get; }

    /// <summary>
    /// Write → read handshake with retries. <paramref name="parse"/> returns null for a reply it does not accept;
    /// a write timeout or an unaccepted/missing reply counts as a failed attempt.
    /// </summary>
    protected T ExchangeHandshake<T>(IBulkTransport transport, byte[] request, byte writeEndpoint, byte readEndpoint,
        int readSize, Func<byte[], T?> parse, CancellationToken ct) where T : class
    {
        var attempts = Math.Max(1, Options.HandshakeAttempts);
        var timeout = Options.HandshakeTimeoutMs ?? DefaultHandshakeTimeoutMs;
        var problem = "no reply";
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            Delay(PreHandshakeDelay, ct);
            try
            {
                transport.Write(writeEndpoint, request, Options.WriteTimeoutMs);
                Delay(PostHandshakeDelay, ct);
                var buffer = new byte[readSize];
                var n = transport.Read(readEndpoint, buffer, timeout);
                if (n > 0)
                {
                    var reply = buffer.AsSpan(0, n).ToArray();
                    if (parse(reply) is { } accepted) return accepted;
                    problem = $"unrecognised {n}-byte reply starting {Convert.ToHexString(reply, 0, Math.Min(n, 16))}";
                }
                else
                {
                    problem = $"no reply within {timeout} ms";
                }
            }
            catch (TimeoutException ex)
            {
                problem = ex.Message;
            }
            Log.LogDebug("{Protocol} handshake attempt {Attempt}/{Attempts} for {Key} failed: {Problem}", ProtocolName, attempt,
                attempts, Identity.Key, problem);
            if (attempt < attempts) Delay(HandshakeRetryDelay, ct);
        }
        throw new LcdHandshakeException(
            $"The {ProtocolName} panel did not answer its handshake after {attempts} attempt(s): {problem}. " +
            "Make sure the original TRCC software is closed and the device is bound to the WinUSB driver.");
    }

    /// <summary>Writes <paramref name="data"/> in pieces of at most <paramref name="pieceSize"/> bytes (0 = one write).</summary>
    protected void WriteInPieces(IBulkTransport transport, byte endpoint, ReadOnlySpan<byte> data, int pieceSize)
    {
        if (pieceSize <= 0 || pieceSize >= data.Length)
        {
            transport.Write(endpoint, data, Options.WriteTimeoutMs);
            return;
        }
        for (var offset = 0; offset < data.Length; offset += pieceSize)
            transport.Write(endpoint, data.Slice(offset, Math.Min(pieceSize, data.Length - offset)), Options.WriteTimeoutMs);
    }
}
