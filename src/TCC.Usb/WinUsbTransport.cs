using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using TCC.Core.Devices;
using TCC.Core.Transport;
using TCC.Usb.Native;

namespace TCC.Usb;

/// <summary>Describes one pipe of the opened WinUSB interface.</summary>
public readonly record struct WinUsbPipe(byte EndpointAddress, string Type, int MaxPacketSize)
{
    public bool IsIn => (EndpointAddress & 0x80) != 0;
}

/// <summary>
/// Raw USB bulk transport over the WinUSB driver (winusb.dll). The device interface must be bound to WinUSB.sys
/// (the original TRCC installs it for its LCDs; otherwise e.g. Zadig can bind it). Every transfer runs synchronously
/// with a hard timeout enforced by WinUSB's PIPE_TRANSFER_TIMEOUT policy, after which WinUSB cancels it.
/// Nothing is sent to the device by opening it.
/// </summary>
public sealed unsafe class WinUsbTransport : IBulkTransport
{
    /// <summary>GUID_DEVINTERFACE_USB_DEVICE: usable with WinUsb_Initialize for a non-composite device bound to WinUSB.</summary>
    public static readonly Guid UsbDeviceInterfaceGuid = Guid.Parse("A5DCBF10-6530-11D2-901F-00C04FB951ED");

    private const int ERROR_SEM_TIMEOUT = Kernel32.ERROR_SEM_TIMEOUT;

    private readonly SafeFileHandle _file;
    private readonly nint _interface;
    private readonly WinUsbPipe[] _pipes;
    private readonly Dictionary<byte, uint> _pipeTimeouts = [];
    private readonly bool _allowEndpointFallback;
    private bool _disposed;

    private WinUsbTransport(string path, SafeFileHandle file, nint winUsbInterface, byte interfaceNumber, WinUsbPipe[] pipes,
        bool allowEndpointFallback)
    {
        DevicePath = path;
        _file = file;
        _interface = winUsbInterface;
        InterfaceNumber = interfaceNumber;
        _pipes = pipes;
        _allowEndpointFallback = allowEndpointFallback;
    }

    public string DevicePath { get; }
    public byte InterfaceNumber { get; }
    public IReadOnlyList<WinUsbPipe> Pipes => _pipes;
    public bool IsOpen => !_disposed && !_file.IsClosed;
    public bool IsSimulated => false;

