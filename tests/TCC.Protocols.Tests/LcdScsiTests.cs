using TCC.Core.Devices;
using TCC.Core.Transport;
using TCC.Protocols.Lcd;
using TCC.Protocols.Simulation;
using static TCC.Protocols.Tests.LcdTestSupport;

namespace TCC.Protocols.Tests;

public class LcdScsiTests
{
    private static ScsiLcdDevice CreateDevice(SimulatedScsiLcdFirmware firmware, LcdDeviceOptions? options = null) =>
        new(Identity(0x87CD, 0x70DB, DeviceFamily.ScsiLcd), () => firmware.Reopen(), options ?? FastOptions);

    [Fact]
    public void Cdbs_AreByteExact()
    {
        Assert.Equal("F50000000000000000000000" + "00E10000", Hex(ScsiLcdProtocol.BuildPollCdb()));
        Assert.Equal("F50100000000000000000000" + "00E10000", Hex(ScsiLcdProtocol.BuildInitCdb()));
        Assert.Equal("F50101030000000000000000" + "00200000", Hex(ScsiLcdProtocol.BuildCdb(ScsiLcdProtocol.FrameChunkCommand(3), 0x2000)));
    }

    [Fact]
    public void FrameChunks_240x240()
    {
        var chunks = ScsiLcdProtocol.GetFrameChunks(240, 240);
        Assert.Equal(new ScsiFrameChunk[] { new(0, 0x000101F5, 0, 0xE100), new(1, 0x010101F5, 0xE100, 0xE100) }, chunks);
    }

    [Fact]
    public void FrameChunks_320x240()
    {
        var chunks = ScsiLcdProtocol.GetFrameChunks(320, 240);
        Assert.Equal(
            new ScsiFrameChunk[] { new(0, 0x000101F5, 0, 0xE100), new(1, 0x010101F5, 0xE100, 0xE100), new(2, 0x020101F5, 0x1C200, 0x9600) },
            chunks);
    }

    [Fact]
    public void FrameChunks_320x320()
    {
        var chunks = ScsiLcdProtocol.GetFrameChunks(320, 320);
        Assert.Equal(new ScsiFrameChunk[]
        {
            new(0, 0x000101F5, 0, 0x10000), new(1, 0x010101F5, 0x10000, 0x10000),
            new(2, 0x020101F5, 0x20000, 0x10000), new(3, 0x030101F5, 0x30000, 0x2000),
        }, chunks);
    }

    [Fact]
    public void FrameChunks_RefusesMoreThanFourChunks() =>
        Assert.Throws<NotSupportedException>(() => ScsiLcdProtocol.GetFrameChunks(480, 480));

    [Theory]
    [InlineData('$', 240, 240, LcdPixelEncoding.Rgb565LittleEndian, 0)]
    [InlineData('2', 320, 240, LcdPixelEncoding.Rgb565LittleEndian, 90)]
    [InlineData('3', 320, 240, LcdPixelEncoding.Rgb565BigEndian, 90)]
    [InlineData('d', 320, 320, LcdPixelEncoding.Rgb565BigEndian, 0)]
    [InlineData('e', 320, 320, LcdPixelEncoding.Rgb565BigEndian, 0)]
    public void Identity_ResolvesToPanel(char identity, int width, int height, LcdPixelEncoding encoding, int rotation)
    {
        Assert.True(ScsiLcdProtocol.TryResolvePanel((byte)identity, out var profile, out var error), error);
        Assert.Equal((width, height, encoding, rotation), (profile!.Width, profile.Height, profile.Encoding, profile.WireRotation));
    }

    [Theory]
    [InlineData((byte)'%')]
    [InlineData((byte)'f')]
    [InlineData((byte)0)]
    public void UnknownIdentity_IsRefused(byte identity) =>
        Assert.False(ScsiLcdProtocol.TryResolvePanel(identity, out _, out _));

    [Fact]
    public void PollData_UsableRules()
    {
        var data = new byte[16];
        data[0] = (byte)'d';
        Assert.True(ScsiLcdProtocol.IsPollDataUsable(ScsiCommandResult.Ok(16), data));
        Assert.True(ScsiLcdProtocol.IsPollDataUsable(new ScsiCommandResult(ScsiCommandOutcome.TimedOut, 0, 0, 121), data));
        Assert.False(ScsiLcdProtocol.IsPollDataUsable(new ScsiCommandResult(ScsiCommandOutcome.TimedOut, 2, 0, 121), data));
        Assert.False(ScsiLcdProtocol.IsPollDataUsable(new ScsiCommandResult(ScsiCommandOutcome.TimedOut, 0, 0, 121), new byte[16]));
        Assert.False(ScsiLcdProtocol.IsPollDataUsable(new ScsiCommandResult(ScsiCommandOutcome.TransportError, 0, 0, 31), data));
        data[4] = 0xA1; data[5] = 0xA2; data[6] = 0xA3; data[7] = 0xA4;
        Assert.True(ScsiLcdProtocol.IsBooting(data));
    }

