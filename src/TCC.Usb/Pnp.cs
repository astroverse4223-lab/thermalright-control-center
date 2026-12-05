using System.Text;
using TCC.Usb.Native;

namespace TCC.Usb;

/// <summary>Read-only access to the Windows Plug and Play device tree (CfgMgr32). Never sends anything to devices.</summary>
public static unsafe class Pnp
{
    /// <summary>Instance ids of all PRESENT devices enumerated by the given bus enumerator (e.g. "USB", "HID").</summary>
    public static IReadOnlyList<string> GetPresentDeviceIds(string enumerator)
    {
        fixed (char* filter = enumerator)
        {
            const uint flags = CfgMgr32.CM_GETIDLIST_FILTER_ENUMERATOR | CfgMgr32.CM_GETIDLIST_FILTER_PRESENT;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                if (CfgMgr32.CM_Get_Device_ID_List_Size(out var len, filter, flags) != CfgMgr32.CR_SUCCESS || len == 0) return [];
                var buffer = new char[len];
                fixed (char* b = buffer)
                {
                    var cr = CfgMgr32.CM_Get_Device_ID_List(filter, b, len, flags);
                    if (cr == CfgMgr32.CR_BUFFER_SMALL) continue; // list changed between calls
                    if (cr != CfgMgr32.CR_SUCCESS) return [];
                }
                return SplitMultiSz(buffer);
            }
            return [];
        }
    }

    /// <summary>Device interface paths for a class GUID, optionally restricted to one device instance.</summary>
    public static IReadOnlyList<string> GetInterfacePaths(Guid interfaceClass, string? deviceInstanceId = null)
    {
        fixed (char* id = deviceInstanceId)
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                if (CfgMgr32.CM_Get_Device_Interface_List_Size(out var len, interfaceClass, id,
                        CfgMgr32.CM_GET_DEVICE_INTERFACE_LIST_PRESENT) != CfgMgr32.CR_SUCCESS || len <= 1) return [];
                var buffer = new char[len];
                fixed (char* b = buffer)
                {
                    var cr = CfgMgr32.CM_Get_Device_Interface_List(interfaceClass, id, b, len, CfgMgr32.CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
                    if (cr == CfgMgr32.CR_BUFFER_SMALL) continue;
                    if (cr != CfgMgr32.CR_SUCCESS) return [];
                }
                return SplitMultiSz(buffer);
            }
            return [];
        }
    }

    public static string? GetInterfaceInstanceId(string interfacePath)
    {
        var bytes = GetInterfaceProperty(interfacePath, DevPKey.InstanceId, out _);
        return bytes is null ? null : DecodeString(bytes);
    }

    public static bool TryLocate(string instanceId, out uint devInst)
    {
        fixed (char* id = instanceId)
            return CfgMgr32.CM_Locate_DevNode(out devInst, id, CfgMgr32.CM_LOCATE_DEVNODE_NORMAL) == CfgMgr32.CR_SUCCESS;
    }

    public static string? GetParentInstanceId(string instanceId)
    {
        if (!TryLocate(instanceId, out var dev)) return null;
        if (CfgMgr32.CM_Get_Parent(out var parent, dev, 0) != CfgMgr32.CR_SUCCESS) return null;
        return GetInstanceId(parent);
    }

    public static string? GetInstanceId(uint devInst)
    {
        var buffer = stackalloc char[512];
        return CfgMgr32.CM_Get_Device_ID(devInst, buffer, 512, 0) == CfgMgr32.CR_SUCCESS ? new string(buffer) : null;
    }

    /// <summary>Reads common properties of a device node.</summary>
    public static PnpDeviceProperties GetProperties(string instanceId)
    {
        if (!TryLocate(instanceId, out var dev)) return new PnpDeviceProperties(instanceId) { Present = false };

        CfgMgr32.CM_Get_DevNode_Status(out var status, out var problem, dev, 0);
        return new PnpDeviceProperties(instanceId)
        {
            Present = true,
            DeviceDescription = GetString(dev, DevPKey.DeviceDesc),
            FriendlyName = GetString(dev, DevPKey.FriendlyName),
            BusReportedDescription = GetString(dev, DevPKey.BusReportedDeviceDesc),
            Manufacturer = GetString(dev, DevPKey.Manufacturer),
            Service = GetString(dev, DevPKey.Service),
            ClassName = GetString(dev, DevPKey.Class),
            HardwareIds = GetStringList(dev, DevPKey.HardwareIds),
            CompatibleIds = GetStringList(dev, DevPKey.CompatibleIds),
            LocationInfo = GetString(dev, DevPKey.LocationInfo),
            LocationPaths = GetStringList(dev, DevPKey.LocationPaths),
            Address = GetUInt32(dev, DevPKey.Address),
            DriverVersion = GetString(dev, DevPKey.DriverVersion),
            DriverDescription = GetString(dev, DevPKey.DriverDesc),
            DriverProvider = GetString(dev, DevPKey.DriverProvider),
            Children = GetStringList(dev, DevPKey.Children),
            ParentInstanceId = CfgMgr32.CM_Get_Parent(out var parent, dev, 0) == CfgMgr32.CR_SUCCESS ? GetInstanceId(parent) : null,
            ProblemCode = problem,
            StatusFlags = status,
        };
    }

    internal static string? GetString(uint devInst, in DEVPROPKEY key)
    {
        var bytes = GetDevNodeProperty(devInst, key, out var type);
        return bytes is null || type != CfgMgr32.DEVPROP_TYPE_STRING ? null : DecodeString(bytes);
    }

    internal static IReadOnlyList<string> GetStringList(uint devInst, in DEVPROPKEY key)
    {
        var bytes = GetDevNodeProperty(devInst, key, out var type);
        if (bytes is null || type != CfgMgr32.DEVPROP_TYPE_STRING_LIST) return [];
        return SplitMultiSz(Encoding.Unicode.GetString(bytes).ToCharArray());
    }

    internal static uint? GetUInt32(uint devInst, in DEVPROPKEY key)
    {
        var bytes = GetDevNodeProperty(devInst, key, out var type);
        return bytes is { Length: >= 4 } && type == CfgMgr32.DEVPROP_TYPE_UINT32 ? BitConverter.ToUInt32(bytes) : null;
    }

    private static byte[]? GetDevNodeProperty(uint devInst, in DEVPROPKEY key, out uint type)
    {
        uint size = 0;
        var cr = CfgMgr32.CM_Get_DevNode_Property(devInst, key, out type, null, ref size, 0);
        if (cr != CfgMgr32.CR_BUFFER_SMALL || size == 0) return null;
        var buffer = new byte[size];
        fixed (byte* b = buffer)
            cr = CfgMgr32.CM_Get_DevNode_Property(devInst, key, out type, b, ref size, 0);
        return cr == CfgMgr32.CR_SUCCESS ? buffer : null;
    }

    private static byte[]? GetInterfaceProperty(string interfacePath, in DEVPROPKEY key, out uint type)
    {
        fixed (char* path = interfacePath)
        {
            uint size = 0;
            var cr = CfgMgr32.CM_Get_Device_Interface_Property(path, key, out type, null, ref size, 0);
            if (cr != CfgMgr32.CR_BUFFER_SMALL || size == 0) return null;
            var buffer = new byte[size];
            fixed (byte* b = buffer)
                cr = CfgMgr32.CM_Get_Device_Interface_Property(path, key, out type, b, ref size, 0);
            return cr == CfgMgr32.CR_SUCCESS ? buffer : null;
        }
    }

    private static string DecodeString(byte[] bytes) => Encoding.Unicode.GetString(bytes).TrimEnd('\0');

    private static IReadOnlyList<string> SplitMultiSz(char[] buffer) =>
        new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>Plug and Play properties of one device node.</summary>
public sealed record PnpDeviceProperties(string InstanceId)
{
    public bool Present { get; init; }
    public string? DeviceDescription { get; init; }
    public string? FriendlyName { get; init; }
    public string? BusReportedDescription { get; init; }
    public string? Manufacturer { get; init; }
    public string? Service { get; init; }
    public string? ClassName { get; init; }
    public IReadOnlyList<string> HardwareIds { get; init; } = [];
    public IReadOnlyList<string> CompatibleIds { get; init; } = [];
    public string? LocationInfo { get; init; }
    public IReadOnlyList<string> LocationPaths { get; init; } = [];
    public uint? Address { get; init; }
    public string? DriverVersion { get; init; }
    public string? DriverDescription { get; init; }
    public string? DriverProvider { get; init; }
    public IReadOnlyList<string> Children { get; init; } = [];
    public string? ParentInstanceId { get; init; }
    public uint ProblemCode { get; init; }
    public uint StatusFlags { get; init; }

    public string DisplayName => FriendlyName ?? DeviceDescription ?? InstanceId;
}
