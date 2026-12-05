using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using TCC.Usb.Native;

namespace TCC.Usb;

public sealed record UsbEndpointInfo(byte Address, byte Attributes, ushort MaxPacketSize, byte Interval)
{
    public bool IsIn => (Address & 0x80) != 0;
    public int Number => Address & 0x0F;
    public string TransferType => (Attributes & 0x3) switch { 0 => "Control", 1 => "Isochronous", 2 => "Bulk", _ => "Interrupt" };
    public override string ToString() => $"EP 0x{Address:X2} {(IsIn ? "IN " : "OUT")} {TransferType}, max packet {MaxPacketSize}, interval {Interval}";
}

public sealed record UsbInterfaceInfo(
    byte Number, byte AlternateSetting, byte Class, byte SubClass, byte Protocol, string? Name,
    IReadOnlyList<UsbEndpointInfo> Endpoints, ushort? HidReportDescriptorLength)
{
    public string ClassName => Class switch
    {
        0x01 => "Audio", 0x02 => "CDC", 0x03 => "HID", 0x07 => "Printer", 0x08 => "Mass Storage", 0x09 => "Hub",
        0x0A => "CDC Data", 0x0E => "Video", 0xE0 => "Wireless", 0xEF => "Miscellaneous", 0xFE => "Application", 0xFF => "Vendor Specific",
        _ => $"0x{Class:X2}",
    };
}

public sealed record UsbDescriptorInfo(
    ushort UsbVersion, byte DeviceClass, byte DeviceSubClass, byte DeviceProtocol, byte MaxPacketSize0,
    ushort Vid, ushort Pid, ushort DeviceRelease, string? Manufacturer, string? Product, string? SerialNumber,
    byte ConfigurationCount, string Speed, byte? MaxPowerUnits, IReadOnlyList<UsbInterfaceInfo> Interfaces)
{
    public string UsbVersionText
    {
        get
        {
            var minor = (UsbVersion >> 4) & 0xF;
            var sub = UsbVersion & 0xF;
            return sub > 0 ? $"{UsbVersion >> 8:X}.{minor:X}{sub:X}" : $"{UsbVersion >> 8:X}.{minor:X}";
        }
    }
    public int? MaxPowerMilliamps => MaxPowerUnits * 2;
}

/// <summary>
/// Reads USB descriptors for an already-enumerated device through its parent hub (the technique used by USBView).
/// Only standard GET_DESCRIPTOR requests are issued, identical to what Windows sends during enumeration.
/// </summary>
public static unsafe class UsbDescriptorReader
{
    private const uint IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX = 0x220448;
    private const uint IOCTL_USB_GET_DESCRIPTOR_FROM_NODE_CONNECTION = 0x220410;
    private const int ConnectionInfoHeaderSize = 35;
    private const int DescriptorRequestHeaderSize = 12;

