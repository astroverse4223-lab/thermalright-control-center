using TCC.Core.Transport;
using TCC.Protocols.Lcd;

namespace TCC.Protocols.Simulation;

/// <summary>
/// Simulated SCSI LCD firmware (87CD:70DB, 0402:3922) as documented: answers the 0xE100-byte poll with its identity
/// byte (optionally with the boot signature first, or with the timeout-but-delivered quirk), requires the init before
/// it shows frames, and checks every frame CDB's command word and chunk size. Used by tests and simulator mode; never
/// touches hardware.
/// </summary>
public sealed class SimulatedScsiLcdFirmware : IScsiTransport
{
    private readonly object _gate = new();
    private readonly List<string> _errors = [];
    private byte[]? _frame;
    private int _nextChunk;
    private bool _initialized;

    /// <param name="identity">Poll byte 0: '$' (240×240), '2'/'3' (320×240), 'd'/'e' (320×320).</param>
    public SimulatedScsiLcdFirmware(byte identity = (byte)'d')
    {
        Identity = identity;
        Profile = ScsiLcdProtocol.TryResolvePanel(identity, out var profile, out _) ? profile : null;
    }

    public byte Identity { get; }
    public LcdPanelProfile? Profile { get; }
    public bool IsOpen { get; private set; } = true;
    public bool IsSimulated => true;

    /// <summary>When true, every command throws <see cref="DeviceDisconnectedException"/> (unplug simulation).</summary>
    public bool Unplugged { get; set; }

    /// <summary>Number of polls still answered with the A1 A2 A3 A4 boot signature.</summary>
    public int BootingPolls { get; set; }

    /// <summary>Answer polls the way panels are documented to on Windows: OS timeout, SCSI status GOOD, data delivered.</summary>
    public bool PollAnswersWithTimeout { get; set; }

    /// <summary>When true, the init command fails (status CHECK CONDITION).</summary>
    public bool RejectInit { get; set; }

    public int PollsAnswered { get; private set; }
    public int CommandsReceived { get; private set; }
    public int FramesReceived { get; private set; }
    public bool Initialized => _initialized;

    /// <summary>Frames that arrived before the init: real panels acknowledge them but show nothing.</summary>
    public int FramesIgnoredWithoutInit { get; private set; }

    public SimulatedLcdFrame? LastFrame { get; private set; }

    public IReadOnlyList<string> ProtocolErrors
    {
        get { lock (_gate) return _errors.ToArray(); }
    }

    public event Action<SimulatedLcdFrame>? FrameReceived;

    /// <summary>Simulates a power cycle: the panel needs a new init.</summary>
    public void PowerCycle()
    {
        lock (_gate)
        {
            _initialized = false;
            _frame = null;
            _nextChunk = 0;
        }
    }

    public ScsiCommandResult ExecuteIn(ReadOnlySpan<byte> cdb, Span<byte> data, int timeoutMs)
    {
        ThrowIfUnavailable();
        data.Clear();
        lock (_gate)
        {
            CommandsReceived++;
            if (!ScsiLcdProtocol.TryParseCdb(cdb, out var command, out var length))
                return Reject($"malformed data-in CDB {Convert.ToHexString(cdb)}");
            if (command != ScsiLcdProtocol.PollCommand)
                return Reject($"unexpected data-in command 0x{command:X8}");
            if (length != ScsiLcdProtocol.PollSize || data.Length != length)
                return Reject($"poll asks for {length} bytes with a {data.Length}-byte buffer; documented size is 0xE100");

            data[0] = Identity;
            if (BootingPolls > 0)
            {
                BootingPolls--;
                ScsiLcdProtocol.BootSignature.CopyTo(data[4..]);
            }
            PollsAnswered++;
            return PollAnswersWithTimeout
                ? new ScsiCommandResult(ScsiCommandOutcome.TimedOut, 0, 0, 121)
                : ScsiCommandResult.Ok(length);
        }
    }

