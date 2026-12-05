using System.Buffers.Binary;
using TCC.Core.Color;
using TCC.Protocols.Led;
using TCC.Protocols.Simulation;
using static TCC.Protocols.Tests.LcdTestSupport;
using static TCC.Protocols.Tests.LedTestSupport;

namespace TCC.Protocols.Tests;

public class LedProtocolTests
{
    [Fact]
    public void HandshakeReport_IsByteExact()
    {
        var r = LedProtocol.BuildHandshakeReport();
        Assert.Equal(64, r.Length);
        Assert.Equal("DADBDCDD" + "0000000000000000" + "01", Hex(r.AsSpan(0, 13)));
        Assert.False(r.AsSpan(13).ContainsAnyExcept((byte)0));
    }

    [Fact]
    public void ParseHandshake_ReadsSubPmAndCommand()
    {
        var reply = MagicReply(pm: 0x30, sub: 0x07);
        var parsed = LedProtocol.ParseHandshake(reply)!;
        Assert.Equal("DADBDCDD", Hex(parsed.Header));
        Assert.Equal(0x07, parsed.Sub);
        Assert.Equal(0x30, parsed.Pm);
        Assert.Equal(LedProtocol.CommandInit, parsed.Command);
        Assert.True(parsed.MagicValid);
        Assert.True(parsed.LooksValid);
        Assert.Equal(reply, parsed.Raw);
    }

    [Fact]
    public void ParseHandshake_TooShort_IsNull()
    {
        Assert.Null(LedProtocol.ParseHandshake(new byte[12]));
        Assert.Null(LedProtocol.ParseHandshake([]));
        Assert.NotNull(LedProtocol.ParseHandshake(new byte[13]));
    }

    [Fact]
    public void ParseHandshake_FingerprintHeader_IsValidWithoutMagic()
    {
        var parsed = LedProtocol.ParseHandshake(Reply([0xDC, 0xDD, 0xAA, 0x01], 0, 0xD0))!;
        Assert.False(parsed.MagicValid);
        Assert.True(parsed.LooksValid);
    }

    [Fact]
    public void ParseHandshake_Garbage_IsNotValid()
    {
        var garbage = Enumerable.Range(0, 64).Select(i => (byte)(i * 37 + 11)).ToArray();
        var parsed = LedProtocol.ParseHandshake(garbage)!;
        Assert.False(parsed.MagicValid);
        Assert.False(parsed.LooksValid);

        var almost = MagicReply(16);
        almost[3] = 0xDE;
        Assert.False(LedProtocol.ParseHandshake(almost)!.LooksValid);
    }

    [Fact]
    public void DataPacket_HasHeaderLengthAndScaledPayload()
    {
        Rgb[] colors = [new(255, 128, 0), new(1, 2, 3), new(100, 200, 250)];
        var p = LedProtocol.BuildDataPacket(colors);

        Assert.Equal(LedProtocol.HeaderSize + 9, p.Length);
        Assert.Equal("DADBDCDD", Hex(p.AsSpan(0, 4)));
        Assert.False(p.AsSpan(4, 8).ContainsAnyExcept((byte)0));
        Assert.Equal(LedProtocol.CommandData, p[12]);
        Assert.False(p.AsSpan(13, 3).ContainsAnyExcept((byte)0));
        Assert.Equal(9, BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(16)));
        Assert.False(p.AsSpan(18, 2).ContainsAnyExcept((byte)0));
        // Every channel is scaled by 0.4 and truncated (original TRCC behavior).
        Assert.Equal(new byte[] { 102, 51, 0, 0, 0, 1, 40, 80, 100 }, p.AsSpan(20).ToArray());
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 1)]
    [InlineData(10, 4)]
    [InlineData(128, 51)]
    [InlineData(254, 101)]
    [InlineData(255, 102)]
    public void Scale_IsPointFourTruncated(int channel, int expected) => Assert.Equal(expected, LedProtocol.Scale((byte)channel));

    [Theory]
    [InlineData(0, 1)]       // header only
    [InlineData(1, 1)]       // 23 bytes
    [InlineData(14, 1)]      // 62 bytes
    [InlineData(15, 2)]      // 65 bytes
    [InlineData(18, 2)]      // CZ1
    [InlineData(65, 4)]      // Magic Qube: 215 bytes
    [InlineData(84, 5)]      // PA120: 272 bytes
    [InlineData(124, 7)]     // LF12: 392 bytes
    public void Packet_IsChunkedInto64ByteReports(int leds, int reports)
    {
        var colors = Enumerable.Range(0, leds).Select(i => new Rgb((byte)i, (byte)(255 - i), (byte)(i * 3))).ToArray();
        var packet = LedProtocol.BuildDataPacket(colors);
        var chunks = LedProtocol.ToReports(packet).ToList();

        Assert.Equal(reports, chunks.Count);
        Assert.Equal(reports, LedProtocol.ReportCount(leds));
        Assert.All(chunks, c => Assert.Equal(LedProtocol.ReportSize, c.Length));
        // Concatenated reports reproduce the packet, then zero padding.
        var joined = chunks.SelectMany(c => c).ToArray();
        Assert.Equal(packet, joined[..packet.Length]);
        Assert.False(joined.AsSpan(packet.Length).ContainsAnyExcept((byte)0));
        // Only the first report carries the header.
        Assert.Equal("DADBDCDD", Hex(chunks[0].AsSpan(0, 4)));
    }

    [Fact]
    public void Packet_TooManyLeds_Throws()
    {
        Assert.Throws<ArgumentException>(() => LedProtocol.BuildDataPacket(new Rgb[ushort.MaxValue / 3 + 1]));
        Assert.Equal(LedProtocol.HeaderSize + ushort.MaxValue, LedProtocol.BuildDataPacket(new Rgb[ushort.MaxValue / 3]).Length);
    }
}

