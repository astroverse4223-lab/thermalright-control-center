using TCC.Core.Transport;
using TCC.Protocols.Lcd;

namespace TCC.Protocols.Simulation;

/// <summary>
/// Shared plumbing of simulated bulk-LCD firmware: endpoint checks, a reply queue, unplug simulation and protocol-error
/// bookkeeping. Firmware ignores malformed traffic (as real panels do) but records every violation in
/// <see cref="ProtocolErrors"/>, so tests can assert the host spoke the documented protocol exactly.
/// Never touches hardware.
/// </summary>
public abstract class SimulatedBulkLcdFirmwareBase : IBulkTransport
{
    private readonly Queue<byte[]> _replies = new();
    private readonly List<string> _errors = [];

    protected SimulatedBulkLcdFirmwareBase(byte writeEndpoint, byte readEndpoint)
    {
        WriteEndpoint = writeEndpoint;
        ReadEndpoint = readEndpoint;
    }

    protected object Gate { get; } = new();

    public byte WriteEndpoint { get; }
    public byte ReadEndpoint { get; }
    public bool IsOpen { get; private set; } = true;
    public bool IsSimulated => true;

    /// <summary>When true, every operation throws <see cref="DeviceDisconnectedException"/> (unplug simulation).</summary>
    public bool Unplugged { get; set; }

    /// <summary>When false, the firmware stays silent (no handshake replies, no acknowledgements).</summary>
    public bool Responsive { get; set; } = true;

    public int WritesReceived { get; private set; }
    public int FramesReceived { get; private set; }
    public int HandshakesAnswered { get; private set; }

    /// <summary>Every protocol violation seen so far (empty when the host followed the documented protocol).</summary>
    public IReadOnlyList<string> ProtocolErrors
    {
        get { lock (Gate) return _errors.ToArray(); }
    }

    /// <summary>Last complete frame.</summary>
    public SimulatedLcdFrame? LastFrame { get; private set; }

    /// <summary>Raised (on the writer's thread) for every complete frame.</summary>
    public event Action<SimulatedLcdFrame>? FrameReceived;

    public void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs)
    {
        ThrowIfUnavailable();
        SimulatedLcdFrame? completed = null;
        lock (Gate)
        {
            WritesReceived++;
            if (endpoint != WriteEndpoint)
            {
                Error($"write to endpoint 0x{endpoint:X2}; the protocol writes to 0x{WriteEndpoint:X2}");
                return;
            }
            completed = OnWrite(data);
            if (completed is not null)
            {
                FramesReceived++;
                LastFrame = completed;
            }
        }
        if (completed is not null) FrameReceived?.Invoke(completed);
    }

    public int Read(byte endpoint, Span<byte> buffer, int timeoutMs)
    {
        ThrowIfUnavailable();
        lock (Gate)
        {
            if (endpoint != ReadEndpoint)
            {
                Error($"read from endpoint 0x{endpoint:X2}; the protocol reads from 0x{ReadEndpoint:X2}");
                return 0;
            }
            if (_replies.Count == 0) return 0; // timeout
            var reply = _replies.Dequeue();
            var n = Math.Min(reply.Length, buffer.Length);
            reply.AsSpan(0, n).CopyTo(buffer);
            return n;
        }
    }

    /// <summary>Handles one write (called under <see cref="Gate"/>); returns a frame when one completed.</summary>
    protected abstract SimulatedLcdFrame? OnWrite(ReadOnlySpan<byte> data);

    /// <summary>Queues an IN transfer, unless the firmware is unresponsive.</summary>
    protected void Reply(byte[] data, bool isHandshake = false)
    {
        if (!Responsive) return;
        _replies.Enqueue(data);
        if (isHandshake) HandshakesAnswered++;
    }

    protected void Error(string message) => _errors.Add(message);

    /// <summary>Clears recorded protocol errors (e.g. after a test deliberately sent bad traffic).</summary>
    public void ClearErrors()
    {
        lock (Gate) _errors.Clear();
    }

    protected static bool AllZero(ReadOnlySpan<byte> data) => !data.ContainsAnyExcept((byte)0);

    protected static LcdPanelProfile Require(bool resolved, LcdPanelProfile? profile, string? error) =>
        resolved ? profile! : throw new ArgumentException($"The simulated panel is not driveable: {error}");

    private void ThrowIfUnavailable()
    {
        if (Unplugged) throw new DeviceDisconnectedException("Simulated device unplugged");
        ObjectDisposedException.ThrowIf(!IsOpen, this);
    }

    /// <summary>Closing the "handle" does not reset the firmware, matching real hardware.</summary>
    public void Dispose() => IsOpen = false;

    /// <summary>Re-opens the simulated handle (a new open of the same powered device).</summary>
    public SimulatedBulkLcdFirmwareBase Reopen()
    {
        IsOpen = true;
        return this;
    }
}
