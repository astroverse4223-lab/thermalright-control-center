using System.Buffers.Binary;
using TCC.Protocols.Lcd;

namespace TCC.Protocols.Simulation;

/// <summary>
/// Simulated HID type 2 ("H") LCD firmware (0416:5302) as documented: answers the 512-byte DA/DB/DC/DD handshake with
/// its PM/SUB bytes, reassembles 512-aligned frame packets regardless of how the host splits its writes, and checks
/// every header field. Used by tests and simulator mode; never touches hardware.
/// </summary>
public sealed class SimulatedHidType2LcdFirmware : SimulatedBulkLcdFirmwareBase
{
    private readonly List<byte> _pending = [];
    private int _expected = -1;

    /// <param name="pm">PM byte the panel reports (selects its resolution, e.g. 32 → 320×320, 128 → 1280×480 JPEG).</param>
    /// <param name="sub">SUB byte.</param>
    /// <param name="serial">16 serial bytes reported at reply offset 20 (null = no serial, byte 16 ≠ 0x10).</param>
    public SimulatedHidType2LcdFirmware(byte pm, byte sub = 0, byte[]? serial = null)
        : base(HidType2LcdProtocol.WriteEndpoint, HidType2LcdProtocol.ReadEndpoint)
    {
        if (serial is not null && serial.Length != 16) throw new ArgumentException("Serial must be 16 bytes.", nameof(serial));
        Pm = pm;
        Sub = sub;
        Serial = serial;
        var reply = HidType2LcdProtocol.ParseHandshake(BuildReply());
        Profile = HidType2LcdProtocol.TryResolvePanel(reply!, out var profile, out _) ? profile : null;
    }

    public byte Pm { get; }
    public byte Sub { get; }
    public byte[]? Serial { get; }

    /// <summary>The panel this firmware emulates; null when its PM has no catalogued geometry.</summary>
    public LcdPanelProfile? Profile { get; }

    /// <summary>The last frame header received.</summary>
    public byte[]? LastHeader { get; private set; }

    public byte[] BuildReply()
    {
        var r = new byte[HidType2LcdProtocol.ResponseSize];
        HidType2LcdProtocol.Magic.CopyTo(r);
        r[4] = Sub;
        r[5] = Pm;
        r[12] = HidType2LcdProtocol.CommandDeviceInfo;
        if (Serial is not null)
        {
            r[16] = 0x10;
            Serial.CopyTo(r, 20);
        }
        return r;
    }

    protected override SimulatedLcdFrame? OnWrite(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || data.Length % HidType2LcdProtocol.Alignment != 0)
        {
            Error($"write of {data.Length} bytes is not a multiple of {HidType2LcdProtocol.Alignment}");
            return null;
        }
        foreach (var b in data) _pending.Add(b);

        SimulatedLcdFrame? frame = null;
        while (_pending.Count >= HidType2LcdProtocol.Alignment)
        {
            if (_expected < 0 && !BeginPacket()) return frame;
            if (_pending.Count < _expected) break;
            var packet = _pending.GetRange(0, _expected).ToArray();
            _pending.RemoveRange(0, _expected);
            _expected = -1;
            frame = ProcessPacket(packet) ?? frame;
        }
        return frame;
    }

    private bool BeginPacket()
    {
        var head = _pending.GetRange(0, HidType2LcdProtocol.HeaderSize).ToArray();
        if (!head.AsSpan(0, 4).SequenceEqual(HidType2LcdProtocol.Magic))
        {
            Error($"packet does not start with DA DB DC DD ({Convert.ToHexString(head, 0, 4)}); dropping buffered data");
            _pending.Clear();
            return false;
        }
        if (head[4] == 0 && head[12] == HidType2LcdProtocol.CommandDeviceInfo)
        {
            _expected = HidType2LcdProtocol.HandshakeSize;
            return true;
        }
        if (head[4] == HidType2LcdProtocol.CommandPicture && head[12] == 0x02)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(16));
            if (length > 16 * 1024 * 1024)
            {
                Error($"implausible frame length {length}; dropping buffered data");
                _pending.Clear();
                return false;
            }
            _expected = HidType2LcdProtocol.PacketLength((int)length);
            return true;
        }
        Error($"unknown packet type (byte 4 = 0x{head[4]:X2}, byte 12 = 0x{head[12]:X2}); dropping buffered data");
        _pending.Clear();
        return false;
    }

    private SimulatedLcdFrame? ProcessPacket(byte[] packet)
    {
        if (packet[4] == 0)
        {
            if (!AllZero(packet.AsSpan(4, 8)) || !AllZero(packet.AsSpan(13)))
                Error("handshake packet carries non-zero bytes outside the magic and command byte");
            Reply(BuildReply(), isHandshake: true);
            return null;
        }

        LastHeader = packet[..HidType2LcdProtocol.HeaderSize];
        var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(16));
        var width = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(8));
        var height = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(10));
        var errors = 0;
        void Fail(string message) { Error(message); errors++; }

        if (packet[5] != 0 || packet[7] != 0 || !AllZero(packet.AsSpan(13, 3))) Fail("frame header reserved bytes are not zero");
        if (!AllZero(packet.AsSpan(HidType2LcdProtocol.HeaderSize + length))) Fail("frame padding is not zero");
        var payload = packet.AsSpan(HidType2LcdProtocol.HeaderSize, length).ToArray();

        if (Profile is null) { Fail($"frame received, but PM {Pm} has no catalogued geometry"); return null; }
        switch (packet[6])
        {
            case 0x01:
                if (Profile.IsJpeg) Fail("RGB565 frame sent to a JPEG panel");
                if (width != HidType2LcdProtocol.Rgb565HeaderWidth || height != HidType2LcdProtocol.Rgb565HeaderHeight)
                    Fail($"RGB565 header declares {width}x{height}; the documented header always says 240x320");
                if (length != Profile.Rgb565FrameBytes) Fail($"RGB565 payload is {length} bytes; the panel needs {Profile.Rgb565FrameBytes}");
                break;
            case 0x00:
                if (!Profile.IsJpeg) Fail("JPEG frame sent to an RGB565 panel");
                if (width != Profile.Width || height != Profile.Height)
                    Fail($"JPEG header declares {width}x{height}; the panel is {Profile.Width}x{Profile.Height}");
                if (!JpegInfo.TryReadDimensions(payload, out var jw, out var jh)) Fail("JPEG payload has no readable SOF segment");
                else if (jw != Profile.WireWidth || jh != Profile.WireHeight)
                    Fail($"JPEG image is {jw}x{jh}; the wire image should be {Profile.WireWidth}x{Profile.WireHeight}");
                break;
            default:
                Fail($"unknown frame mode byte 0x{packet[6]:X2}");
                break;
        }
        return errors == 0 ? new SimulatedLcdFrame(payload, Profile) : null;
    }
}