public class LedModelRegistryTests
{
    [Theory]
    [InlineData(1, LedStyle.AX120, "FROZEN_HORIZON_PRO", 0)]
    [InlineData(2, LedStyle.AX120, "FROZEN_MAGIC_PRO", 0)]
    [InlineData(3, LedStyle.AX120, "AX120_DIGITAL", 0)]
    [InlineData(16, LedStyle.PA120, "PA120_DIGITAL", 0)]
    [InlineData(23, LedStyle.PA120, "RK120_DIGITAL", 0)]
    [InlineData(31, LedStyle.PA120, "PA120_DIGITAL", 0)]
    [InlineData(32, LedStyle.AK120, "AK120_DIGITAL", 0)]
    [InlineData(48, LedStyle.LF8, "LF8", 0)]
    [InlineData(49, LedStyle.LF8, "LF10", 0)]
    [InlineData(80, LedStyle.LF12, "LF12", 0)]
    [InlineData(96, LedStyle.LF10, "LF10", 0)]
    [InlineData(112, LedStyle.LC2, "LC2", 0)]
    [InlineData(128, LedStyle.LC1, "LC1", 0)]
    [InlineData(129, LedStyle.LF11, "LF11", 1)]
    [InlineData(144, LedStyle.LF15, "LF15", 0)]
    [InlineData(160, LedStyle.LF13, "LF13", 0)]
    [InlineData(176, LedStyle.LF8, "LF25", 1)]
    [InlineData(208, LedStyle.CZ1, "CZ1", 0)]
    public void Pm_ResolvesToModel(int pm, LedStyle style, string code, int sub)
    {
        var m = LedModelRegistry.Resolve([0xDA, 0xDB, 0xDC, 0xDD], (byte)pm)!;
        Assert.Equal(style, m.Style);
        Assert.Equal(code, m.ModelCode);
        Assert.Equal(sub, m.StyleSub);
        Assert.Same(m, LedModelRegistry.ResolvePm((byte)pm));
    }