    /// <summary>
    /// Opens a WinUSB device interface path and enumerates the pipes of alternate setting 0.
    /// </summary>
    /// <param name="devicePath">Device interface path (see <see cref="FindDevicePaths"/>).</param>
    /// <param name="allowEndpointFallback">
    /// When the protocol's documented endpoint does not exist but the interface exposes exactly one bulk/interrupt pipe of
    /// that direction, use it (the reference Linux driver always uses the interface's first OUT/IN pipe).
    /// </param>
    /// <exception cref="DeviceDisconnectedException">The device is not present.</exception>
    /// <exception cref="IOException">The device is in use, access is denied, or it is not bound to WinUSB.</exception>
    public static WinUsbTransport Open(string devicePath, bool allowEndpointFallback = true)
    {
        var file = Kernel32.CreateFile(devicePath, Kernel32.GENERIC_READ | Kernel32.GENERIC_WRITE,
            Kernel32.FILE_SHARE_READ | Kernel32.FILE_SHARE_WRITE, 0, Kernel32.OPEN_EXISTING,
            LcdWin32Errors.FILE_ATTRIBUTE_NORMAL | Kernel32.FILE_FLAG_OVERLAPPED, 0);
        if (file.IsInvalid)
        {
            var err = Marshal.GetLastPInvokeError();
            file.Dispose();
            throw err switch
            {
                Kernel32.ERROR_FILE_NOT_FOUND or LcdWin32Errors.ERROR_PATH_NOT_FOUND or Kernel32.ERROR_DEVICE_NOT_CONNECTED =>
                    new DeviceDisconnectedException($"USB device not present (Win32 error {err})"),
                Kernel32.ERROR_ACCESS_DENIED or Kernel32.ERROR_SHARING_VIOLATION =>
                    new IOException($"The USB device is in use by another application or access was denied (Win32 error {err}). " +
                                    "Close the original TRCC software and try again.", err),
                _ => new IOException($"Cannot open USB device (Win32 error {err})", err),
            };
        }

        if (!WinUsb.WinUsb_Initialize(file, out var winUsb))
        {
            var err = Marshal.GetLastPInvokeError();
            file.Dispose();
            throw new IOException(
                $"WinUsb_Initialize failed (Win32 error {err}). The device interface is probably not bound to the WinUSB driver.", err);
        }

        try
        {
            if (!WinUsb.WinUsb_QueryInterfaceSettings(winUsb, 0, out var descriptor))
                throw new IOException($"WinUsb_QueryInterfaceSettings failed (Win32 error {Marshal.GetLastPInvokeError()})");
            var pipes = new List<WinUsbPipe>();
            for (byte i = 0; i < descriptor.bNumEndpoints; i++)
            {
                if (!WinUsb.WinUsb_QueryPipe(winUsb, 0, i, out var pipe))
                    throw new IOException($"WinUsb_QueryPipe({i}) failed (Win32 error {Marshal.GetLastPInvokeError()})");
                pipes.Add(new WinUsbPipe(pipe.PipeId, pipe.PipeType switch
                {
                    USBD_PIPE_TYPE.UsbdPipeTypeBulk => "bulk",
                    USBD_PIPE_TYPE.UsbdPipeTypeInterrupt => "interrupt",
                    USBD_PIPE_TYPE.UsbdPipeTypeIsochronous => "isochronous",
                    _ => "control",
                }, pipe.MaximumPacketSize));
            }
            return new WinUsbTransport(devicePath, file, winUsb, descriptor.bInterfaceNumber, [.. pipes], allowEndpointFallback);
        }
        catch
        {
            WinUsb.WinUsb_Free(winUsb);
            file.Dispose();
            throw;
        }
    }

