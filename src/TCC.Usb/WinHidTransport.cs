using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TCC.Core.Transport;
using TCC.Usb.Native;

namespace TCC.Usb;

/// <summary>
/// Real HID transport over the Windows HID class driver (hid.dll / HidUsb). Uses overlapped I/O so every read and
/// write has a hard timeout; a timed-out operation is cancelled with CancelIoEx before returning.
/// Report buffers on Windows carry a leading report-id byte; this class hides it from callers.
/// </summary>
public sealed unsafe class WinHidTransport : IHidTransport
{
    private readonly SafeFileHandle _handle;
    private readonly nint _event;
    private readonly NativeOverlapped* _overlapped;
    private readonly byte* _outBuffer;
    private readonly byte* _inBuffer;
    private readonly int _outLength;
    private readonly int _inLength;
    private bool _disposed;

    private WinHidTransport(string path, SafeFileHandle handle, HidCapabilities caps)
    {
        DevicePath = path;
        _handle = handle;
        Capabilities = caps;
        _outLength = caps.OutputReportLength;
        _inLength = caps.InputReportLength;
        ReportSize = Math.Max(_outLength, _inLength) - 1;
        _event = Kernel32.CreateEvent(0, true, false, 0);
        if (_event == 0) throw new IOException("CreateEvent failed", Marshal.GetLastPInvokeError());
        _overlapped = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
        _outBuffer = (byte*)NativeMemory.AllocZeroed((nuint)Math.Max(_outLength, 1));
        _inBuffer = (byte*)NativeMemory.AllocZeroed((nuint)Math.Max(_inLength, 1));
    }

    public string DevicePath { get; }
    public HidCapabilities Capabilities { get; }
    public int ReportSize { get; }
    public bool IsOpen => !_disposed && !_handle.IsInvalid && !_handle.IsClosed;
    public bool IsSimulated => false;

    /// <summary>Opens a HID collection for exclusive-enough read/write use.</summary>
    /// <exception cref="IOException">The device cannot be opened (in use, missing, access denied).</exception>
    public static WinHidTransport Open(string devicePath)
    {
        var handle = Kernel32.CreateFile(devicePath, Kernel32.GENERIC_READ | Kernel32.GENERIC_WRITE,
            Kernel32.FILE_SHARE_READ | Kernel32.FILE_SHARE_WRITE, 0, Kernel32.OPEN_EXISTING, Kernel32.FILE_FLAG_OVERLAPPED, 0);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw err switch
            {
                Kernel32.ERROR_FILE_NOT_FOUND or Kernel32.ERROR_DEVICE_NOT_CONNECTED =>
                    new DeviceDisconnectedException($"HID device not present ({err})"),
                Kernel32.ERROR_ACCESS_DENIED or Kernel32.ERROR_SHARING_VIOLATION =>
                    new IOException($"HID device is in use by another application or access was denied (Win32 error {err}). " +
                                    "Close the original TRCC software and try again.", err),
                _ => new IOException($"Cannot open HID device (Win32 error {err})", err),
            };
        }

        var caps = HidEnumerator.ReadCaps(handle);
        if (caps is null || caps.OutputReportLength < 2)
        {
            handle.Dispose();
            throw new IOException("HID device exposes no usable output report");
        }
        return new WinHidTransport(devicePath, handle, caps);
    }

    public void Write(ReadOnlySpan<byte> report, int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var payloadLength = _outLength - 1;
        if (report.Length > payloadLength)
            throw new ArgumentException($"Report is {report.Length} bytes; device accepts {payloadLength}", nameof(report));

        var buffer = new Span<byte>(_outBuffer, _outLength);
        buffer.Clear();
        buffer[0] = 0; // report id: this device class uses unnumbered reports
        report.CopyTo(buffer[1..]);

        PrepareOverlapped();
        if (!Kernel32.WriteFile(_handle, _outBuffer, (uint)_outLength, null, _overlapped))
        {
            var err = Marshal.GetLastPInvokeError();
            if (err != Kernel32.ERROR_IO_PENDING) throw Translate(err, "write");
        }
        var transferred = Complete(timeoutMs, "write");
        if (transferred == null) throw new TimeoutException($"HID write timed out after {timeoutMs} ms");
    }

    public int Read(Span<byte> destination, int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        PrepareOverlapped();
        if (!Kernel32.ReadFile(_handle, _inBuffer, (uint)_inLength, null, _overlapped))
        {
            var err = Marshal.GetLastPInvokeError();
            if (err != Kernel32.ERROR_IO_PENDING) throw Translate(err, "read");
        }
        var transferred = Complete(timeoutMs, "read");
        if (transferred is null or 0) return 0;

        // Strip the report-id byte.
        var count = Math.Min((int)transferred.Value - 1, destination.Length);
        if (count <= 0) return 0;
        new ReadOnlySpan<byte>(_inBuffer + 1, count).CopyTo(destination);
        return count;
    }

    public void FlushInput()
    {
        if (IsOpen) Hid.HidD_FlushQueue(_handle);
    }

    private void PrepareOverlapped()
    {
        Kernel32.ResetEvent(_event);
        *_overlapped = default;
        _overlapped->EventHandle = _event;
    }

    /// <summary>Waits for the pending operation. Returns bytes transferred, or null on timeout (operation cancelled).</summary>
    private uint? Complete(int timeoutMs, string op)
    {
        if (Kernel32.GetOverlappedResultEx(_handle, _overlapped, out var transferred, (uint)Math.Max(timeoutMs, 1), false))
            return transferred;

        var err = Marshal.GetLastPInvokeError();
        if (err is Kernel32.WAIT_TIMEOUT or Kernel32.ERROR_IO_INCOMPLETE or Kernel32.ERROR_SEM_TIMEOUT)
        {
            // Cancel and wait for the cancellation to land so the buffers are no longer in use by the driver.
            Kernel32.CancelIoEx(_handle, _overlapped);
            Kernel32.GetOverlappedResult(_handle, _overlapped, out _, true);
            return null;
        }
        throw Translate(err, op);
    }

    private static Exception Translate(int err, string op) => err switch
    {
        Kernel32.ERROR_DEVICE_NOT_CONNECTED or Kernel32.ERROR_GEN_FAILURE or Kernel32.ERROR_NO_SUCH_DEVICE
            or Kernel32.ERROR_INVALID_HANDLE or Kernel32.ERROR_FILE_NOT_FOUND or Kernel32.ERROR_BAD_COMMAND
            or Kernel32.ERROR_OPERATION_ABORTED =>
            new DeviceDisconnectedException($"HID {op} failed: device disconnected (Win32 error {err})"),
        _ => new IOException($"HID {op} failed (Win32 error {err})", err),
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_handle.IsInvalid && !_handle.IsClosed)
        {
            Kernel32.CancelIoEx(_handle, null);
        }
        _handle.Dispose();
        Kernel32.CloseHandle(_event);
        NativeMemory.Free(_overlapped);
        NativeMemory.Free(_outBuffer);
        NativeMemory.Free(_inBuffer);
    }
}
