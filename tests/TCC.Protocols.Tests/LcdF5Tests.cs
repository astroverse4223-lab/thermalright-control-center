using TCC.Core.Devices;
using TCC.Protocols.Lcd;
using TCC.Protocols.Simulation;
using static TCC.Protocols.Tests.LcdTestSupport;

namespace TCC.Protocols.Tests;

public class LcdF5Tests
{
    private static F5LcdDevice CreateDevice(SimulatedF5LcdFirmware firmware, LcdDeviceOptions? options = null) =>
        new(Identity(0x0416, 0x5406, DeviceFamily.HidLcdType3), () => firmware.Reopen(), options ?? FastOptions);

    [Fact]
    public void Handshake_IsByteExact()
    {
        var packet = F5LcdProtocol.BuildHandshake();
        Assert.Equal(1040, packet.Length);
        Assert.Equal("F5000100BCFFB6C8" + "00000000" + "00040000", Hex(packet.AsSpan(0, 16)));
        Assert.False(packet.AsSpan(16).ContainsAnyExcept((byte)0));
    }

    [Theory]
    [InlineData(204_800, "F5010100BCFFB6C8" + "00000000" + "00200300")]
    [InlineData(153_600, "F5010100BCFFB6C8" + "00000000" + "00580200")]
    public void FrameHeader_IsByteExact(int payload, string expected) =>
        Assert.Equal(expected, Hex(F5LcdProtocol.BuildFrameHeader(payload)));

    [Fact]
    public void FramePacket_IsHeaderPlusPayload()
    {
        var payload = Enumerable.Range(0, 40).Select(i => (byte)i).ToArray();
        var packet = F5LcdProtocol.BuildFramePacket(payload);
        Assert.Equal(56, packet.Length);
        Assert.Equal(F5LcdProtocol.BuildFrameHeader(40), packet[..16]);
        Assert.Equal(payload, packet[16..]);
    }

    [Fact]
    public void ParseHandshake_ReadsIdentityAndSerial()
    {
        var reply = new SimulatedF5LcdFirmware(0x66, second: 7, id: [0xDE, 0xAD, 0xBE, 0xEF]).BuildReply();
        Assert.Equal(1024, reply.Length);
        Assert.Equal(new F5HandshakeReply(0x66, 7, "DEADBEEF"), F5LcdProtocol.ParseHandshake(reply));
        Assert.Null(F5LcdProtocol.ParseHandshake(reply.AsSpan(0, 13)));
    }

