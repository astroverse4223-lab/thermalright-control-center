using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TCC.Core.Devices;
using TCC.Usb;

namespace TCC.DeviceDiscovery;

public sealed record ScanOptions
{
    /// <summary>Read configuration descriptors (interfaces / endpoints) through the parent hub.</summary>
    public bool ReadDescriptors { get; init; } = true;

    /// <summary>Include devices whose vendor id matches but whose product id is unknown.</summary>
    public bool IncludeUnknownProducts { get; init; } = true;
}

/// <summary>Scans the Windows device tree for Thermalright hardware. PASSIVE: no vendor command is ever sent.</summary>
public interface IDeviceScanner
{
    IReadOnlyList<DiscoveredDevice> Scan(ScanOptions? options = null);
}

public sealed class DeviceScanner(ILogger<DeviceScanner>? logger = null) : IDeviceScanner
{
    private readonly ILogger _log = logger ?? NullLogger<DeviceScanner>.Instance;

    public IReadOnlyList<DiscoveredDevice> Scan(ScanOptions? options = null)
    {
        options ??= new ScanOptions();
        var hid = HidEnumerator.Enumerate(id => KnownDevices.IsCandidateVendor(id.Vid));
        var usbIds = Pnp.GetPresentDeviceIds("USB");
        var results = new List<DiscoveredDevice>();

        foreach (var instanceId in usbIds)
        {
            // Interface functions of composite devices ("...&MI_00") are folded into their parent below.
            if (instanceId.Contains("&MI_", StringComparison.OrdinalIgnoreCase)) continue;
            if (!UsbId.TryParse(instanceId, out var usbId) || !KnownDevices.IsCandidateVendor(usbId.Vid)) continue;

            var catalog = KnownDevices.Find(usbId);
            if (catalog is null && !options.IncludeUnknownProducts) continue;

            try
            {
                results.Add(Describe(instanceId, usbId, catalog, hid, options));
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to describe {InstanceId}", instanceId);
            }
        }

        // Stable keys: "VID:PID" for a single unit, "VID:PID#n" when several identical units are present.
        var keyed = results
            .GroupBy(d => d.UsbId)
            .SelectMany(g => g.Count() == 1
                ? g.Select(d => d with { Key = d.UsbId.ToString() })
                : g.OrderBy(d => d.Location, StringComparer.Ordinal).Select((d, i) => d with { Key = $"{d.UsbId}#{i + 1}" }))
            .OrderByDescending(d => d.Confidence)
            .ThenBy(d => d.Key, StringComparer.Ordinal)
            .ToList();

        _log.LogInformation("Device scan found {Count} Thermalright candidate(s): {Keys}", keyed.Count,
            string.Join(", ", keyed.Select(d => $"{d.Key} [{d.Confidence}]")));
        return keyed;
    }

    private static DiscoveredDevice Describe(string instanceId, UsbId usbId, KnownDeviceEntry? catalog,
        IReadOnlyList<HidDeviceInfo> allHid, ScanOptions options)
    {
        var pnp = Pnp.GetProperties(instanceId);

        // Interface functions: for a composite device they are separate child nodes ("&MI_xx").
        var functions = pnp.Children
            .Where(c => c.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
            .Select(Pnp.GetProperties)
            .ToList();
        var ownerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { instanceId };
        foreach (var f in functions) ownerIds.Add(f.InstanceId);

        var collections = allHid.Where(h => h.UsbInstanceId is not null && ownerIds.Contains(h.UsbInstanceId)).ToList();

        UsbDescriptorInfo? descriptors = null;
        string? descriptorError = null;
        if (options.ReadDescriptors)
            (descriptors, descriptorError) = UsbDescriptorReader.Read(instanceId);

        var service = pnp.Service ?? "";
        var warnings = new List<string>();
        var (suitable, driverNote) = EvaluateDriver(catalog, service, functions);
        HidDeviceInfo? control = null;
        DetectionConfidence confidence;
        string reason;

        if (catalog is null)
        {
            confidence = DetectionConfidence.Low;
            reason = $"Vendor 0x{usbId.Vid:X4} is used by Thermalright, but product 0x{usbId.Pid:X4} is not in the catalog. " +
                     "Many unrelated devices share this vendor id.";
            warnings.Add("Unknown product: no commands will be sent to this device.");
        }
        else if (catalog.Family == DeviceFamily.HidLed)
        {
            control = collections.FirstOrDefault(h => h.Capabilities is { UsagePage: >= 0xFF00, OutputReportLength: 65, InputReportLength: 65 });
            if (control is not null && suitable)
            {
                confidence = DetectionConfidence.High;
                reason = "Known LED controller id with a vendor-defined HID collection using 64-byte input/output reports.";
            }
            else
            {
                confidence = DetectionConfidence.Medium;
                reason = control is null
                    ? "Known id, but no HID collection with the expected 64-byte vendor reports was found."
                    : "Known id, but the expected HID driver is not bound.";
                warnings.Add("Interface shape differs from the documented LED controller; control is disabled.");
            }
        }
        else
        {
            confidence = suitable ? DetectionConfidence.High : DetectionConfidence.Medium;
            reason = suitable ? $"Known {catalog.Family} id with a suitable driver." : $"Known {catalog.Family} id; {driverNote}";
            if (catalog.Support != SupportLevel.HardwareVerified)
                warnings.Add($"{catalog.Family} support is {Describe(catalog.Support)}.");
        }

        if (pnp.ProblemCode != 0)
            warnings.Add($"Windows reports device problem code {pnp.ProblemCode}.");

        return new DiscoveredDevice
        {
            Key = usbId.ToString(),
            UsbId = usbId,
            UsbInstanceId = instanceId,
            Pnp = pnp,
            Catalog = catalog,
            HidCollections = collections,
            InterfaceFunctions = functions,
            Descriptors = descriptors,
            DescriptorError = descriptorError,
            Confidence = confidence,
            ConfidenceReason = reason,
            DriverService = service,
            DriverSuitable = suitable,
            DriverNote = driverNote,
            Warnings = warnings,
            ControlCollection = control,
        };
    }

    internal static string Describe(SupportLevel level) => level switch
    {
        SupportLevel.HardwareVerified => "verified on hardware",
        SupportLevel.ImplementedUnverified => "implemented from documentation but not yet verified on hardware",
        _ => "not implemented",
    };

    private static (bool Suitable, string Note) EvaluateDriver(KnownDeviceEntry? catalog, string service,
        IReadOnlyList<PnpDeviceProperties> functions)
    {
        var services = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { service };
        foreach (var f in functions) if (f.Service is { } s) services.Add(s);

        if (catalog is null) return (false, $"Driver '{service}' (device not recognised).");

        return catalog.Transport switch
        {
            TransportKind.Hid => services.Contains("HidUsb")
                ? (true, "Windows inbox HID driver (HidUsb). No extra driver needed.")
                : (false, $"Expected the Windows HID driver (HidUsb) but found '{string.Join(", ", services)}'."),
            TransportKind.Scsi => services.Contains("USBSTOR") || services.Contains("UASPStor")
                ? (true, "Windows USB mass-storage driver. No extra driver needed.")
                : (false, $"Expected USBSTOR/UASPStor but found '{string.Join(", ", services)}'."),
            TransportKind.WinUsb => services.Contains("WinUSB") || services.Contains("libusbK") || services.Contains("libusb0")
                ? (true, $"Generic USB driver bound ({string.Join(", ", services)}).")
                : (false, $"This device needs a WinUSB driver binding (the original TRCC installs one). Found '{string.Join(", ", services)}'."),
            _ => (false, "Unknown transport."),
        };
    }
}
