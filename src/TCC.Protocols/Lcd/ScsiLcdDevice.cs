using Microsoft.Extensions.Logging;
using TCC.Core.Devices;
using TCC.Core.Transport;

namespace TCC.Protocols.Lcd;

/// <summary>
/// Driver for Thermalright USB mass-storage LCDs (87CD:70DB, 0402:3922) over SCSI pass-through.
/// Connect = poll (with boot retries) → settle → init; frames are RGB565 in up to four CDB-sized chunks.
/// Implemented from documentation only; not verified on hardware.
/// </summary>
public sealed class ScsiLcdDevice(DeviceIdentity identity, Func<IScsiTransport> openTransport, LcdDeviceOptions? options = null,
    ILogger? logger = null) : LcdDeviceBase<IScsiTransport>(identity, openTransport, options, logger, TimeSpan.Zero)
{
    protected override string ProtocolName => "SCSI";

    protected override LcdHandshakeInfo PerformHandshake(IScsiTransport transport, CancellationToken ct)
    {
        var timeout = Options.HandshakeTimeoutMs ?? ScsiLcdProtocol.HandshakeTimeoutMs;
        var pollCdb = ScsiLcdProtocol.BuildPollCdb();
        var poll = new byte[ScsiLcdProtocol.PollSize];
        var usable = false;
        ScsiCommandResult result = default;

        for (var attempt = 1; attempt <= ScsiLcdProtocol.MaxBootPolls; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            result = transport.ExecuteIn(pollCdb, poll, timeout);
            usable = ScsiLcdProtocol.IsPollDataUsable(result, poll);
            if (!usable || !ScsiLcdProtocol.IsBooting(poll)) break;
            Log.LogInformation("SCSI panel {Key} is still booting (poll {Attempt}/{Max}); waiting", Identity.Key, attempt,
                ScsiLcdProtocol.MaxBootPolls);
            if (attempt == ScsiLcdProtocol.MaxBootPolls)
                throw new LcdHandshakeException("The SCSI panel was still booting after the documented number of polls.");
            Delay(ScsiLcdProtocol.BootWait, ct);
        }

        if (!usable)
            throw new LcdHandshakeException($"The SCSI panel did not answer its poll ({result}). The panel will not be driven.");

        if (!ScsiLcdProtocol.TryResolvePanel(poll[0], out var profile, out var error))
            throw new LcdHandshakeException(error!);

        Delay(ScsiLcdProtocol.PostPollSettle, ct);

        var init = transport.ExecuteOut(ScsiLcdProtocol.BuildInitCdb(), new byte[ScsiLcdProtocol.PollSize], timeout);
        if (!init.Succeeded)
            throw new LcdHandshakeException(
                $"The SCSI panel did not take its init command ({init}); a panel that misses it shows no frames.");

        Delay(ScsiLcdProtocol.PostInitDelay, ct);
        return new LcdHandshakeInfo(profile!, null, LcdHandshakeInfo.Head(poll));
    }

    protected override void WriteFrame(IScsiTransport transport, LcdPanelProfile profile, ReadOnlySpan<byte> payload, CancellationToken ct)
    {
        Span<byte> cdb = stackalloc byte[ScsiLcdProtocol.CdbLength];
        foreach (var chunk in ScsiLcdProtocol.GetFrameChunks(profile.Width, profile.Height))
        {
            ct.ThrowIfCancellationRequested();
            ScsiLcdProtocol.WriteCdb(cdb, chunk.Command, chunk.Size);
            var result = transport.ExecuteOut(cdb, payload.Slice(chunk.Offset, chunk.Size), ScsiLcdProtocol.FrameTimeoutMs);
            if (!result.Succeeded)
                throw new IOException($"SCSI frame chunk {chunk.Index} (command 0x{chunk.Command:X8}) failed: {result}");
        }
    }
}
