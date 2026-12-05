using System.Buffers;
using Microsoft.Extensions.Logging;
using TCC.Core.Devices;
using TCC.Core.Transport;

namespace TCC.Protocols.Lcd;

/// <summary>
/// Driver for HID type 2 ("H") LCDs (0416:5302): DA/DB/DC/DD handshake, 20-byte frame header, 512-aligned frames.
/// Geometry and encoding come from the PM/SUB bytes of the reply. Implemented from documentation only; not verified on
/// hardware.
/// </summary>
public sealed class HidType2LcdDevice : BulkLcdDeviceBase
{
    /// <summary>
    /// Bytes per bulk write of a frame packet. 0 (default) writes the whole 512-aligned packet as one transfer, as the
    /// original USBLCDNEW does; 512 reproduces the reference Linux driver, which writes 512-byte pieces.
    /// </summary>
    public int WriteChunkSize { get; init; }

    public HidType2LcdDevice(DeviceIdentity identity, Func<IBulkTransport> openTransport, LcdDeviceOptions? options = null,
        ILogger? logger = null)
        : base(identity, openTransport, options, logger, HidType2LcdProtocol.MinFrameGap)
    {
    }

    protected override string ProtocolName => "HID type 2";
    protected override int DefaultHandshakeTimeoutMs => HidType2LcdProtocol.DefaultHandshakeTimeoutMs;

    public HidType2HandshakeReply? Reply { get; private set; }

    protected override LcdHandshakeInfo PerformHandshake(IBulkTransport transport, CancellationToken ct)
    {
        byte[]? raw = null;
        var reply = ExchangeHandshake(transport, HidType2LcdProtocol.BuildHandshake(), HidType2LcdProtocol.WriteEndpoint,
            HidType2LcdProtocol.ReadEndpoint, HidType2LcdProtocol.ResponseSize,
            bytes =>
            {
                var parsed = HidType2LcdProtocol.ParseHandshake(bytes);
                if (parsed is not { IsValid: true }) return null;
                raw = bytes;
                return parsed;
            }, ct);
        Reply = reply;

        if (!HidType2LcdProtocol.TryResolvePanel(reply, out var profile, out var error))
            throw new LcdHandshakeException(error!);
        return new LcdHandshakeInfo(profile!, reply.Serial, LcdHandshakeInfo.Head(raw!));
    }

    protected override void WriteFrame(IBulkTransport transport, LcdPanelProfile profile, ReadOnlySpan<byte> payload, CancellationToken ct)
    {
        var length = HidType2LcdProtocol.PacketLength(payload.Length);
        var packet = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            HidType2LcdProtocol.WriteFramePacket(packet, payload, profile.IsJpeg, profile.Width, profile.Height);
            WriteInPieces(transport, HidType2LcdProtocol.WriteEndpoint, packet.AsSpan(0, length), WriteChunkSize);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packet);
        }
    }
}
