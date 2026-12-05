using TCC.Core.Devices;
using TCC.Protocols.Lcd;
using TCC.Protocols.Simulation;
using static TCC.Protocols.Tests.LcdTestSupport;

namespace TCC.Protocols.Tests;

public class LcdLyTests
{
    private static LyLcdDevice CreateDevice(SimulatedLyLcdFirmware firmware, LcdDeviceOptions? options = null)
    {
        var pid = firmware.Variant == LyVariant.Ly ? LyLcdProtocol.PidLy : LyLcdProtocol.PidLy1;
        return new LyLcdDevice(Identity(0x0416, pid, DeviceFamily.LyBulkLcd), () => firmware.Reopen(), options ?? FastOptions);
    }

    private static string ChunkHeader(int total, int dataLength, byte command, int count, int index) =>
        "01FF" + Hex(BitConverter.GetBytes((uint)total)) + Hex(BitConverter.GetBytes((ushort)dataLength)) + $"{command:X2}" +
        Hex(BitConverter.GetBytes((ushort)count)) + Hex(BitConverter.GetBytes((ushort)index)) + "000000";

    [Theory]
    [InlineData(LyVariant.Ly, 2048, 0x09)]
    [InlineData(LyVariant.Ly1, 512, 0x02)]
    public void Handshake_IsByteExact(LyVariant variant, int size, byte endpoint)
    {
        var packet = LyLcdProtocol.BuildHandshake(variant);
        Assert.Equal(size, packet.Length);
        Assert.Equal("02FF000000000000" + "0100000000000000", Hex(packet.AsSpan(0, 16)));
        Assert.False(packet.AsSpan(16).ContainsAnyExcept((byte)0));
        Assert.Equal(endpoint, LyLcdProtocol.WriteEndpoint(variant));
    }

    [Fact]
    public void VariantFor_UsesProductId()
    {
        Assert.Equal(LyVariant.Ly, LyLcdProtocol.VariantFor(0x5408));
        Assert.Equal(LyVariant.Ly1, LyLcdProtocol.VariantFor(0x5409));
        Assert.Null(LyLcdProtocol.VariantFor(0x5302));
        Assert.Throws<ArgumentException>(() =>
            new LyLcdDevice(Identity(0x0416, 0x5302, DeviceFamily.LyBulkLcd), () => throw new InvalidOperationException()));
    }

    [Theory]
    // variant, byte 20, byte 22, PM, SUB
    [InlineData(LyVariant.Ly, 0, 0, 65, 1)]
    [InlineData(LyVariant.Ly, 1, 4, 65, 5)]
    [InlineData(LyVariant.Ly, 3, 2, 65, 3)] // values up to 3 read as 1
    [InlineData(LyVariant.Ly, 4, 0, 68, 1)]
    [InlineData(LyVariant.Ly, 6, 0, 70, 1)]
    [InlineData(LyVariant.Ly1, 0, 0, 49, 0)]
    [InlineData(LyVariant.Ly1, 1, 0, 50, 0)]
    [InlineData(LyVariant.Ly1, 16, 3, 65, 3)]
    public void ParseHandshake_AppliesVariantFormulas(LyVariant variant, byte raw20, byte raw22, int pm, int sub)
    {
        var reply = new SimulatedLyLcdFirmware(variant, raw20, raw22).BuildReply();
        Assert.Equal(LyLcdProtocol.DocumentedReplySize(variant), reply.Length);
        var parsed = LyLcdProtocol.ParseHandshake(variant, reply)!;
        Assert.Equal(new LyHandshakeReply(variant, raw20, raw22, pm, sub, true, "A1B2C3D4"), parsed);
    }

    [Fact]
    public void ParseHandshake_ChecksReplyMarkers()
    {
        var reply = new SimulatedLyLcdFirmware(LyVariant.Ly, 1, 0).BuildReply();
        foreach (var index in new[] { 0, 1, 8 })
        {
            var bad = (byte[])reply.Clone();
            bad[index] ^= 0xFF;
            Assert.False(LyLcdProtocol.ParseHandshake(LyVariant.Ly, bad)!.IsValid);
        }
        Assert.Null(LyLcdProtocol.ParseHandshake(LyVariant.Ly, reply.AsSpan(0, 22)));
    }

    [Theory]
    // variant, PM, SUB, width, height, encoding, rotation
    [InlineData(LyVariant.Ly, 65, 5, 1920, 462, LcdPixelEncoding.Jpeg, 180)]
    [InlineData(LyVariant.Ly, 68, 1, 1280, 480, LcdPixelEncoding.Jpeg, 0)]
    [InlineData(LyVariant.Ly, 70, 1, 480, 480, LcdPixelEncoding.Jpeg, 0)]
    [InlineData(LyVariant.Ly1, 50, 0, 320, 240, LcdPixelEncoding.Rgb565BigEndian, 90)]
    [InlineData(LyVariant.Ly1, 49, 0, 480, 480, LcdPixelEncoding.Jpeg, 0)]
    public void Handshake_ResolvesPanel(LyVariant variant, int pm, int sub, int width, int height, LcdPixelEncoding encoding, int rotation)
    {
        var firmware = SimulatedLyLcdFirmware.FromPm(variant, pm, sub);
        var reply = LyLcdProtocol.ParseHandshake(variant, firmware.BuildReply())!;
        Assert.Equal((pm, sub), (reply.Pm, reply.Sub));
        Assert.True(LyLcdProtocol.TryResolvePanel(reply, out var profile, out var error), error);
        Assert.Equal((width, height, encoding, rotation), (profile!.Width, profile.Height, profile.Encoding, profile.WireRotation));
    }

