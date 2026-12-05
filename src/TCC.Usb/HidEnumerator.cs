using Microsoft.Win32.SafeHandles;
using TCC.Core.Devices;
using TCC.Usb.Native;

namespace TCC.Usb;

/// <summary>HID capabilities as reported by the Windows HID class driver (parsed from the report descriptor host-side).</summary>
public sealed record HidCapabilities(
    ushort UsagePage,
    ushort Usage,
    int InputReportLength,
    int OutputReportLength,
    int FeatureReportLength,
    int InputBuffers);

/// <summary>One HID top-level collection.</summary>
public sealed record HidDeviceInfo(
    string DevicePath,
    string? InstanceId,
    string? UsbInstanceId,
    UsbId UsbId,
    ushort ReleaseNumber,
    string? Manufacturer,
    string? Product,
    string? SerialNumber,
    HidCapabilities? Capabilities,
    string? OpenError);

/// <summary>Enumerates HID collections. Opens handles with ZERO access rights, which allows reading attributes,
/// strings and capabilities without exchanging data reports with the device.</summary>
public static unsafe class HidEnumerator
{
    public static IReadOnlyList<HidDeviceInfo> Enumerate(Func<UsbId, bool>? filter = null)
    {
        var result = new List<HidDeviceInfo>();
        foreach (var path in Pnp.GetInterfacePaths(InterfaceGuids.Hid))
        {
            if (!UsbId.TryParse(path, out var idFromPath)) continue; // non-USB HID (I2C, Bluetooth LE, ...)
            if (filter is not null && !filter(idFromPath)) continue;
            result.Add(Describe(path, idFromPath));
        }
        return result;
    }

    public static HidDeviceInfo Describe(string path, UsbId idFromPath)
    {
        var instanceId = Pnp.GetInterfaceInstanceId(path);
        var usbInstanceId = instanceId is null ? null : Pnp.GetParentInstanceId(instanceId);

        using var handle = Kernel32.CreateFile(path, 0, Kernel32.FILE_SHARE_READ | Kernel32.FILE_SHARE_WRITE, 0,
            Kernel32.OPEN_EXISTING, 0, 0);
        if (handle.IsInvalid)
        {
            var err = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            return new HidDeviceInfo(path, instanceId, usbInstanceId, idFromPath, 0, null, null, null, null,
                $"Cannot open for query (Win32 error {err})");
        }

        var attrs = new HIDD_ATTRIBUTES { Size = (uint)sizeof(HIDD_ATTRIBUTES) };
        var id = idFromPath;
        ushort release = 0;
        if (Hid.HidD_GetAttributes(handle, ref attrs))
        {
            id = new UsbId(attrs.VendorID, attrs.ProductID);
            release = attrs.VersionNumber;
        }

        return new HidDeviceInfo(path, instanceId, usbInstanceId, id, release,
            ReadString(handle, &Hid.HidD_GetManufacturerString),
            ReadString(handle, &Hid.HidD_GetProductString),
            ReadString(handle, &Hid.HidD_GetSerialNumberString),
            ReadCaps(handle), null);
    }

    internal static HidCapabilities? ReadCaps(SafeFileHandle handle)
    {
        if (!Hid.HidD_GetPreparsedData(handle, out var preparsed)) return null;
        try
        {
            if (Hid.HidP_GetCaps(preparsed, out var caps) != Hid.HIDP_STATUS_SUCCESS) return null;
            Hid.HidD_GetNumInputBuffers(handle, out var buffers);
            return new HidCapabilities(caps.UsagePage, caps.Usage, caps.InputReportByteLength, caps.OutputReportByteLength,
                caps.FeatureReportByteLength, (int)buffers);
        }
        finally
        {
            Hid.HidD_FreePreparsedData(preparsed);
        }
    }

    private static string? ReadString(SafeFileHandle handle, delegate* managed<SafeFileHandle, char*, uint, bool> getter)
    {
        // HID strings are at most 126 UTF-16 characters (USB string descriptor limit).
        var buffer = stackalloc char[256];
        if (!getter(handle, buffer, 512)) return null;
        var s = new string(buffer).Trim();
        return s.Length == 0 ? null : s;
    }
}
