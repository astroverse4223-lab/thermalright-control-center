using TCC.Core.Devices;
using TCC.Usb;

namespace TCC.DeviceDiscovery;

public enum DetectionConfidence
{
    /// <summary>Not a Thermalright candidate.</summary>
    None = 0,
    /// <summary>Vendor id matches a vendor Thermalright uses, product id unknown. Never controlled.</summary>
    Low = 1,
    /// <summary>Known VID:PID, but the expected interface/driver is missing or unexpected.</summary>
    Medium = 2,
    /// <summary>Known VID:PID with the expected interface shape and driver.</summary>
    High = 3,
    /// <summary>High, plus the device answered its documented identification handshake.</summary>
    Confirmed = 4,
}

/// <summary>A device found by the passive scanner. Building one never sends data to the device.</summary>
public sealed record DiscoveredDevice
{
    public required string Key { get; init; }
    public required UsbId UsbId { get; init; }
    public required string UsbInstanceId { get; init; }
    public required PnpDeviceProperties Pnp { get; init; }
    public KnownDeviceEntry? Catalog { get; init; }
    public IReadOnlyList<HidDeviceInfo> HidCollections { get; init; } = [];
    public IReadOnlyList<PnpDeviceProperties> InterfaceFunctions { get; init; } = [];
    public UsbDescriptorInfo? Descriptors { get; init; }
    public string? DescriptorError { get; init; }
    public DetectionConfidence Confidence { get; init; }
    public string ConfidenceReason { get; init; } = "";
    public string DriverService { get; init; } = "";
    public bool DriverSuitable { get; init; }
    public string DriverNote { get; init; } = "";
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>HID collection used for control (vendor usage page, data-sized output report), when applicable.</summary>
    public HidDeviceInfo? ControlCollection { get; init; }

    public DeviceFamily Family => Catalog?.Family ?? DeviceFamily.Unknown;

    /// <summary>Only devices with High confidence may receive their documented identification handshake.</summary>
    public bool MayHandshake => Confidence >= DetectionConfidence.High && Catalog is { Support: not SupportLevel.NotImplemented };

    public string DisplayName => Catalog is null
        ? Pnp.BusReportedDescription ?? Pnp.DisplayName
        : Catalog.Family switch
        {
            DeviceFamily.HidLed => "Thermalright LED / Digital display controller",
            _ => $"Thermalright LCD ({Catalog.VendorLabel})",
        };

    /// <summary>A short, stable location string used to tell identical devices apart.</summary>
    public string Location => Pnp.LocationPaths.FirstOrDefault() ?? Pnp.LocationInfo ?? UsbInstanceId;

    /// <summary>Key under which an LED controller's one-shot handshake result is cached (shared by app and tools).</summary>
    public string ProbeCacheKey => $"{UsbId.Vid:x4}_{UsbId.Pid:x4}_{Location}";
}