    [Theory]
    [InlineData(LyVariant.Ly, 2048, (byte)1)]
    [InlineData(LyVariant.Ly1, 1536, (byte)2)]
    public void Chunks_AreByteExact(LyVariant variant, int transferLength, byte command)
    {
        var payload = Enumerable.Range(0, 1000).Select(i => (byte)(i % 251 + 1)).ToArray();
        Assert.Equal(3, LyLcdProtocol.ChunkCount(1000));
        var chunks = LyLcdProtocol.BuildChunks(variant, payload);
        Assert.Equal(transferLength, chunks.Length);

        Assert.Equal("01FFE8030000F001" + $"{command:X2}" + "0300" + "0000" + "000000", Hex(chunks.AsSpan(0, 16)));
        Assert.Equal(ChunkHeader(1000, 496, command, 3, 1), Hex(chunks.AsSpan(512, 16)));
        Assert.Equal(ChunkHeader(1000, 8, command, 3, 2), Hex(chunks.AsSpan(1024, 16)));
        Assert.Equal(payload[..496], chunks[16..512]);
        Assert.Equal(payload[496..992], chunks[528..1024]);
        Assert.Equal(payload[992..], chunks[1040..1048]);
        Assert.False(chunks.AsSpan(1048).ContainsAnyExcept((byte)0)); // rest of chunk 2 and LY's all-zero padding chunk
    }

    [Fact]
    public void Chunks_ExactMultipleEndsWithEmptyChunk()
    {
        var payload = new byte[992];
        Array.Fill(payload, (byte)0x5A);
        Assert.Equal(3, LyLcdProtocol.ChunkCount(992));
        var chunks = LyLcdProtocol.BuildChunks(LyVariant.Ly1, payload);
        Assert.Equal(1536, chunks.Length);
        Assert.Equal(ChunkHeader(992, 0, 2, 3, 2), Hex(chunks.AsSpan(1024, 16)));
        Assert.False(chunks.AsSpan(1040).ContainsAnyExcept((byte)0));
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(4, 4)]
    [InlineData(5, 8)]
    public void PaddedChunkCount_LyPadsToFour(int count, int padded)
    {
        Assert.Equal(padded, LyLcdProtocol.PaddedChunkCount(LyVariant.Ly, count));
        Assert.Equal(count, LyLcdProtocol.PaddedChunkCount(LyVariant.Ly1, count));
    }

    [Theory]
    [InlineData(LyVariant.Ly, 2048, new[] { 2048 })]
    [InlineData(LyVariant.Ly, 6144, new[] { 4096, 2048 })]
    [InlineData(LyVariant.Ly, 10240, new[] { 4096, 4096, 2048 })]
    [InlineData(LyVariant.Ly1, 1536, new[] { 1536 })]
    [InlineData(LyVariant.Ly1, 5120, new[] { 4096, 1024 })]
    public void WriteSizes_FollowTransferPattern(LyVariant variant, int transferLength, int[] expected) =>
        Assert.Equal(expected, LyLcdProtocol.WriteSizes(variant, transferLength));

    [Fact]
    public async Task Ly_SendsJpegFrameRotatedForPanel()
    {
        var firmware = SimulatedLyLcdFirmware.FromPm(LyVariant.Ly, 65, 5);
        var encoder = new FakeJpegEncoder();
        await using var device = CreateDevice(firmware, FastOptions with { JpegEncoder = encoder });
        await device.ConnectAsync();

        Assert.Equal(LyVariant.Ly, device.Variant);
        Assert.Equal((1920, 462), (device.Width, device.Height));
        Assert.Equal("A1B2C3D4", device.Identity.SerialNumber);
        Assert.Equal("FBL192-PM65-SUB5", device.Identity.ModelCode);

        var canvas = Pattern(1920, 462, seed: 3);
        await device.SendFrameAsync(canvas, 1920, 462);

        Assert.Empty(firmware.ProtocolErrors);
        Assert.Equal(1, firmware.FramesReceived);
        Assert.Equal(0, device.MissedAcks);
        Assert.Equal((1920, 462), (encoder.LastWidth, encoder.LastHeight));
        // 180°: the encoder sees the canvas' last pixel first.
        Assert.Equal(canvas.AsSpan(canvas.Length - 4).ToArray(), encoder.LastInput!.AsSpan(0, 4).ToArray());
        Assert.True(JpegInfo.HasSignature(firmware.LastFrame!.Payload));
    }