    /// <summary>Returns descriptors for a USB device instance id ("USB\VID_...\..."), or an error description.</summary>
    public static (UsbDescriptorInfo? Info, string? Error) Read(string usbInstanceId)
    {
        try
        {
            var props = Pnp.GetProperties(usbInstanceId);
            if (!props.Present) return (null, "Device not present");
            if (props.Address is not { } port) return (null, "Hub port number unavailable");
            if (props.ParentInstanceId is null) return (null, "Parent hub unknown");

            // A composite device's interfaces are children of the composite parent; the parent hub is one level up.
            var hubPath = Pnp.GetInterfacePaths(InterfaceGuids.UsbHub, props.ParentInstanceId).FirstOrDefault();
            if (hubPath is null) return (null, $"Parent '{props.ParentInstanceId}' is not a USB hub");

            using var hub = Kernel32.CreateFile(hubPath, Kernel32.GENERIC_WRITE, Kernel32.FILE_SHARE_WRITE, 0, Kernel32.OPEN_EXISTING, 0, 0);
            if (hub.IsInvalid) return (null, $"Cannot open hub (Win32 error {Marshal.GetLastPInvokeError()})");

            // 1) Connection information (cached device descriptor + speed). No bus traffic.
            var info = new byte[ConnectionInfoHeaderSize + 32 * 11];
            BinaryPrimitives.WriteUInt32LittleEndian(info, port);
            fixed (byte* p = info)
            {
                if (!Kernel32.DeviceIoControl(hub, IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX, p, (uint)info.Length, p,
                        (uint)info.Length, out _, null))
                    return (null, $"Connection query failed (Win32 error {Marshal.GetLastPInvokeError()})");
            }

            var dd = info.AsSpan(4, 18);
            var speed = info[4 + 18 + 1] switch { 0 => "Low (1.5 Mbit/s)", 1 => "Full (12 Mbit/s)", 2 => "High (480 Mbit/s)", 3 => "Super (5 Gbit/s)", var s => $"Unknown ({s})" };
            byte iManufacturer = dd[14], iProduct = dd[15], iSerial = dd[16];

            // 2) Configuration descriptor (standard request).
            var config = GetDescriptor(hub, port, 2, 0, 0, 9);
            var interfaces = new List<UsbInterfaceInfo>();
            byte? maxPower = null;
            if (config is { Length: >= 9 })
            {
                var total = BinaryPrimitives.ReadUInt16LittleEndian(config.AsSpan(2));
                var full = GetDescriptor(hub, port, 2, 0, 0, total) ?? config;
                maxPower = full[8];
                interfaces = ParseConfiguration(full, idx => idx == 0 ? null : GetString(hub, port, idx));
            }

            return (new UsbDescriptorInfo(
                BinaryPrimitives.ReadUInt16LittleEndian(dd[2..]), dd[4], dd[5], dd[6], dd[7],
                BinaryPrimitives.ReadUInt16LittleEndian(dd[8..]), BinaryPrimitives.ReadUInt16LittleEndian(dd[10..]),
                BinaryPrimitives.ReadUInt16LittleEndian(dd[12..]),
                iManufacturer == 0 ? null : GetString(hub, port, iManufacturer),
                iProduct == 0 ? null : GetString(hub, port, iProduct),
                iSerial == 0 ? null : GetString(hub, port, iSerial),
                dd[17], speed, maxPower, interfaces), null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>Parses a full configuration descriptor blob. Public for unit testing.</summary>
    public static List<UsbInterfaceInfo> ParseConfiguration(ReadOnlySpan<byte> blob, Func<byte, string?>? stringLookup = null)
    {
        var result = new List<UsbInterfaceInfo>();
        byte number = 0, alt = 0, cls = 0, sub = 0, proto = 0, nameIndex = 0;
        ushort? hidReportLength = null;
        List<UsbEndpointInfo>? endpoints = null;

        void Flush()
        {
            if (endpoints is null) return;
            result.Add(new UsbInterfaceInfo(number, alt, cls, sub, proto, stringLookup?.Invoke(nameIndex), endpoints, hidReportLength));
            endpoints = null;
            hidReportLength = null;
        }

        var offset = 0;
        while (offset + 2 <= blob.Length)
        {
            int length = blob[offset], type = blob[offset + 1];
            if (length < 2 || offset + length > blob.Length) break;
            var d = blob.Slice(offset, length);
            switch (type)
            {
                case 4 when length >= 9: // interface
                    Flush();
                    number = d[2]; alt = d[3]; cls = d[5]; sub = d[6]; proto = d[7]; nameIndex = d[8];
                    endpoints = [];
                    break;
                case 5 when length >= 7 && endpoints is not null: // endpoint
                    endpoints.Add(new UsbEndpointInfo(d[2], d[3], BinaryPrimitives.ReadUInt16LittleEndian(d[4..]), d[6]));
                    break;
                case 0x21 when length >= 9 && cls == 3: // HID class descriptor
                    hidReportLength = BinaryPrimitives.ReadUInt16LittleEndian(d[7..]);
                    break;
            }
            offset += length;
        }
        Flush();
        return result;
    }

    private static string? GetString(Microsoft.Win32.SafeHandles.SafeFileHandle hub, uint port, byte index)
    {
        var data = GetDescriptor(hub, port, 3, index, 0x0409, 255);
        if (data is not { Length: > 2 } || data[1] != 3) return null;
        var len = Math.Min(data[0], data.Length);
        return Encoding.Unicode.GetString(data, 2, len - 2).TrimEnd('\0').Trim();
    }

    private static byte[]? GetDescriptor(Microsoft.Win32.SafeHandles.SafeFileHandle hub, uint port, byte type, byte index,
        ushort langId, ushort length)
    {
        var buffer = new byte[DescriptorRequestHeaderSize + length];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, port);
        buffer[4] = 0x80; // bmRequest: device-to-host, standard, device
        buffer[5] = 6;    // GET_DESCRIPTOR
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6), (ushort)((type << 8) | index));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8), langId);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10), length);
        fixed (byte* p = buffer)
        {
            if (!Kernel32.DeviceIoControl(hub, IOCTL_USB_GET_DESCRIPTOR_FROM_NODE_CONNECTION, p, (uint)buffer.Length, p,
                    (uint)buffer.Length, out var returned, null))
                return null;
            var dataLength = (int)returned - DescriptorRequestHeaderSize;
            return dataLength <= 0 ? null : buffer.AsSpan(DescriptorRequestHeaderSize, dataLength).ToArray();
        }
    }
}
