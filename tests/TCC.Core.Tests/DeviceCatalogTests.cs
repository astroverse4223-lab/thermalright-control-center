using TCC.Core.Devices;
using TCC.Protocols.Led;

namespace TCC.Core.Tests;

public class UsbIdTests
{
    [Theory]
    [InlineData("0416:8001")]
    [InlineData(" 0416 : 8001 ")]
    [InlineData("0x0416:0x8001")]
    [InlineData("VID_0416&PID_8001")]
    [InlineData("vid_0416&pid_8001")]
    [InlineData(@"USB\VID_0416&PID_8001\5&2C6D3F5&0&3")]
    [InlineData(@"USB\VID_0416&PID_8001&MI_00\6&1A2B3C&0&0000")]
    [InlineData(@"\\?\hid#vid_0416&pid_8001#7&2a3b4c5d&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}")]
    public void TryParse_AcceptsKnownForms(string text)
    {
        Assert.True(UsbId.TryParse(text, out var id));
        Assert.Equal(new UsbId(0x0416, 0x8001), id);
        Assert.Equal(id, UsbId.Parse(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0416-8001")]
    [InlineData("416:8001")]
    [InlineData("0416:80011")]
    [InlineData("VID_0416")]
    [InlineData("hello")]
    public void TryParse_RejectsInvalid(string? text)
    {
        Assert.False(UsbId.TryParse(text, out var id));
        Assert.Equal(default, id);
    }

    [Fact]
    public void Parse_Invalid_Throws() => Assert.Throws<FormatException>(() => UsbId.Parse("nope"));

    [Fact]
    public void ToString_IsUppercaseColonForm_AndRoundTrips()
    {
        var id = new UsbId(0x87cd, 0x70db);
        Assert.Equal("87CD:70DB", id.ToString());
        Assert.Equal(id, UsbId.Parse(id.ToString()));
    }
}

public class KnownDevicesTests
{
    [Fact]
    public void LedController_IsCatalogued_AsHidLed()
    {
        var e = KnownDevices.Find(new UsbId(0x0416, 0x8001));
        Assert.NotNull(e);
        Assert.Equal(DeviceFamily.HidLed, e.Family);
        Assert.Equal(TransportKind.Hid, e.Transport);
        Assert.True(e.IsLed);
        Assert.False(e.IsLcd);
        Assert.Contains("Magic Qube", e.KnownProducts);
    }

    [Theory]
    [InlineData(0x87CD, 0x70DB, DeviceFamily.ScsiLcd, TransportKind.Scsi)]
    [InlineData(0x0402, 0x3922, DeviceFamily.ScsiLcd, TransportKind.Scsi)]
    [InlineData(0x0416, 0x5302, DeviceFamily.HidLcdType2, TransportKind.WinUsb)]
    [InlineData(0x0416, 0x5406, DeviceFamily.HidLcdType3, TransportKind.WinUsb)]
    [InlineData(0x0418, 0x5303, DeviceFamily.HidLcdType3, TransportKind.WinUsb)]
    [InlineData(0x0418, 0x5304, DeviceFamily.HidLcdType3, TransportKind.WinUsb)]
    [InlineData(0x87AD, 0x70DB, DeviceFamily.BulkLcd, TransportKind.WinUsb)]
    [InlineData(0x0416, 0x5408, DeviceFamily.LyBulkLcd, TransportKind.WinUsb)]
    [InlineData(0x0416, 0x5409, DeviceFamily.LyBulkLcd, TransportKind.WinUsb)]
    public void LcdIds_AreCatalogued(int vid, int pid, DeviceFamily family, TransportKind transport)
    {
        var e = KnownDevices.Find(new UsbId((ushort)vid, (ushort)pid));
        Assert.NotNull(e);
        Assert.Equal(family, e.Family);
        Assert.Equal(transport, e.Transport);
        Assert.True(e.IsLcd);
        Assert.False(e.IsLed);
    }

    [Fact]
    public void UnknownIds_AreNotFound()
    {
        Assert.Null(KnownDevices.Find(new UsbId(0x0416, 0x0001)));   // candidate vendor, unknown product
        Assert.Null(KnownDevices.Find(new UsbId(0x046D, 0xC52B)));   // unrelated vendor
    }

    [Fact]
    public void Catalog_IsConsistent()
    {
        Assert.Equal(KnownDevices.All.Count, KnownDevices.All.Select(e => e.Id).Distinct().Count());
        foreach (var e in KnownDevices.All)
        {
            Assert.True(KnownDevices.IsCandidateVendor(e.Id.Vid), $"{e.Id} vendor is not a candidate vendor");
            Assert.NotEqual(DeviceFamily.Unknown, e.Family);
            Assert.NotEqual(TransportKind.Unknown, e.Transport);
            Assert.NotEmpty(e.KnownProducts);
            Assert.False(string.IsNullOrWhiteSpace(e.Notes));
            Assert.Same(e, KnownDevices.Find(e.Id));
        }
        Assert.False(KnownDevices.IsCandidateVendor(0x046D));
    }

    [Fact]
    public void HardwareVerifiedLedModels_ReferToRegisteredModels()
    {
        foreach (var code in KnownDevices.HardwareVerifiedLedModels.Keys)
            Assert.NotNull(LedModelRegistry.ResolveModelCode(code));
    }

    [Fact]
    public void DeviceIdentity_Describe_LabelsSimulatedDevices()
    {
        var real = new DeviceIdentity("k", new UsbId(1, 2), DeviceFamily.HidLed, "Cooler", null, null, null, false);
        Assert.Equal("Cooler", real.Describe());
        Assert.Equal("Cooler (simulated)", (real with { IsSimulated = true }).Describe());
    }
}