    [Fact]
    public async Task Ly_SplitsLargeFramesIntoDocumentedWrites()
    {
        var firmware = SimulatedLyLcdFirmware.FromPm(LyVariant.Ly, 68, 1);
        var encoder = new FakeJpegEncoder { Override = FakeJpegEncoder.Build(1280, 480, new byte[5000]) };
        await using var device = CreateDevice(firmware, FastOptions with { JpegEncoder = encoder });
        await device.ConnectAsync();
        await device.SendFrameAsync(Pattern(1280, 480), 1280, 480);

        Assert.Empty(firmware.ProtocolErrors);
        Assert.Equal(1, firmware.FramesReceived);
        Assert.Equal(encoder.Override!, firmware.LastFrame!.Payload);
        // handshake + 6144 bytes of chunks (11 data chunks padded to 12) in a 4096 and a 2048 write
        Assert.Equal(3, firmware.WritesReceived);
    }

    [Fact]
    public async Task Ly1_SendsByteExactRgb565Frame()
    {
        var firmware = SimulatedLyLcdFirmware.FromPm(LyVariant.Ly1, 50, 0);
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();
        Assert.Equal(LyVariant.Ly1, device.Variant);
        Assert.Equal((320, 240), (device.Width, device.Height));

        var canvas = Pattern(320, 240, seed: 11);
        await device.SendFrameAsync(canvas, 320, 240);

        Assert.Empty(firmware.ProtocolErrors);
        Assert.Equal(1, firmware.FramesReceived);
        Assert.Equal(ExpectedRgb565(canvas, 320, 240, 90, bigEndian: true), firmware.LastFrame!.Payload);
        Assert.Equal(Quantized(canvas), firmware.LastFrame.DecodeLogicalBgra());
        var writes = LyLcdProtocol.WriteSizes(LyVariant.Ly1, LyLcdProtocol.TransferLength(LyVariant.Ly1, 153_600)).Count;
        Assert.Equal(1 + writes, firmware.WritesReceived);
    }

    [Fact]
    public async Task Device_CountsMissingAcknowledgement()
    {
        var firmware = SimulatedLyLcdFirmware.FromPm(LyVariant.Ly1, 50, 0);
        firmware.SendAcks = false;
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();
        await device.SendFrameAsync(Pattern(320, 240), 320, 240);

        Assert.Equal(1, firmware.FramesReceived);
        Assert.Equal(1, device.MissedAcks);
        Assert.Equal(DeviceConnectionState.Connected, device.State);
    }

    [Fact]
    public async Task Device_RefusesJpegPanelWithoutEncoder()
    {
        var firmware = SimulatedLyLcdFirmware.FromPm(LyVariant.Ly, 65, 5);
        await using var device = CreateDevice(firmware);
        await Assert.ThrowsAsync<LcdHandshakeException>(() => device.ConnectAsync());
        Assert.Equal(DeviceConnectionState.Faulted, device.State);
    }

    [Fact]
    public async Task Device_FailsWhenPanelStaysSilent()
    {
        var firmware = SimulatedLyLcdFirmware.FromPm(LyVariant.Ly1, 50, 0);
        firmware.Responsive = false;
        await using var device = CreateDevice(firmware);
        await Assert.ThrowsAsync<LcdHandshakeException>(() => device.ConnectAsync());
        Assert.Equal(DeviceConnectionState.Faulted, device.State);
        Assert.Equal(0, device.Width);
    }

    [Fact]
    public async Task Device_ReportsDisconnect()
    {
        var firmware = SimulatedLyLcdFirmware.FromPm(LyVariant.Ly1, 50, 0);
        await using var device = CreateDevice(firmware);
        await device.ConnectAsync();
        Assert.Equal(TimeSpan.FromMilliseconds(150), device.KeepAliveInterval);

        firmware.Unplugged = true;
        await device.SendFrameAsync(Pattern(320, 240), 320, 240);
        Assert.Equal(DeviceConnectionState.Disconnected, device.State);
        Assert.Equal(0, device.Width);
        Assert.Contains("unplugged", device.LastError);
    }

    [Fact]
    public void Simulator_RecordsWrongWriteSizesAndPadding()
    {
        var firmware = SimulatedLyLcdFirmware.FromPm(LyVariant.Ly, 70, 1);
        var jpeg = FakeJpegEncoder.Build(480, 480, new byte[10]);
        var chunks = LyLcdProtocol.BuildChunks(LyVariant.Ly, jpeg);
        chunks[^1] = 0x77; // dirty the padding chunk
        foreach (var piece in chunks.Chunk(512)) firmware.Write(0x09, piece, 100);

        Assert.Contains(firmware.ProtocolErrors, e => e.Contains("expected 2048"));
        Assert.Contains(firmware.ProtocolErrors, e => e.Contains("padding chunk 3"));
        Assert.Equal(0, firmware.FramesReceived);
    }
}