    public void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var pipe = ResolvePipe(endpoint, input: false);
        SetTimeout(pipe, timeoutMs);
        byte zeroLengthDummy = 0;
        bool ok;
        uint written;
        fixed (byte* p = data)
            ok = WinUsb.WinUsb_WritePipe(_interface, pipe, data.IsEmpty ? &zeroLengthDummy : p, (uint)data.Length, out written, null);
        if (!ok)
        {
            var err = Marshal.GetLastPInvokeError();
            if (err == ERROR_SEM_TIMEOUT) throw new TimeoutException($"USB write to endpoint 0x{pipe:X2} timed out after {timeoutMs} ms");
            throw Translate(err, "write");
        }
        if (written < data.Length)
            throw new IOException($"Short USB write to endpoint 0x{pipe:X2}: {written} of {data.Length} bytes");
    }

    public int Read(byte endpoint, Span<byte> buffer, int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty) return 0;
        var pipe = ResolvePipe(endpoint, input: true);
        SetTimeout(pipe, timeoutMs);
        bool ok;
        uint read;
        fixed (byte* p = buffer)
            ok = WinUsb.WinUsb_ReadPipe(_interface, pipe, p, (uint)buffer.Length, out read, null);
        if (ok) return (int)read;
        var err = Marshal.GetLastPInvokeError();
        if (err == ERROR_SEM_TIMEOUT) return 0;
        throw Translate(err, "read");
    }

    private byte ResolvePipe(byte endpoint, bool input)
    {
        var wantIn = (endpoint & 0x80) != 0;
        if (wantIn != input)
            throw new ArgumentException($"Endpoint 0x{endpoint:X2} is an {(wantIn ? "IN" : "OUT")} endpoint.", nameof(endpoint));
        foreach (var pipe in _pipes)
            if (pipe.EndpointAddress == endpoint) return endpoint;

        if (_allowEndpointFallback)
        {
            var candidates = _pipes.Where(p => p.IsIn == input && p.Type is "bulk" or "interrupt").ToArray();
            if (candidates.Length == 1) return candidates[0].EndpointAddress;
        }
        throw new IOException($"Endpoint 0x{endpoint:X2} does not exist on this interface (pipes: " +
                              string.Join(", ", _pipes.Select(p => $"0x{p.EndpointAddress:X2} {p.Type}")) + ")");
    }

    private void SetTimeout(byte pipe, int timeoutMs)
    {
        var value = (uint)Math.Max(timeoutMs, 1); // 0 would mean "never time out"
        if (_pipeTimeouts.TryGetValue(pipe, out var current) && current == value) return;
        if (!WinUsb.WinUsb_SetPipePolicy(_interface, pipe, WinUsb.PIPE_TRANSFER_TIMEOUT, sizeof(uint), &value))
            throw Translate(Marshal.GetLastPInvokeError(), "set-timeout");
        _pipeTimeouts[pipe] = value;
    }

    private static Exception Translate(int err, string op) => err switch
    {
        Kernel32.ERROR_DEVICE_NOT_CONNECTED or Kernel32.ERROR_GEN_FAILURE or Kernel32.ERROR_NO_SUCH_DEVICE
            or Kernel32.ERROR_INVALID_HANDLE or Kernel32.ERROR_FILE_NOT_FOUND or Kernel32.ERROR_BAD_COMMAND
            or Kernel32.ERROR_OPERATION_ABORTED or LcdWin32Errors.ERROR_DEV_NOT_EXIST or LcdWin32Errors.ERROR_DEVICE_REMOVED =>
            new DeviceDisconnectedException($"USB {op} failed: device disconnected (Win32 error {err})"),
        _ => new IOException($"USB {op} failed (Win32 error {err})", err),
    };

    /// <summary>
    /// Device interface paths of present devices with this VID:PID whose function driver is WinUSB: first the interface
    /// GUIDs registered by the WinUSB INF ("DeviceInterfaceGUIDs"), then GUID_DEVINTERFACE_USB_DEVICE. Read-only: sends
    /// nothing to any device.
    /// </summary>
    public static IReadOnlyList<string> FindDevicePaths(UsbId id)
    {
        var paths = new List<string>();
        foreach (var instanceId in Pnp.GetPresentDeviceIds("USB"))
        {
            if (!UsbId.TryParse(instanceId, out var found) || found != id) continue;
            var properties = Pnp.GetProperties(instanceId);
            if (!string.Equals(properties.Service, "WinUSB", StringComparison.OrdinalIgnoreCase)) continue;

            foreach (var guid in ReadDeviceInterfaceGuids(instanceId))
                paths.AddRange(Pnp.GetInterfacePaths(guid, instanceId));
            paths.AddRange(Pnp.GetInterfacePaths(UsbDeviceInterfaceGuid, instanceId));
        }
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IEnumerable<Guid> ReadDeviceInterfaceGuids(string instanceId)
    {
        object? value = null, single = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instanceId}\Device Parameters");
            value = key?.GetValue("DeviceInterfaceGUIDs");
            single = key?.GetValue("DeviceInterfaceGUID");
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Not readable: fall back to GUID_DEVINTERFACE_USB_DEVICE.
        }

        var texts = value switch
        {
            string[] many => many,
            string one => [one],
            _ => [],
        };
        if (single is string s) texts = [.. texts, s];
        foreach (var text in texts)
            if (Guid.TryParse(text, out var guid)) yield return guid;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Transfers are synchronous and serialized by the device queue, so none can be pending here.
        WinUsb.WinUsb_Free(_interface);
        _file.Dispose();
    }
}
