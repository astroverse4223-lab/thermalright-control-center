using System.Buffers.Binary;
using TCC.Core.Color;
using TCC.Core.Transport;
using TCC.Protocols.Led;

namespace TCC.Protocols.Simulation;

/// <summary>
/// Simulated HID LED controller firmware. Behaves like the real device as documented:
/// answers the handshake once per simulated power cycle, reassembles chunked LED packets, and validates framing.
/// Used by tests and by the application's simulator mode; it never touches hardware.
/// </summary>
public sealed class SimulatedLedFirmware : IHidTransport
{
    private readonly object _gate = new();
    private readonly Queue<byte[]> _input = new();
    private readonly List<byte> _assembling = [];
    private int _expectedTotal = -1;
    private bool _handshakeConsumed;

    public SimulatedLedFirmware(byte pm, byte sub = 0, byte[]? header = null)
    {
        Pm = pm;
        Sub = sub;
        Header = header ?? [0xDA, 0xDB, 0xDC, 0xDD];
    }

    /// <summary>Creates firmware that identifies as a product of the given layout family.</summary>
    public static SimulatedLedFirmware ForStyle(LedStyle style) => style switch
    {
        LedStyle.MagicQube => new SimulatedLedFirmware(208, 0, [0xDC, 0xDD, 0xAA, 0x01]),
        LedStyle.AX120 => new SimulatedLedFirmware(3),
        LedStyle.PA120 => new SimulatedLedFirmware(16),
        LedStyle.AK120 => new SimulatedLedFirmware(32),
        LedStyle.LF8 => new SimulatedLedFirmware(48),
        LedStyle.LF12 => new SimulatedLedFirmware(80),
        LedStyle.LF10 => new SimulatedLedFirmware(96),
        LedStyle.LC2 => new SimulatedLedFirmware(112),
        LedStyle.LC1 => new SimulatedLedFirmware(128),
        LedStyle.LF11 => new SimulatedLedFirmware(129),
        LedStyle.LF15 => new SimulatedLedFirmware(144),
        LedStyle.LF13 => new SimulatedLedFirmware(160),
        LedStyle.CZ1 => new SimulatedLedFirmware(208),
        _ => throw new ArgumentOutOfRangeException(nameof(style)),
    };

    public byte Pm { get; }
    public byte Sub { get; }
    public byte[] Header { get; }
    public int ReportSize => LedProtocol.ReportSize;
    public bool IsOpen { get; private set; } = true;
    public bool IsSimulated => true;

    /// <summary>When true, every operation throws <see cref="DeviceDisconnectedException"/> (unplug simulation).</summary>
    public bool Unplugged { get; set; }

    /// <summary>Respond to the handshake only once, like the real firmware.</summary>
    public bool OneShotHandshake { get; set; } = true;

    public int ReportsWritten { get; private set; }
    public int FramesReceived { get; private set; }
    public int FramingErrors { get; private set; }

    /// <summary>Last complete frame in WIRE order with the 0.4 scale still applied (what the LEDs show).</summary>
    public Rgb[]? LastWireFrame { get; private set; }

    public event Action<Rgb[]>? FrameReceived;

    /// <summary>Simulates a power cycle: the handshake becomes available again.</summary>
    public void PowerCycle()
    {
        lock (_gate)
        {
            _handshakeConsumed = false;
            _input.Clear();
            _assembling.Clear();
            _expectedTotal = -1;
        }
    }

    public void Write(ReadOnlySpan<byte> report, int timeoutMs)
    {
        ThrowIfUnavailable();
        if (report.Length != LedProtocol.ReportSize) { FramingErrors++; throw new IOException("Report size mismatch"); }
        Rgb[]? completed = null;
        lock (_gate)
        {
            ReportsWritten++;
            if (_expectedTotal < 0)
            {
                if (!report[..4].SequenceEqual(LedProtocol.Magic)) { FramingErrors++; return; }
                switch (report[12])
                {
                    case LedProtocol.CommandInit:
                        if (!_handshakeConsumed || !OneShotHandshake) _input.Enqueue(BuildReply());
                        _handshakeConsumed = true;
                        return;
                    case LedProtocol.CommandData:
                        var payload = BinaryPrimitives.ReadUInt16LittleEndian(report[16..]);
                        if (payload % 3 != 0) { FramingErrors++; return; }
                        _expectedTotal = LedProtocol.HeaderSize + payload;
                        break;
                    default:
                        FramingErrors++;
                        return;
                }
            }

            var take = Math.Min(report.Length, _expectedTotal - _assembling.Count);
            for (var i = 0; i < take; i++) _assembling.Add(report[i]);

            if (_assembling.Count >= _expectedTotal)
            {
                var body = _assembling.Skip(LedProtocol.HeaderSize).ToArray();
                completed = new Rgb[body.Length / 3];
                for (var i = 0; i < completed.Length; i++) completed[i] = new Rgb(body[i * 3], body[i * 3 + 1], body[i * 3 + 2]);
                LastWireFrame = completed;
                FramesReceived++;
                _assembling.Clear();
                _expectedTotal = -1;
            }
        }
        if (completed is not null) FrameReceived?.Invoke(completed);
    }

    public int Read(Span<byte> buffer, int timeoutMs)
    {
        ThrowIfUnavailable();
        lock (_gate)
        {
            if (_input.Count == 0) return 0; // timeout
            var reply = _input.Dequeue();
            var n = Math.Min(reply.Length, buffer.Length);
            reply.AsSpan(0, n).CopyTo(buffer);
            return n;
        }
    }

    public void FlushInput()
    {
        lock (_gate) _input.Clear();
    }

    private byte[] BuildReply()
    {
        var r = new byte[LedProtocol.ReportSize];
        Header.AsSpan(0, 4).CopyTo(r);
        r[4] = Sub;
        r[5] = Pm;
        r[12] = LedProtocol.CommandInit;
        return r;
    }

    private void ThrowIfUnavailable()
    {
        if (Unplugged) throw new DeviceDisconnectedException("Simulated device unplugged");
        ObjectDisposedException.ThrowIf(!IsOpen, this);
    }

    /// <summary>Closing the "handle" does not reset the firmware, matching real hardware.</summary>
    public void Dispose() => IsOpen = false;

    /// <summary>Re-opens the simulated handle (a new CreateFile on the same powered device).</summary>
    public SimulatedLedFirmware Reopen()
    {
        IsOpen = true;
        return this;
    }
}
