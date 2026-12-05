using System.Buffers;
using Microsoft.Extensions.Logging;
using TCC.Core.Devices;
using TCC.Core.Transport;

namespace TCC.Protocols.Lcd;

/// <summary>
/// Driver for LY chunked-bulk LCDs (0416:5408 LY, 0416:5409 LY1). Frames (JPEG on almost every panel) are split into
/// 512-byte chunks with 16-byte headers. The firmware reverts to its logo a few seconds after the last frame, so the
/// caller should keep submitting frames at least every <see cref="KeepAliveInterval"/>.
/// Implemented from documentation only; not verified on hardware.
/// </summary>
public sealed class LyLcdDevice : BulkLcdDeviceBase
{
    public LyLcdDevice(DeviceIdentity identity, Func<IBulkTransport> openTransport, LcdDeviceOptions? options = null,
        ILogger? logger = null, LyVariant? variant = null)
        : base(RequireVariant(identity, variant), openTransport, options, logger, TimeSpan.Zero)
    {
        Variant = variant ?? LyLcdProtocol.VariantFor(identity.UsbId.Pid)!.Value;
    }

    /// <summary>Validates before the base constructor starts the command queue's worker thread.</summary>
    private static DeviceIdentity RequireVariant(DeviceIdentity identity, LyVariant? variant) =>
        variant is not null || LyLcdProtocol.VariantFor(identity.UsbId.Pid) is not null
            ? identity
            : throw new ArgumentException($"{identity.UsbId} is not an LY device; pass the variant explicitly.", nameof(variant));

    public LyVariant Variant { get; }
    public TimeSpan KeepAliveInterval => LyLcdProtocol.KeepAliveInterval;
    public LyHandshakeReply? Reply { get; private set; }

    /// <summary>Frames written whose acknowledgement did not arrive in time.</summary>
    public int MissedAcks { get; private set; }

    protected override string ProtocolName => Variant == LyVariant.Ly ? "LY" : "LY1";
    protected override int DefaultHandshakeTimeoutMs => LyLcdProtocol.DefaultHandshakeTimeoutMs;

    protected override LcdHandshakeInfo PerformHandshake(IBulkTransport transport, CancellationToken ct)
    {
        byte[]? raw = null;
        var reply = ExchangeHandshake(transport, LyLcdProtocol.BuildHandshake(Variant), LyLcdProtocol.WriteEndpoint(Variant),
            LyLcdProtocol.ReadEndpoint, LyLcdProtocol.ResponseSize,
            bytes =>
            {
                var parsed = LyLcdProtocol.ParseHandshake(Variant, bytes);
                if (parsed is not { IsValid: true }) return null;
                raw = bytes;
                return parsed;
            }, ct);
        Reply = reply;

        if (!LyLcdProtocol.TryResolvePanel(reply, out var profile, out var error))
            throw new LcdHandshakeException(error!);
        return new LcdHandshakeInfo(profile!, reply.Id, LcdHandshakeInfo.Head(raw!));
    }

    protected override void WriteFrame(IBulkTransport transport, LcdPanelProfile profile, ReadOnlySpan<byte> payload, CancellationToken ct)
    {
        var length = LyLcdProtocol.TransferLength(Variant, payload.Length);
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            LyLcdProtocol.WriteChunks(buffer, Variant, payload);
            var endpoint = LyLcdProtocol.WriteEndpoint(Variant);
            var position = 0;
            foreach (var size in LyLcdProtocol.WriteSizes(Variant, length))
            {
                ct.ThrowIfCancellationRequested();
                transport.Write(endpoint, buffer.AsSpan(position, size), Options.WriteTimeoutMs);
                position += size;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        Span<byte> ack = stackalloc byte[LyLcdProtocol.ResponseSize];
        if (transport.Read(LyLcdProtocol.ReadEndpoint, ack, Options.AckTimeoutMs) == 0)
        {
            MissedAcks++;
            throw new IOException($"The {ProtocolName} panel did not acknowledge the frame within {Options.AckTimeoutMs} ms.");
        }
    }
}