    [Theory]
    // identity, width, height, encoding, rotation, payload
    [InlineData(0x36, 320, 240, LcdPixelEncoding.Rgb565LittleEndian, 90, 153_600)]
    [InlineData(0x65, 320, 320, LcdPixelEncoding.Rgb565BigEndian, 0, 204_800)]
    [InlineData(0x66, 320, 320, LcdPixelEncoding.Rgb565BigEndian, 0, 204_800)]
    public void Identity_ResolvesToPanel(byte identity, int width, int height, LcdPixelEncoding encoding, int rotation, int payload)
    {
        Assert.True(F5LcdProtocol.TryResolvePanel(identity, out var profile, out var error), error);
        Assert.Equal((width, height, encoding, rotation), (profile!.Width, profile.Height, profile.Encoding, profile.WireRotation));
        Assert.Equal(payload, F5LcdProtocol.PayloadSize(identity));
        Assert.Equal(payload, profile.Rgb565FrameBytes);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x64)]
    [InlineData(0x67)]
    public void UnknownIdentity_IsRefused(byte identity)
    {
        Assert.False(F5LcdProtocol.TryResolvePanel(identity, out var profile, out var error));
        Assert.Null(profile);
        Assert.Contains($"0x{identity:X2}", error);
    }

    [Theory]
    [InlineData(0x36)]
    [InlineData(0x65)]
    [InlineData(0x66)]
    public async Task Device_SendsByteExactFrames(byte identity)
    {
        var firmware = new SimulatedF5LcdFirmware(identity);
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();

        var profile = device.Profile!;
        Assert.Equal((firmware.Profile!.Width, firmware.Profile.Height), (device.Width, device.Height));
        Assert.Equal("12345678", device.Identity.SerialNumber);
        Assert.Equal(identity, device.Reply!.Identity);

        var canvas = Pattern(device.Width, device.Height, seed: identity);
        await device.SendFrameAsync(canvas, device.Width, device.Height);
        await device.SendFrameAsync(Pattern(device.Width, device.Height, seed: identity + 1), device.Width, device.Height);
        await device.SendFrameAsync(canvas, device.Width, device.Height);

        Assert.Empty(firmware.ProtocolErrors);
        Assert.Equal(3, firmware.FramesReceived);
        Assert.Equal(4, firmware.WritesReceived); // handshake + one transfer per frame
        Assert.Equal(0, device.MissedAcks);
        Assert.Equal(ExpectedRgb565(canvas, device.Width, device.Height, profile.WireRotation,
            profile.Encoding == LcdPixelEncoding.Rgb565BigEndian), firmware.LastFrame!.Payload);
        Assert.Equal(Quantized(canvas), firmware.LastFrame.DecodeLogicalBgra());
        Assert.Equal(DeviceConnectionState.Connected, device.State);
    }

    [Fact]
    public async Task Device_RefusesUnknownIdentity()
    {
        var firmware = new SimulatedF5LcdFirmware(0x41);
        await using var device = CreateDevice(firmware);
        var ex = await Assert.ThrowsAsync<LcdHandshakeException>(() => device.ConnectAsync());
        Assert.Contains("0x41", ex.Message);
        Assert.Equal(DeviceConnectionState.Faulted, device.State);
        Assert.Equal(0, device.Width);
    }

    [Fact]
    public async Task Device_CountsMissingAcknowledgement()
    {
        var firmware = new SimulatedF5LcdFirmware(0x65) { SendAcks = false };
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();
        await device.SendFrameAsync(Pattern(320, 320), 320, 320);

        // The frame reached the panel; only the acknowledgement is missing. That is not a disconnect.
        Assert.Equal(1, firmware.FramesReceived);
        Assert.Equal(1, device.MissedAcks);
        Assert.Contains("acknowledge", device.LastError);
        Assert.Equal(DeviceConnectionState.Connected, device.State);

        firmware.SendAcks = true;
        await device.SendFrameAsync(Pattern(320, 320), 320, 320);
        Assert.Equal(1, device.MissedAcks);
        Assert.Equal(2, firmware.FramesReceived);
    }

    [Fact]
    public async Task Device_FailsWhenPanelStaysSilent()
    {
        var firmware = new SimulatedF5LcdFirmware(0x65) { Responsive = false };
        await using var device = CreateDevice(firmware, FastOptions with { HandshakeAttempts = 2 });
        await Assert.ThrowsAsync<LcdHandshakeException>(() => device.ConnectAsync());
        Assert.Equal(2, firmware.WritesReceived);
        Assert.Equal(DeviceConnectionState.Faulted, device.State);
    }

    [Fact]
    public async Task Device_ReportsDisconnect()
    {
        var firmware = new SimulatedF5LcdFirmware(0x36);
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();

        firmware.Unplugged = true;
        await device.SendFrameAsync(Pattern(320, 240), 320, 240);
        Assert.Equal(DeviceConnectionState.Disconnected, device.State);
        Assert.Equal(0, device.Width);
    }

    [Fact]
    public void Simulator_RecordsSplitAndWrongSizedFrames()
    {
        var firmware = new SimulatedF5LcdFirmware(0x65);
        var packet = F5LcdProtocol.BuildFramePacket(new byte[204_800]);
        firmware.Write(F5LcdProtocol.WriteEndpoint, packet.AsSpan(0, 4096), 100);
        firmware.Write(F5LcdProtocol.WriteEndpoint, packet.AsSpan(4096), 100);
        Assert.Contains(firmware.ProtocolErrors, e => e.Contains("in pieces"));
        Assert.Equal(1, firmware.FramesReceived);

        firmware.ClearErrors();
        firmware.Write(F5LcdProtocol.WriteEndpoint, F5LcdProtocol.BuildFramePacket(new byte[153_600]), 100);
        Assert.Contains(firmware.ProtocolErrors, e => e.Contains("exactly 204800"));
        Assert.Equal(1, firmware.FramesReceived);

        firmware.ClearErrors();
        firmware.Write(0x01, F5LcdProtocol.BuildHandshake(), 100);
        Assert.Contains(firmware.ProtocolErrors, e => e.Contains("endpoint 0x01"));
    }
}
