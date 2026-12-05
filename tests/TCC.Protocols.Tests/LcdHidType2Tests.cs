using TCC.Core.Devices;
using TCC.Core.Transport;
using TCC.Protocols.Lcd;
using TCC.Protocols.Simulation;
using static TCC.Protocols.Tests.LcdTestSupport;

namespace TCC.Protocols.Tests;

public class LcdHidType2Tests
{
    private static DeviceIdentity HidLcd => Identity(0x0416, 0x5302, DeviceFamily.HidLcdType2);

    private static HidType2LcdDevice CreateDevice(SimulatedHidType2LcdFirmware firmware, LcdDeviceOptions? options = null) =>
        new(HidLcd, () => firmware.Reopen(), options ?? FastOptions);

    [Fact]
    public void Handshake_IsByteExact()
    {
        var packet = HidType2LcdProtocol.BuildHandshake();
        Assert.Equal(512, packet.Length);
        Assert.Equal("DADBDCDD" + "0000000000000000" + "01000000", Hex(packet.AsSpan(0, 16)));
        Assert.False(packet.AsSpan(13).ContainsAnyExcept((byte)0));
    }

    [Fact]
    public void ParseHandshake_ReadsPmSubAndSerial()
    {
        var serial = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        var reply = new SimulatedHidType2LcdFirmware(pm: 128, sub: 2, serial).BuildReply();
        var parsed = HidType2LcdProtocol.ParseHandshake(reply)!;
        Assert.Equal(new HidType2HandshakeReply(128, 2, true, true, true, "0102030405060708090A0B0C0D0E0F10"), parsed);
        Assert.True(parsed.IsValid);
    }

    [Fact]
    public void ParseHandshake_ValidatesMagicAndStatus()
    {
        var reply = new SimulatedHidType2LcdFirmware(pm: 32).BuildReply();
        Assert.Equal(new HidType2HandshakeReply(32, 0, true, true, false, null), HidType2LcdProtocol.ParseHandshake(reply));

        var badMagic = (byte[])reply.Clone();
        badMagic[0] = 0x00;
        Assert.False(HidType2LcdProtocol.ParseHandshake(badMagic)!.IsValid);

        var badStatus = (byte[])reply.Clone();
        badStatus[12] = 0x00;
        Assert.False(HidType2LcdProtocol.ParseHandshake(badStatus)!.IsValid);

        Assert.False(HidType2LcdProtocol.ParseHandshake(reply.AsSpan(0, 19))!.IsValid); // too short for byte 12
        Assert.Null(HidType2LcdProtocol.ParseHandshake(reply.AsSpan(0, 5)));
    }

    [Theory]
    // pm, sub, width, height, encoding, rotation
    [InlineData(32, 0, 320, 320, LcdPixelEncoding.Rgb565BigEndian, 0)]
    [InlineData(5, 0, 320, 240, LcdPixelEncoding.Rgb565LittleEndian, 90)]
    [InlineData(128, 1, 1280, 480, LcdPixelEncoding.Jpeg, 0)]
    [InlineData(128, 2, 1280, 480, LcdPixelEncoding.Jpeg, 90)]
    public void Handshake_ResolvesPanel(byte pm, byte sub, int width, int height, LcdPixelEncoding encoding, int rotation)
    {
        var reply = HidType2LcdProtocol.ParseHandshake(new SimulatedHidType2LcdFirmware(pm, sub).BuildReply())!;
        Assert.True(HidType2LcdProtocol.TryResolvePanel(reply, out var profile, out var error), error);
        Assert.Equal((width, height, encoding, rotation), (profile!.Width, profile.Height, profile.Encoding, profile.WireRotation));
    }

    [Fact]
    public void Rgb565FrameHeader_IsByteExact()
    {
        var packet = HidType2LcdProtocol.BuildFramePacket(new byte[153_600], jpeg: false, width: 320, height: 240);
        // The RGB565 header always declares 240x320 (hard-coded by the original software).
        Assert.Equal("DADBDCDD" + "0200" + "0100" + "F000" + "4001" + "02000000" + "00580200", Hex(packet.AsSpan(0, 20)));
        Assert.Equal(154_112, packet.Length); // 20 + 153600 rounded up to 512
        Assert.Equal(154_112, HidType2LcdProtocol.PacketLength(153_600));
    }