    [Fact]
    public void MagicQube_IsResolvedByHeaderFingerprint_DespiteSharingCz1Pm()
    {
        var m = LedModelRegistry.Resolve([0xDC, 0xDD, 0xAA, 0x01], 208)!;
        Assert.Equal(LedStyle.MagicQube, m.Style);
        Assert.Equal("MAGIC_QUBE", m.ModelCode);
        Assert.True(LedModelRegistry.IsFingerprintHeader([0xDC, 0xDD, 0xAA, 0x01]));
        Assert.False(LedModelRegistry.IsFingerprintHeader([0xDA, 0xDB, 0xDC, 0xDD]));
        Assert.False(LedModelRegistry.IsFingerprintHeader([0xDC, 0xDD, 0xAA]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(15)]
    [InlineData(33)]
    [InlineData(0x77)]
    [InlineData(255)]
    public void UnknownPm_IsNull(int pm)
    {
        Assert.Null(LedModelRegistry.Resolve([0xDA, 0xDB, 0xDC, 0xDD], (byte)pm));
        Assert.Null(LedModelRegistry.ResolvePm((byte)pm));
    }

    [Fact]
    public void ResolveModelCode_IsCaseInsensitive_AndHonoursStyle()
    {
        Assert.Equal(LedStyle.MagicQube, LedModelRegistry.ResolveModelCode("magic_qube")!.Style);
        // "LF10" exists twice (LF8 layout via PM 49 and LF10 layout via PM 96): the style disambiguates.
        Assert.Equal(LedStyle.LF10, LedModelRegistry.ResolveModelCode("LF10", LedStyle.LF10)!.Style);
        Assert.Equal(LedStyle.LF8, LedModelRegistry.ResolveModelCode("LF10", LedStyle.LF8)!.Style);
        Assert.Null(LedModelRegistry.ResolveModelCode("NOPE"));
        Assert.Null(LedModelRegistry.ResolveModelCode("LC1", LedStyle.PA120));
    }

    [Fact]
    public void Registry_IsComplete()
    {
        Assert.Equal(Enum.GetValues<LedStyle>().Order(), LedModelRegistry.Styles.Keys.Order());
        foreach (var (style, spec) in LedModelRegistry.Styles)
        {
            Assert.Equal(style, spec.Style);
            Assert.InRange(spec.LedCount, 1, 512);
        }
        var all = LedModelRegistry.AllModels.ToList();
        Assert.Equal(all.Count, all.Select(m => (m.ModelCode, m.Style, m.StyleSub)).Distinct().Count());
        // Every style can be selected manually.
        Assert.Equal(Enum.GetValues<LedStyle>().Order(), all.Select(m => m.Style).Distinct().Order());
    }
}

public class LedWireOrderTests
{
    [Theory]
    [InlineData(LedStyle.AX120)]
    [InlineData(LedStyle.CZ1)]
    [InlineData(LedStyle.LF13)]
    [InlineData(LedStyle.LF15)]
    [InlineData(LedStyle.MagicQube)]
    public void StylesWithoutTable_AreSentInLogicalOrder(LedStyle style)
    {
        Assert.Null(LedWireOrder.GetTable(style));
        var logical = Enumerable.Range(0, LedModelRegistry.Styles[style].LedCount).Select(i => new Rgb((byte)i, 0, 0)).ToArray();
        Assert.Equal(logical, LedWireOrder.ToWire(logical, style));
    }

    [Theory]
    [InlineData(LedStyle.PA120)]
    [InlineData(LedStyle.AK120)]
    [InlineData(LedStyle.LC1)]
    [InlineData(LedStyle.LF8)]
    [InlineData(LedStyle.LF12)]
    [InlineData(LedStyle.LF10)]
    [InlineData(LedStyle.LC2)]
    [InlineData(LedStyle.LF11)]
    public void Tables_OnlyReferenceLogicalLedsOfTheStyle(LedStyle style)
    {
        var table = LedWireOrder.GetTable(style)!;
        var count = LedModelRegistry.Styles[style].LedCount;
        Assert.All(table, i => Assert.InRange(i, 0, count - 1));

        var logical = Enumerable.Range(0, count).Select(i => new Rgb((byte)i, (byte)(i >> 8), 7)).ToArray();
        var wire = LedWireOrder.ToWire(logical, style);
        Assert.Equal(table.Count, wire.Length);
        for (var i = 0; i < wire.Length; i++) Assert.Equal(logical[table[i]], wire[i]);
    }

    [Fact]
    public void Pa120_KnownMapping()
    {
        // Physical LED 0 shows logical LED 1, physical 2 shows logical 15 (from the documented table).
        var logical = Enumerable.Range(0, 84).Select(i => new Rgb((byte)i, 0, 0)).ToArray();
        var wire = LedWireOrder.ToWire(logical, LedStyle.PA120);
        Assert.Equal(84, wire.Length);
        Assert.Equal(1, wire[0].R);
        Assert.Equal(0, wire[1].R);
        Assert.Equal(15, wire[2].R);
        Assert.Equal(3, wire[^1].R);
    }

    [Fact]
    public void MissingLogicalColors_BecomeBlack()
    {
        var wire = LedWireOrder.ToWire([new Rgb(9, 9, 9)], LedStyle.PA120);
        Assert.Equal(84, wire.Length);
        Assert.Equal(new Rgb(9, 9, 9), wire[1]);          // table[1] == 0
        Assert.Equal(Rgb.Black, wire[0]);                 // table[0] == 1, not provided
    }

    [Fact]
    public void Lf8Sub1_UsesItsOwnTable()
    {
        var sub0 = LedWireOrder.GetTable(LedStyle.LF8, 0)!;
        var sub1 = LedWireOrder.GetTable(LedStyle.LF8, 1)!;
        Assert.NotEqual(sub0, sub1);
        Assert.Same(sub0, LedWireOrder.GetTable(LedStyle.LF8, 7)); // unknown sub falls back to the base table
    }
}

public class SimulatedLedFirmwareTests
{
    public static TheoryData<LedStyle> AllStyles()
    {
        var d = new TheoryData<LedStyle>();
        foreach (var s in Enum.GetValues<LedStyle>()) d.Add(s);
        return d;
    }

    [Theory]
    [MemberData(nameof(AllStyles))]
    public void Handshake_IdentifiesEveryStyle(LedStyle style)
    {
        var fw = SimulatedLedFirmware.ForStyle(style);
        fw.Write(LedProtocol.BuildHandshakeReport(), 100);
        var buffer = new byte[64];
        var n = fw.Read(buffer, 100);
        Assert.Equal(64, n);
        var reply = LedProtocol.ParseHandshake(buffer.AsSpan(0, n))!;
        Assert.True(reply.LooksValid);
        var model = LedModelRegistry.Resolve(reply.Header, reply.Pm)!;
        Assert.Equal(style, model.Style);
    }

    [Fact]
    public void Handshake_IsAnsweredOncePerPowerCycle()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.PA120);
        var buffer = new byte[64];
        fw.Write(LedProtocol.BuildHandshakeReport(), 100);
        Assert.Equal(64, fw.Read(buffer, 100));
        fw.Write(LedProtocol.BuildHandshakeReport(), 100);
        Assert.Equal(0, fw.Read(buffer, 100));   // silent: already identified
        fw.Dispose();
        fw.Reopen();                               // reopening the handle does not reset the firmware
        fw.Write(LedProtocol.BuildHandshakeReport(), 100);
        Assert.Equal(0, fw.Read(buffer, 100));
        fw.PowerCycle();
        fw.Write(LedProtocol.BuildHandshakeReport(), 100);
        Assert.Equal(64, fw.Read(buffer, 100));
    }

