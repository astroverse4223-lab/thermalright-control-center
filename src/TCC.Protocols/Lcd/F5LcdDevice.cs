using System.Buffers;
using Microsoft.Extensions.Logging;
using TCC.Core.Devices;
using TCC.Core.Transport;

namespace TCC.Protocols.Lcd;

/// <summary>
/// Driver for F5 LCDs (0416:5406, 0418:5303, 0418:5304): 1040-byte handshake, fixed-size RGB565 frames behind a
/// 16-byte header, 16-byte acknowledgement per frame. Implemented from documentation only; not verified on hardware.
/// </summary>
public sealed class F5LcdDevice(DeviceIdentity identity, Func<IBulkTransport> openTransport, LcdDeviceOptions? options = null,
    ILogger? logger = null) : BulkLcdDeviceBase(identity, openTransport, options, logger, TimeSpan.Zero)
{
    protected override string ProtocolName => "F5";
    protected override int DefaultHandshakeTimeoutMs => F5LcdProtocol.DefaultHandshakeTimeoutMs;

    public F5HandshakeReply? Reply { get; private set; }

    /// <summary>Frames written whose acknowledgement did not arrive in time.</summary>
    public int MissedAcks { get; private set; }

    protected override LcdHandshakeInfo PerformHandshake(IBulkTransport transport, CancellationToken ct)
    {
        byte[]? raw = null;
        var reply = ExchangeHandshake(transport, F5LcdProtocol.BuildHandshake(), F5LcdProtocol.WriteEndpoint,
            F5LcdProtocol.ReadEndpoint, F5LcdProtocol.ResponseSize,
            bytes =>
            {
                var parsed = F5LcdProtocol.ParseHandshake(bytes);
                if (parsed is null) return null;
                raw = bytes;
                return parsed;
            }, ct);
        Reply = reply;

        if (!F5LcdProtocol.TryResolvePanel(reply.Identity, out var profile, out var error))
            throw new LcdHandshakeException(error!);
        return new LcdHandshakeInfo(profile!, reply.Serial, LcdHandshakeInfo.Head(raw!));
    }

    protected override void WriteFrame(IBulkTransport transport, LcdPanelProfile profile, ReadOnlySpan<byte> payload, CancellationToken ct)
    {
        var length = F5LcdProtocol.HeaderSize + payload.Length;
        var packet = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            F5LcdProtocol.WriteFrameHeader(packet, payload.Length);
            payload.CopyTo(packet.AsSpan(F5LcdProtocol.HeaderSize));
            transport.Write(F5LcdProtocol.WriteEndpoint, packet.AsSpan(0, length), Options.WriteTimeoutMs);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packet);
        }

        Span<byte> ack = stackalloc byte[F5LcdProtocol.AckSize];
        if (transport.Read(F5LcdProtocol.ReadEndpoint, ack, Options.AckTimeoutMs) == 0)
        {
            MissedAcks++;
            throw new IOException($"The F5 panel did not acknowledge the frame within {Options.AckTimeoutMs} ms.");
        }
    }
}
