using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TCC.Usb.Native;

internal static unsafe partial class Kernel32
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 0x1;
    public const uint FILE_SHARE_WRITE = 0x2;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_OVERLAPPED = 0x40000000;

    public const int ERROR_FILE_NOT_FOUND = 2;
    public const int ERROR_ACCESS_DENIED = 5;
    public const int ERROR_INVALID_HANDLE = 6;
    public const int ERROR_BAD_COMMAND = 22;
    public const int ERROR_GEN_FAILURE = 31;
    public const int ERROR_SHARING_VIOLATION = 32;
    public const int ERROR_INVALID_PARAMETER = 87;
    public const int ERROR_SEM_TIMEOUT = 121;
    public const int WAIT_TIMEOUT = 258;
    public const int ERROR_OPERATION_ABORTED = 995;
    public const int ERROR_IO_INCOMPLETE = 996;
    public const int ERROR_IO_PENDING = 997;
    public const int ERROR_DEVICE_NOT_CONNECTED = 1167;
    public const int ERROR_NO_SUCH_DEVICE = 433;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(string fileName, uint access, uint share, nint securityAttributes,
        uint creationDisposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WriteFile(SafeFileHandle handle, byte* buffer, uint count, uint* written, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadFile(SafeFileHandle handle, byte* buffer, uint count, uint* read, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetOverlappedResultEx(SafeFileHandle handle, NativeOverlapped* overlapped, out uint transferred,
        uint milliseconds, [MarshalAs(UnmanagedType.Bool)] bool alertable);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetOverlappedResult(SafeFileHandle handle, NativeOverlapped* overlapped, out uint transferred,
        [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CancelIoEx(SafeFileHandle handle, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateEventW", SetLastError = true)]
    public static partial nint CreateEvent(nint securityAttributes, [MarshalAs(UnmanagedType.Bool)] bool manualReset,
        [MarshalAs(UnmanagedType.Bool)] bool initialState, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ResetEvent(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, void* inBuffer, uint inSize,
        void* outBuffer, uint outSize, out uint bytesReturned, NativeOverlapped* overlapped);
}

[StructLayout(LayoutKind.Sequential)]
internal struct HIDD_ATTRIBUTES
{
    public uint Size;
    public ushort VendorID;
    public ushort ProductID;
    public ushort VersionNumber;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct HIDP_CAPS
{
    public ushort Usage;
    public ushort UsagePage;
    public ushort InputReportByteLength;
    public ushort OutputReportByteLength;
    public ushort FeatureReportByteLength;
    public fixed ushort Reserved[17];
    public ushort NumberLinkCollectionNodes;
    public ushort NumberInputButtonCaps;
    public ushort NumberInputValueCaps;
    public ushort NumberInputDataIndices;
    public ushort NumberOutputButtonCaps;
    public ushort NumberOutputValueCaps;
    public ushort NumberOutputDataIndices;
    public ushort NumberFeatureButtonCaps;
    public ushort NumberFeatureValueCaps;
    public ushort NumberFeatureDataIndices;
}

internal static unsafe partial class Hid
{
    public const int HIDP_STATUS_SUCCESS = 0x00110000;

    [LibraryImport("hid.dll")]
    public static partial void HidD_GetHidGuid(out Guid guid);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetAttributes(SafeFileHandle device, ref HIDD_ATTRIBUTES attributes);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetManufacturerString(SafeFileHandle device, char* buffer, uint bufferLength);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetProductString(SafeFileHandle device, char* buffer, uint bufferLength);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetSerialNumberString(SafeFileHandle device, char* buffer, uint bufferLength);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetPreparsedData(SafeFileHandle device, out nint preparsedData);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_FreePreparsedData(nint preparsedData);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_FlushQueue(SafeFileHandle device);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetNumInputBuffers(SafeFileHandle device, out uint numberBuffers);

    [LibraryImport("hid.dll")]
    public static partial int HidP_GetCaps(nint preparsedData, out HIDP_CAPS caps);
}

[StructLayout(LayoutKind.Sequential)]
internal struct DEVPROPKEY
{
    public Guid fmtid;
    public uint pid;

    public DEVPROPKEY(string guid, uint pid)
    {
        fmtid = Guid.Parse(guid);
        this.pid = pid;
    }
}

internal static unsafe partial class CfgMgr32
{
    public const int CR_SUCCESS = 0;
    public const int CR_BUFFER_SMALL = 0x1A;
    public const int CR_NO_SUCH_VALUE = 0x25;
    public const uint CM_GET_DEVICE_INTERFACE_LIST_PRESENT = 0;
    public const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x1;
    public const uint CM_GETIDLIST_FILTER_PRESENT = 0x100;
    public const uint CM_LOCATE_DEVNODE_NORMAL = 0;

    public const uint DEVPROP_TYPE_UINT32 = 0x7;
    public const uint DEVPROP_TYPE_STRING = 0x12;
    public const uint DEVPROP_TYPE_STRING_LIST = 0x2012;

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
    public static partial int CM_Get_Device_Interface_List_Size(out uint length, in Guid interfaceClass, char* deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_ListW")]
    public static partial int CM_Get_Device_Interface_List(in Guid interfaceClass, char* deviceId, char* buffer, uint length, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_PropertyW")]
    public static partial int CM_Get_Device_Interface_Property(char* deviceInterface, in DEVPROPKEY key, out uint propertyType,
        byte* buffer, ref uint bufferSize, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW")]
    public static partial int CM_Get_Device_ID_List_Size(out uint length, char* filter, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW")]
    public static partial int CM_Get_Device_ID_List(char* filter, char* buffer, uint length, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW")]
    public static partial int CM_Locate_DevNode(out uint devInst, char* deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")]
    public static partial int CM_Get_DevNode_Property(uint devInst, in DEVPROPKEY key, out uint propertyType, byte* buffer,
        ref uint bufferSize, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    public static partial int CM_Get_Parent(out uint parent, uint devInst, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_IDW")]
    public static partial int CM_Get_Device_ID(uint devInst, char* buffer, uint length, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    public static partial int CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, uint flags);
}

/// <summary>Well-known device property keys (devpkey.h).</summary>
internal static class DevPKey
{
    private const string General = "a45c254e-df1c-4efd-8020-67d146a850e0";
    private const string DriverInfo = "a8b865dd-2e3d-4094-ad97-e593a70c75d6";
    private const string Relations = "4340a6c5-93fa-4706-972c-7b648008a5a7";

    public static readonly DEVPROPKEY DeviceDesc = new(General, 2);
    public static readonly DEVPROPKEY HardwareIds = new(General, 3);
    public static readonly DEVPROPKEY CompatibleIds = new(General, 4);
    public static readonly DEVPROPKEY Service = new(General, 6);
    public static readonly DEVPROPKEY Class = new(General, 9);
    public static readonly DEVPROPKEY ClassGuid = new(General, 10);
    public static readonly DEVPROPKEY Manufacturer = new(General, 13);
    public static readonly DEVPROPKEY FriendlyName = new(General, 14);
    public static readonly DEVPROPKEY LocationInfo = new(General, 15);
    public static readonly DEVPROPKEY Address = new(General, 30);
    public static readonly DEVPROPKEY LocationPaths = new(General, 37);
    public static readonly DEVPROPKEY InstanceId = new("78c34fc8-104a-4aca-9ea4-524d52996e57", 256);
    public static readonly DEVPROPKEY BusReportedDeviceDesc = new("540b947e-8b40-45bc-a8a2-6a0b894cbda2", 4);
    public static readonly DEVPROPKEY DriverVersion = new(DriverInfo, 3);
    public static readonly DEVPROPKEY DriverDesc = new(DriverInfo, 4);
    public static readonly DEVPROPKEY DriverProvider = new(DriverInfo, 9);
    public static readonly DEVPROPKEY Children = new(Relations, 9);
}

internal static class InterfaceGuids
{
    public static readonly Guid Hid = Guid.Parse("4D1E55B2-F16F-11CF-88CB-001111000030");
    public static readonly Guid UsbHub = Guid.Parse("F18A0E88-C30C-11D0-8815-00A0C906BED8");
    public static readonly Guid UsbDevice = Guid.Parse("A5DCBF10-6530-11D2-901F-00C04FB951ED");
}
