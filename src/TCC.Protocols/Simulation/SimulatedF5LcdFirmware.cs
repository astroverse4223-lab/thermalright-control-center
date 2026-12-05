using System.Buffers.Binary;
using TCC.Protocols.Lcd;

namespace TCC.Protocols.Simulation;

/// <summary>
/// Simulated F5 LCD firmware (0416:5406, 0418:5303, 0418:5304) as documented: answers the 1040-byte handshake with its
/// identity byte, accepts fixed-size RGB565 frames behind a 16-byte header and acknowledges each with 16 bytes.
/// Used by tests and simulator mode; never touches hardware.
/// </summary>
public sealed class SimulatedF5LcdFirmware : SimulatedBulkLcdFirmwareBase
{
    private byte[]? _packet;
    private int _filled;

    /// <param name="identity">Reply byte 0: 0x36 (320×240), 0x65 or 0x66 (320×320).</param>
    /// <param name="second">Reply byte 1.</param>
    /// <param name="id">Four identifier bytes at reply offset 10.</param>
    public SimulatedF5LcdFirmware(byte identity = 0x65, byte second = 0, byte[]? id = null)
        : base(F5LcdProtocol.WriteEndpoint, F5LcdProtocol.ReadEndpoint)
    {
        if (id is not null && id.Length != 4) throw new ArgumentException("Identifier must be 4 bytes.", nameof(id));
        Identity = identity;
        Second = second;
        Id = id ?? [0x12, 0x34, 0x56, 0x78];
        Profile = F5LcdProtocol.TryResolvePanel(identity, out var profile, out _) ? profile : null;
    }

    public byte Identity { get; }
    public byte Second { get; }
    public byte[] Id { get; }
    public LcdPanelProfile? Profile { get; }

    /// <summary>When false, frames are taken but not acknowledged (to exercise the host's ACK timeout).</summary>
    public bool SendAcks { get; set; } = true;

    public byte[] BuildReply()
    {
        var r = new byte[F5LcdProtocol.ResponseSize];
        r[0] = Identity;
        r[1] = Second;
        Id.CopyTo(r, 10);
        return r;
    }

    protected override SimulatedLcdFrame? OnWrite(ReadOnlySpan<byte> data)
    {
        if (_packet is null)
        {
            if (data.Length < F5LcdProtocol.HeaderSize)
            {
                Error($"{data.Length}-byte write is shorter than the 16-byte header");
                return null;
            }
            var header = data[..F5LcdProtocol.HeaderSize];
            var length = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
            if (header[..8].SequenceEqual(F5LcdProtocol.CommandPrefix))
            {
                if (length != F5LcdProtocol.ResponseSize || !AllZero(header[8..12]))
                    Error($"handshake header is malformed ({Convert.ToHexString(header)})");
                _packet = new byte[F5LcdProtocol.HandshakeSize];
            }
            else if (header[..8].SequenceEqual(F5LcdProtocol.FramePrefix))
            {
                if (!AllZero(header[8..12])) Error("frame header bytes 8..11 are not zero");
                var expected = F5LcdProtocol.PayloadSize(Identity);
                if (length != expected)
                {
                    Error($"frame header declares {length} payload bytes; this panel takes exactly {expected}");
                    return null;
                }
                _packet = new byte[F5LcdProtocol.HeaderSize + expected];
            }
            else
            {
                Error($"unknown header {Convert.ToHexString(header)}");
                return null;
            }
            _filled = 0;
            if (data.Length != _packet.Length)
                Error($"a {_packet.Length}-byte packet arrived in pieces ({data.Length} bytes first); it is documented as one transfer");
        }

        var take = Math.Min(data.Length, _packet.Length - _filled);
        data[..take].CopyTo(_packet.AsSpan(_filled));
        _filled += take;
        if (take < data.Length) Error($"{data.Length - take} bytes written past the end of the packet");
        if (_filled < _packet.Length) return null;

        var packet = _packet;
        _packet = null;
        if (packet[1] == 0x00)
        {
            if (packet.Length != F5LcdProtocol.HandshakeSize) Error($"handshake is {packet.Length} bytes, not 1040");
            if (!AllZero(packet.AsSpan(F5LcdProtocol.HeaderSize))) Error("handshake padding is not zero");
            Reply(BuildReply(), isHandshake: true);
            return null;
        }

        if (Profile is null)
        {
            Error($"frame received, but identity 0x{Identity:X2} has no catalogued geometry");
            return null;
        }
        if (SendAcks) Reply(new byte[F5LcdProtocol.AckSize]);
        return new SimulatedLcdFrame(packet[F5LcdProtocol.HeaderSize..], Profile);
    }
}