    [Theory]
    [InlineData('$')]
    [InlineData('2')]
    [InlineData('3')]
    [InlineData('d')]
    [InlineData('e')]
    public async Task Device_ConnectsAndSendsByteExactFrames(char identity)
    {
        var firmware = new SimulatedScsiLcdFirmware((byte)identity);
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();

        Assert.Equal(DeviceConnectionState.Connected, device.State);
        var profile = device.Profile!;
        Assert.Equal((firmware.Profile!.Width, firmware.Profile.Height), (device.Width, device.Height));
        Assert.True(firmware.Initialized);

        var canvas = Pattern(device.Width, device.Height, seed: identity);
        await device.SendFrameAsync(canvas, device.Width, device.Height);

        Assert.Empty(firmware.ProtocolErrors);
        Assert.Equal(1, firmware.FramesReceived);
        var frame = firmware.LastFrame!;
        Assert.Equal(ExpectedRgb565(canvas, device.Width, device.Height, profile.WireRotation,
            profile.Encoding == LcdPixelEncoding.Rgb565BigEndian), frame.Payload);
        Assert.Equal(Quantized(canvas), frame.DecodeLogicalBgra());
    }

    [Fact]
    public async Task Device_WaitsForBootingPanel()
    {
        var firmware = new SimulatedScsiLcdFirmware((byte)'d') { BootingPolls = 2 };
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();
        Assert.Equal(3, firmware.PollsAnswered);
        Assert.Equal(DeviceConnectionState.Connected, device.State);
    }

    [Fact]
    public async Task Device_AcceptsPollDeliveredWithTimeout()
    {
        var firmware = new SimulatedScsiLcdFirmware((byte)'e') { PollAnswersWithTimeout = true };
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();
        Assert.Equal(320, device.Width);
    }

    [Fact]
    public async Task Device_RefusesUnknownPanel()
    {
        var firmware = new SimulatedScsiLcdFirmware((byte)'x');
        await using var device = CreateDevice(firmware);
        var ex = await Assert.ThrowsAsync<LcdHandshakeException>(() => device.ConnectAsync());
        Assert.Contains("0x78", ex.Message);
        Assert.Equal(DeviceConnectionState.Faulted, device.State);
        Assert.Equal(0, device.Width);
        Assert.False(firmware.Initialized); // no init is sent to a panel that was not identified
    }

    [Fact]
    public async Task Device_FailsWhenInitIsRejected()
    {
        var firmware = new SimulatedScsiLcdFirmware((byte)'d') { RejectInit = true };
        await using var device = CreateDevice(firmware);
        await Assert.ThrowsAsync<LcdHandshakeException>(() => device.ConnectAsync());
        Assert.Equal(DeviceConnectionState.Faulted, device.State);
    }

    [Fact]
    public async Task Device_SendsNothingBeforeConnect()
    {
        var firmware = new SimulatedScsiLcdFirmware((byte)'d');
        await using var device = CreateDevice(firmware);
        device.SubmitFrame(Pattern(320, 320), 320, 320); // ignored: not connected
        await device.SendFrameAsync(Pattern(320, 320), 320, 320);
        Assert.Equal(0, firmware.CommandsReceived);
    }

    [Fact]
    public async Task Device_RejectsWrongFrameSize()
    {
        var firmware = new SimulatedScsiLcdFirmware((byte)'d');
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();
        Assert.Throws<ArgumentException>(() => device.SubmitFrame(Pattern(240, 240), 240, 240));
        Assert.Throws<ArgumentException>(() => device.SubmitFrame(new byte[100], 320, 320));
    }

    [Fact]
    public async Task Device_ReportsDisconnect()
    {
        var firmware = new SimulatedScsiLcdFirmware((byte)'d');
        await using var device = CreateDevice(firmware);
        var states = new List<DeviceConnectionState>();
        device.StateChanged += (_, s) => states.Add(s);
        await device.ConnectAsync();

        firmware.Unplugged = true;
        await device.SendFrameAsync(Pattern(320, 320), 320, 320);

        Assert.Equal(DeviceConnectionState.Disconnected, device.State);
        Assert.Contains("unplugged", device.LastError);
        Assert.Equal(new[] { DeviceConnectionState.Connecting, DeviceConnectionState.Connected, DeviceConnectionState.Disconnected }, states);
        Assert.Equal(0, device.Width);

        // Reconnect after replug: the firmware needs (and gets) a fresh init.
        firmware.Unplugged = false;
        firmware.PowerCycle();
        await device.ConnectAsync();
        await device.SendFrameAsync(Pattern(320, 320), 320, 320);
        Assert.Equal(1, firmware.FramesReceived);
        Assert.Empty(firmware.ProtocolErrors);
    }

    [Fact]
    public async Task Device_DisconnectDuringHandshakeLeavesDisconnectedState()
    {
        var firmware = new SimulatedScsiLcdFirmware((byte)'d') { Unplugged = true };
        await using var device = CreateDevice(firmware);
        await Assert.ThrowsAsync<DeviceDisconnectedException>(() => device.ConnectAsync());
        Assert.Equal(DeviceConnectionState.Disconnected, device.State);
    }
}
