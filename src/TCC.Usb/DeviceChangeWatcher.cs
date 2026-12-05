using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TCC.Usb;

/// <summary>
/// Raises <see cref="Changed"/> when a HID or USB device interface arrives or is removed
/// (CM_Register_Notification; no window or message pump required). Callbacks arrive on a system thread pool thread.
/// </summary>
public sealed unsafe partial class DeviceChangeWatcher : IDisposable
{
    private readonly List<nint> _registrations = [];
    private GCHandle _self;
    private bool _disposed;

    public event Action<DeviceChangeKind, string>? Changed;

    public DeviceChangeWatcher()
    {
        _self = GCHandle.Alloc(this);
        Register(Native.InterfaceGuids.Hid);
        Register(Native.InterfaceGuids.UsbDevice);
    }

    private void Register(Guid interfaceClass)
    {
        var filter = stackalloc byte[FilterSize];
        new Span<byte>(filter, FilterSize).Clear();
        *(uint*)filter = FilterSize;               // cbSize
        *(uint*)(filter + 4) = 0;                  // Flags
        *(int*)(filter + 8) = 0;                   // CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE
        *(Guid*)(filter + 16) = interfaceClass;    // u.DeviceInterface.ClassGuid
        var cr = CM_Register_Notification(filter, GCHandle.ToIntPtr(_self), &Callback, out var handle);
        if (cr == 0) _registrations.Add(handle);
    }

    // sizeof(CM_NOTIFY_FILTER) = 4 + 4 + 4 + 4 + MAX_DEVICE_ID_LEN(200) * 2
    private const int FilterSize = 416;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Callback(nint notify, nint context, int action, nint eventData, uint eventDataSize)
    {
        try
        {
            if (GCHandle.FromIntPtr(context).Target is not DeviceChangeWatcher w || w._disposed) return 0;
            var kind = action switch { 0 => DeviceChangeKind.Arrived, 1 => DeviceChangeKind.Removed, _ => (DeviceChangeKind?)null };
            if (kind is null) return 0;
            // CM_NOTIFY_EVENT_DATA: FilterType(4) Reserved(4) then u.DeviceInterface { GUID ClassGuid; WCHAR SymbolicLink[] }
            var path = eventDataSize > 24 ? new string((char*)(eventData + 24)) : "";
            w.Changed?.Invoke(kind.Value, path);
        }
        catch
        {
            // Never let an exception escape into the OS callback.
        }
        return 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var h in _registrations) CM_Unregister_Notification(h);
        _registrations.Clear();
        if (_self.IsAllocated) _self.Free();
    }

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Register_Notification(byte* filter, nint context,
        delegate* unmanaged[Stdcall]<nint, nint, int, nint, uint, uint> callback, out nint notifyHandle);

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Unregister_Notification(nint notifyHandle);
}

public enum DeviceChangeKind { Arrived, Removed }