    [Fact]
    public void JpegFrameHeader_DeclaresPanelSize()
    {
        var payload = new byte[1000];
        payload[0] = 0xFF;
        payload[999] = 0xD9;
        var packet = HidType2LcdProtocol.BuildFramePacket(payload, jpeg: true, width: 1280, height: 480);
        Assert.Equal("DADBDCDD" + "0200" + "0000" + "0005" + "E001" + "02000000" + "E8030000", Hex(packet.AsSpan(0, 20)));
        Assert.Equal(1024, packet.Length);
        Assert.Equal(payload, packet.AsSpan(20, 1000).ToArray());
        Assert.False(packet.AsSpan(1020).ContainsAnyExcept((byte)0));
    }

    [Theory]
    [InlineData(0, 512)]
    [InlineData(492, 512)]
    [InlineData(493, 1024)]
    public void PacketLength_IsAlignedTo512(int payload, int expected) =>
        Assert.Equal(expected, HidType2LcdProtocol.PacketLength(payload));

    [Theory]
    [InlineData(32, 0)]
    [InlineData(5, 0)]
    public async Task Device_SendsByteExactRgb565Frames(byte pm, byte sub)
    {
        var serial = Enumerable.Repeat((byte)0xAB, 16).ToArray();
        var firmware = new SimulatedHidType2LcdFirmware(pm, sub, serial);
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();

        var profile = device.Profile!;
        Assert.Equal((firmware.Profile!.Width, firmware.Profile.Height), (device.Width, device.Height));
        Assert.Equal(string.Concat(Enumerable.Repeat("AB", 16)), device.Identity.SerialNumber);
        Assert.Equal(profile.ModelCode, device.Identity.ModelCode);

        var canvas = Pattern(device.Width, device.Height, seed: pm);
        await device.SendFrameAsync(canvas, device.Width, device.Height);

        Assert.Empty(firmware.ProtocolErrors);
        Assert.Equal(1, firmware.FramesReceived);
        Assert.Equal(2, firmware.WritesReceived); // handshake + one frame transfer
        Assert.Equal(ExpectedRgb565(canvas, device.Width, device.Height, profile.WireRotation,
            profile.Encoding == LcdPixelEncoding.Rgb565BigEndian), firmware.LastFrame!.Payload);
        Assert.Equal(Quantized(canvas), firmware.LastFrame.DecodeLogicalBgra());
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 90)]
    public async Task Device_SendsJpegFramesWithLogicalHeader(byte sub, int rotation)
    {
        var firmware = new SimulatedHidType2LcdFirmware(pm: 128, sub);
        var encoder = new FakeJpegEncoder();
        await using var device = CreateDevice(firmware, FastOptions with { JpegEncoder = encoder });
        await device.ConnectAsync();
        Assert.Equal((1280, 480), (device.Width, device.Height));

        await device.SendFrameAsync(Pattern(1280, 480), 1280, 480);

        Assert.Empty(firmware.ProtocolErrors);
        Assert.Equal(1, firmware.FramesReceived);
        Assert.Equal(1, encoder.Calls);
        var (wireWidth, wireHeight) = rotation == 90 ? (480, 1280) : (1280, 480);
        Assert.Equal((wireWidth, wireHeight), (encoder.LastWidth, encoder.LastHeight));
        Assert.Equal((wireWidth, wireHeight), (firmware.LastFrame!.WireWidth, firmware.LastFrame.WireHeight));
        Assert.Equal("0005E001", Hex(firmware.LastHeader.AsSpan(8, 4))); // header keeps the logical 1280x480
    }

    [Fact]
    public async Task Device_RefusesJpegPanelWithoutEncoder()
    {
        var firmware = new SimulatedHidType2LcdFirmware(pm: 128, sub: 1);
        await using var device = CreateDevice(firmware);
        var ex = await Assert.ThrowsAsync<LcdHandshakeException>(() => device.ConnectAsync());
        Assert.Contains("JPEG", ex.Message);
        Assert.Equal(DeviceConnectionState.Faulted, device.State);
        Assert.Equal(0, firmware.FramesReceived);
    }

    [Fact]
    public async Task Device_RefusesUncataloguedPanel()
    {
        var firmware = new SimulatedHidType2LcdFirmware(pm: 250);
        await using var device = CreateDevice(firmware);
        var ex = await Assert.ThrowsAsync<LcdHandshakeException>(() => device.ConnectAsync());
        Assert.Contains("PM 250", ex.Message);
        Assert.Equal(0, device.Width);
        Assert.Equal(DeviceConnectionState.Faulted, device.State);
    }

    [Fact]
    public async Task Device_CanWriteIn512BytePieces()
    {
        var firmware = new SimulatedHidType2LcdFirmware(pm: 32);
        await using var device = new HidType2LcdDevice(HidLcd, () => firmware.Reopen(), FastOptions) { WriteChunkSize = 512 };
        await device.ConnectAsync();
        await device.SendFrameAsync(Pattern(320, 320), 320, 320);

        Assert.Empty(firmware.ProtocolErrors);
        Assert.Equal(1, firmware.FramesReceived);
        Assert.Equal(1 + HidType2LcdProtocol.PacketLength(204_800) / 512, firmware.WritesReceived);
    }

    [Fact]
    public async Task Device_FailsWhenPanelStaysSilent()
    {
        var firmware = new SimulatedHidType2LcdFirmware(pm: 32) { Responsive = false };
        await using var device = CreateDevice(firmware);
        var ex = await Assert.ThrowsAsync<LcdHandshakeException>(() => device.ConnectAsync());
        Assert.Contains("3 attempt", ex.Message);
        Assert.Equal(3, firmware.WritesReceived);
        Assert.Equal(DeviceConnectionState.Faulted, device.State);
    }

    [Fact]
    public async Task Device_ReportsDisconnect()
    {
        var firmware = new SimulatedHidType2LcdFirmware(pm: 32);
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();

        firmware.Unplugged = true;
        await device.SendFrameAsync(Pattern(320, 320), 320, 320);
        Assert.Equal(DeviceConnectionState.Disconnected, device.State);
        Assert.Equal(0, device.Width);

        // Further frames are ignored without touching the transport.
        device.SubmitFrame(Pattern(320, 320), 320, 320);
        firmware.Unplugged = false;
        await device.ConnectAsync();
        Assert.Equal(DeviceConnectionState.Connected, device.State);
        Assert.Equal(2, firmware.HandshakesAnswered);
    }

    [Fact]
    public async Task Device_WorksThroughHidReportAdapter()
    {
        var firmware = new SimulatedHidType2LcdFirmware(pm: 5);
        LoopbackHidTransport? hid = null;
        await using var device = new HidType2LcdDevice(HidLcd, () =>
        {
            hid = new LoopbackHidTransport(firmware.Reopen(), HidType2LcdProtocol.WriteEndpoint, HidType2LcdProtocol.ReadEndpoint, 512);
            return new HidReportBulkAdapter(hid);
        }, FastOptions);
        await device.ConnectAsync();
        Assert.Equal((320, 240), (device.Width, device.Height));

        var canvas = Pattern(320, 240, seed: 9);
        await device.SendFrameAsync(canvas, 320, 240);

        Assert.Empty(firmware.ProtocolErrors);
        Assert.Equal(1 + 154_112 / 512, hid!.ReportsWritten);
        Assert.Equal(ExpectedRgb565(canvas, 320, 240, 90, bigEndian: false), firmware.LastFrame!.Payload);
    }

    [Fact]
    public void Simulator_RecordsMalformedHeaders()
    {
        var firmware = new SimulatedHidType2LcdFirmware(pm: 32);
        var packet = HidType2LcdProtocol.BuildFramePacket(new byte[204_800], jpeg: false, width: 320, height: 320);
        packet[8] = 0x40; // header width must stay 240 for RGB565
        firmware.Write(HidType2LcdProtocol.WriteEndpoint, packet, 100);
        Assert.Contains(firmware.ProtocolErrors, e => e.Contains("240x320"));
        Assert.Equal(0, firmware.FramesReceived);

        firmware.ClearErrors();
        firmware.Write(HidType2LcdProtocol.WriteEndpoint, new byte[100], 100);
        Assert.Contains(firmware.ProtocolErrors, e => e.Contains("multiple of 512"));
    }
}