    [Fact]
    public void Firmware_ReassemblesChunkedFrames()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.MagicQube);
        var colors = Enumerable.Range(0, 65).Select(i => new Rgb((byte)(i * 3), (byte)(255 - i), 128)).ToArray();
        Rgb[]? received = null;
        fw.FrameReceived += f => received = f;
        foreach (var r in LedProtocol.ToReports(LedProtocol.BuildDataPacket(colors))) fw.Write(r, 100);

        Assert.Equal(1, fw.FramesReceived);
        Assert.Equal(0, fw.FramingErrors);
        Assert.Equal(4, fw.ReportsWritten);
        Assert.Equal(colors.Select(c => new Rgb(LedProtocol.Scale(c.R), LedProtocol.Scale(c.G), LedProtocol.Scale(c.B))), fw.LastWireFrame!);
        Assert.Same(fw.LastWireFrame, received);
    }

    [Fact]
    public void Firmware_CountsFramingErrors()
    {
        var fw = new SimulatedLedFirmware(16);
        fw.Write(new byte[64], 100);                               // no magic
        var badCommand = LedProtocol.BuildHandshakeReport();
        badCommand[12] = 9;
        fw.Write(badCommand, 100);
        Assert.Throws<IOException>(() => fw.Write(new byte[63], 100)); // wrong report size
        Assert.Equal(3, fw.FramingErrors);
        Assert.Equal(0, fw.FramesReceived);
    }

    [Fact]
    public void Firmware_Unplugged_ThrowsDisconnected()
    {
        var fw = new SimulatedLedFirmware(16) { Unplugged = true };
        Assert.Throws<TCC.Core.Transport.DeviceDisconnectedException>(() => fw.Write(LedProtocol.BuildHandshakeReport(), 100));
        Assert.Throws<TCC.Core.Transport.DeviceDisconnectedException>(() => fw.Read(new byte[64], 100));
        fw.Unplugged = false;
        fw.Dispose();
        Assert.Throws<ObjectDisposedException>(() => fw.Read(new byte[64], 100));
    }
}
