namespace TCC.Core.Devices;

/// <summary>One row of the known-device catalog.</summary>
public sealed record KnownDeviceEntry(
    UsbId Id,
    DeviceFamily Family,
    TransportKind Transport,
    string VendorLabel,
    IReadOnlyList<string> KnownProducts,
    SupportLevel Support,
    string Notes)
{
    public bool IsLcd => Family is DeviceFamily.ScsiLcd or DeviceFamily.HidLcdType2 or DeviceFamily.HidLcdType3
        or DeviceFamily.BulkLcd or DeviceFamily.LyBulkLcd;

    public bool IsLed => Family == DeviceFamily.HidLed;
}

/// <summary>
/// Catalog of Thermalright USB identifiers. Sources: the TRCC Linux project's reverse-engineering
/// documentation (GPL-3.0, https://github.com/Lexonight1/thermalright-trcc-linux) and observation of the
/// original Windows TRCC driver bindings.
/// </summary>
public static class KnownDevices
{
    /// <summary>Vendor ids under which Thermalright hardware has been seen. Matching a VID alone is NOT identification.</summary>
    public static readonly IReadOnlySet<ushort> CandidateVendorIds = new HashSet<ushort> { 0x0416, 0x0418, 0x87CD, 0x87AD, 0x0402 };

    /// <summary>
    /// LED models whose identification handshake and frame transfer were exercised against real hardware during
    /// development. Every other model on 0416:8001 is implemented from documentation only.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> HardwareVerifiedLedModels = new Dictionary<string, string>
    {
        ["MAGIC_QUBE"] = "Verified 2026-12-05 on real hardware: handshake (header DCDDAA01, PM 0xD0), cached re-identification, " +
                         "65-LED frame streaming (0 errors) and live segment pages; LED output visually confirmed correct by the owner.",
    };

    public static readonly IReadOnlyList<KnownDeviceEntry> All =
    [
        new(new UsbId(0x0416, 0x8001), DeviceFamily.HidLed, TransportKind.Hid, "Winbond / WCH LED controller",
            ["PA120 DIGITAL", "AX120 DIGITAL", "AK120 DIGITAL", "Phantom Spirit 120 Digital EVO", "Assassin X 120R Digital ARGB",
             "Peerless Assassin 120 Digital ARGB White", "HR10 2280 PRO Digital", "Frozen Horizon/Magic PRO", "LC/LF series", "Magic Qube"],
            SupportLevel.ImplementedUnverified,
            "64-byte HID reports. Exact model is resolved from the PM byte of a one-shot-per-power-cycle handshake."),

        new(new UsbId(0x87CD, 0x70DB), DeviceFamily.ScsiLcd, TransportKind.Scsi, "Thermalright LCD (USB mass storage)",
            ["FROZEN VISION V2", "CORE VISION", "ELITE VISION", "FROZEN WARFRAME"],
            SupportLevel.ImplementedUnverified, "SCSI pass-through, RGB565 frames. Panel resolution comes from a poll response."),

        new(new UsbId(0x0402, 0x3922), DeviceFamily.ScsiLcd, TransportKind.Scsi, "ALi LCD (USB mass storage)",
            ["FROZEN WARFRAME", "FROZEN WARFRAME 360", "FROZEN WARFRAME SE", "ELITE VISION 360"],
            SupportLevel.ImplementedUnverified, "SCSI pass-through, RGB565 frames."),

        new(new UsbId(0x0416, 0x5302), DeviceFamily.HidLcdType2, TransportKind.WinUsb, "Winbond USBDISPLAY",
            ["Trofeo Vision LCD", "AS120 VISION", "BA120 VISION", "FROZEN WARFRAME PRO", "ELITE VISION", "LC5"],
            SupportLevel.ImplementedUnverified, "DA/DB/DC/DD handshake, RGB565 frames with 20-byte header, 512-byte aligned. Requires WinUSB binding."),

        new(new UsbId(0x0416, 0x5406), DeviceFamily.HidLcdType3, TransportKind.WinUsb, "Winbond / ALi LCD Display",
            ["Elite Vision 360 ARGB", "Frozen Warframe 360 Pro"],
            SupportLevel.ImplementedUnverified, "F5 handshake (1040 bytes), fixed-size frames with 16-byte ACK. Requires WinUSB binding."),

        new(new UsbId(0x0418, 0x5303), DeviceFamily.HidLcdType3, TransportKind.WinUsb, "AST LCD Display",
            ["TARAN ARMS"], SupportLevel.ImplementedUnverified, "F5 protocol."),

        new(new UsbId(0x0418, 0x5304), DeviceFamily.HidLcdType3, TransportKind.WinUsb, "AST LCD Display",
            ["TARAN ARMS"], SupportLevel.ImplementedUnverified, "F5 protocol."),

        new(new UsbId(0x87AD, 0x70DB), DeviceFamily.BulkLcd, TransportKind.WinUsb, "ChiZhu Tech bulk LCD",
            ["GrandVision 360 AIO", "Mjolnir Vision 360", "Wonder Vision Pro 360", "Frozen Warframe Pro", "Phantom Spirit 120 Vision EVO"],
            SupportLevel.NotImplemented, "Raw bulk protocol. Not implemented: no documentation verified by this project yet."),

        new(new UsbId(0x0416, 0x5408), DeviceFamily.LyBulkLcd, TransportKind.WinUsb, "Winbond USBDISPLAY (LY)",
            ["Trofeo Vision 9.16 LCD"], SupportLevel.ImplementedUnverified, "LY chunked bulk: 16-byte chunk headers, 496-byte payload."),

        new(new UsbId(0x0416, 0x5409), DeviceFamily.LyBulkLcd, TransportKind.WinUsb, "Winbond USBDISPLAY (LY1)",
            ["Trofeo Vision 9.16 LCD (LY1)"], SupportLevel.ImplementedUnverified, "LY1 chunked bulk variant."),
    ];

    private static readonly Dictionary<UsbId, KnownDeviceEntry> ById = All.ToDictionary(e => e.Id);

    public static KnownDeviceEntry? Find(UsbId id) => ById.GetValueOrDefault(id);

    public static bool IsCandidateVendor(ushort vid) => CandidateVendorIds.Contains(vid);
}