    public ScsiCommandResult ExecuteOut(ReadOnlySpan<byte> cdb, ReadOnlySpan<byte> data, int timeoutMs)
    {
        ThrowIfUnavailable();
        SimulatedLcdFrame? completed = null;
        ScsiCommandResult result;
        lock (_gate)
        {
            CommandsReceived++;
            if (!ScsiLcdProtocol.TryParseCdb(cdb, out var command, out var length))
                return Reject($"malformed data-out CDB {Convert.ToHexString(cdb)}");
            if (data.Length != length)
                return Reject($"CDB declares {length} bytes but {data.Length} were sent");

            if (command == ScsiLcdProtocol.InitCommand)
            {
                if (length != ScsiLcdProtocol.PollSize || data.ContainsAnyExcept((byte)0))
                    return Reject("init must carry 0xE100 zero bytes");
                if (RejectInit) return new ScsiCommandResult(ScsiCommandOutcome.DeviceError, 0x02, 0, 0);
                _initialized = true;
                _frame = null;
                _nextChunk = 0;
                return ScsiCommandResult.Ok(length);
            }

            result = HandleFrameChunk(command, data, out completed);
        }
        if (completed is not null) FrameReceived?.Invoke(completed);
        return result;
    }

    private ScsiCommandResult HandleFrameChunk(uint command, ReadOnlySpan<byte> data, out SimulatedLcdFrame? completed)
    {
        completed = null;
        if ((command & 0x00FFFFFF) != (ScsiLcdProtocol.FrameCommandBase & 0x00FFFFFF))
            return Reject($"unknown command 0x{command:X8}");
        if (Profile is null) return Reject($"frame received, but identity 0x{Identity:X2} has no catalogued geometry");

        var chunks = ScsiLcdProtocol.GetFrameChunks(Profile.Width, Profile.Height);
        var index = (int)(command >> 24);
        if (index != _nextChunk)
        {
            var expected = _nextChunk;
            _frame = null;
            _nextChunk = 0;
            return Reject($"frame chunk {index} arrived; expected chunk {expected}");
        }
        if (index >= chunks.Count) return Reject($"frame chunk {index} is beyond the panel's {chunks.Count} chunks");
        var chunk = chunks[index];
        if (data.Length != chunk.Size)
        {
            _frame = null;
            _nextChunk = 0;
            return Reject($"frame chunk {index} is {data.Length} bytes; documented size is {chunk.Size}");
        }

        _frame ??= new byte[Profile.Rgb565FrameBytes];
        data.CopyTo(_frame.AsSpan(chunk.Offset));
        _nextChunk++;
        if (_nextChunk < chunks.Count) return ScsiCommandResult.Ok(data.Length);

        var payload = _frame;
        _frame = null;
        _nextChunk = 0;
        if (!_initialized)
        {
            FramesIgnoredWithoutInit++;
            _errors.Add("frame sent before the init command (a real panel acknowledges it but shows nothing)");
            return ScsiCommandResult.Ok(data.Length);
        }
        completed = new SimulatedLcdFrame(payload, Profile);
        LastFrame = completed;
        FramesReceived++;
        return ScsiCommandResult.Ok(data.Length);
    }

    private ScsiCommandResult Reject(string message)
    {
        _errors.Add(message);
        return new ScsiCommandResult(ScsiCommandOutcome.DeviceError, 0x02, 0, 0);
    }

    public void ClearErrors()
    {
        lock (_gate) _errors.Clear();
    }

    private void ThrowIfUnavailable()
    {
        if (Unplugged) throw new DeviceDisconnectedException("Simulated device unplugged");
        ObjectDisposedException.ThrowIf(!IsOpen, this);
    }

    /// <summary>Closing the handle does not reset the firmware, matching real hardware.</summary>
    public void Dispose() => IsOpen = false;

    public SimulatedScsiLcdFirmware Reopen()
    {
        IsOpen = true;
        return this;
    }
}
