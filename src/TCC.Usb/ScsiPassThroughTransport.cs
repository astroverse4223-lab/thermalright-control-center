using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TCC.Core.Devices;
using TCC.Core.Transport;
using TCC.Usb.Native;

namespace TCC.Usb;

/// <summary>
/// SCSI command transport over IOCTL_SCSI_PASS_THROUGH_DIRECT on the LCD's disk device (\\.\PhysicalDriveN or a disk
/// interface path). Opening a disk for pass-through requires administrator rights. Each command is a synchronous
/// DeviceIoControl whose timeout is enforced by the storage port driver (TimeOutValue, whole seconds).
/// Nothing is sent to the device by opening it.
/// </summary>
public sealed unsafe class ScsiPassThroughTransport : IScsiTransport
{
    /// <summary>GUID_DEVINTERFACE_DISK.</summary>
    public static readonly Guid DiskInterfaceGuid = Guid.Parse("53F56307-B6BF-11D0-94F2-00A0C91EFB8B");

    /// <summary>The vendor's transport retries ERROR_GEN_FAILURE up to three times.</summary>
    private const int MaxAttempts = 3;
    private const nuint BufferAlignment = 4096;

    private static readonly uint SenseOffset = (uint)Marshal.OffsetOf<SCSI_PASS_THROUGH_DIRECT_WITH_SENSE>(
        nameof(SCSI_PASS_THROUGH_DIRECT_WITH_SENSE.Sense));

    private readonly SafeFileHandle _handle;
    private byte* _buffer;
    private int _bufferSize;
    private bool _disposed;

    private ScsiPassThroughTransport(string path, SafeFileHandle handle)
    {
        DevicePath = path;
        _handle = handle;
    }

    public string DevicePath { get; }
    public bool IsOpen => !_disposed && !_handle.IsClosed;
    public bool IsSimulated => false;

    /// <summary>Opens a disk device for SCSI pass-through.</summary>
    /// <exception cref="DeviceDisconnectedException">The disk is not present.</exception>
    /// <exception cref="IOException">Access denied (not elevated), in use, or another open failure.</exception>
    public static ScsiPassThroughTransport Open(string diskPath)
    {
        var handle = Kernel32.CreateFile(diskPath, Kernel32.GENERIC_READ | Kernel32.GENERIC_WRITE,
            Kernel32.FILE_SHARE_READ | Kernel32.FILE_SHARE_WRITE, 0, Kernel32.OPEN_EXISTING, 0, 0);
        if (!handle.IsInvalid) return new ScsiPassThroughTransport(diskPath, handle);

        var err = Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw err switch
        {
            Kernel32.ERROR_FILE_NOT_FOUND or LcdWin32Errors.ERROR_PATH_NOT_FOUND or Kernel32.ERROR_DEVICE_NOT_CONNECTED =>
                new DeviceDisconnectedException($"LCD disk {diskPath} is not present (Win32 error {err})"),
            Kernel32.ERROR_ACCESS_DENIED =>
                new IOException($"Access to the LCD's SCSI disk {diskPath} was denied (Win32 error 5). Sending SCSI commands to " +
                                "a disk requires administrator rights: run the application as administrator.", err),
            Kernel32.ERROR_SHARING_VIOLATION =>
                new IOException($"The LCD's SCSI disk {diskPath} is in use by another application (Win32 error {err}). " +
                                "Close the original TRCC software and try again.", err),
            _ => new IOException($"Cannot open the LCD's SCSI disk {diskPath} (Win32 error {err})", err),
        };
    }

    public ScsiCommandResult ExecuteOut(ReadOnlySpan<byte> cdb, ReadOnlySpan<byte> data, int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (data.IsEmpty) return Execute(cdb, 0, ScsiIoctl.SCSI_IOCTL_DATA_UNSPECIFIED, timeoutMs, null);
        EnsureBuffer(data.Length);
        data.CopyTo(new Span<byte>(_buffer, data.Length));
        return Execute(cdb, data.Length, ScsiIoctl.SCSI_IOCTL_DATA_OUT, timeoutMs, null);
    }

    public ScsiCommandResult ExecuteIn(ReadOnlySpan<byte> cdb, Span<byte> data, int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        data.Clear();
        if (data.IsEmpty) return Execute(cdb, 0, ScsiIoctl.SCSI_IOCTL_DATA_UNSPECIFIED, timeoutMs, null);
        EnsureBuffer(data.Length);
        return Execute(cdb, data.Length, ScsiIoctl.SCSI_IOCTL_DATA_IN, timeoutMs, data);
    }

    private ScsiCommandResult Execute(ReadOnlySpan<byte> cdb, int length, byte direction, int timeoutMs, Span<byte> dataIn)
    {
        if (cdb.IsEmpty || cdb.Length > ScsiIoctl.CdbMaxLength)
            throw new ArgumentException($"CDB must be 1..{ScsiIoctl.CdbMaxLength} bytes.", nameof(cdb));

        for (var attempt = 1; ; attempt++)
        {
            if (direction == ScsiIoctl.SCSI_IOCTL_DATA_IN) new Span<byte>(_buffer, length).Clear();

            SCSI_PASS_THROUGH_DIRECT_WITH_SENSE request = default;
            request.Sptd.Length = (ushort)sizeof(SCSI_PASS_THROUGH_DIRECT);
            request.Sptd.CdbLength = (byte)cdb.Length;
            request.Sptd.SenseInfoLength = ScsiIoctl.SenseLength;
            request.Sptd.DataIn = direction;
            request.Sptd.DataTransferLength = (uint)length;
            request.Sptd.TimeOutValue = (uint)Math.Max(1, (timeoutMs + 999) / 1000);
            request.Sptd.DataBuffer = length > 0 ? _buffer : null;
            request.Sptd.SenseInfoOffset = SenseOffset;
            cdb.CopyTo(new Span<byte>(request.Sptd.Cdb, ScsiIoctl.CdbMaxLength));

            var size = (uint)sizeof(SCSI_PASS_THROUGH_DIRECT_WITH_SENSE);
            var ok = Kernel32.DeviceIoControl(_handle, ScsiIoctl.IOCTL_SCSI_PASS_THROUGH_DIRECT, &request, size, &request, size,
                out _, null);
            var err = ok ? 0 : Marshal.GetLastPInvokeError();
            if (!ok && err == Kernel32.ERROR_GEN_FAILURE && attempt < MaxAttempts) continue;

            var transferred = (int)Math.Min(request.Sptd.DataTransferLength, (uint)length);
            // Keep whatever the device delivered, even when the call reports an error: panels are documented to answer
            // their poll with a timeout while delivering the full reply. The protocol layer decides what to trust.
            if (direction == ScsiIoctl.SCSI_IOCTL_DATA_IN) new ReadOnlySpan<byte>(_buffer, length).CopyTo(dataIn);

            if (ok)
            {
                if (request.Sptd.ScsiStatus == 0) return ScsiCommandResult.Ok(transferred);
                var senseLength = Math.Min((int)request.Sptd.SenseInfoLength, ScsiIoctl.SenseLength);
                return new ScsiCommandResult(ScsiCommandOutcome.DeviceError, request.Sptd.ScsiStatus, transferred, 0,
                    new ReadOnlySpan<byte>(request.Sense, senseLength).ToArray());
            }

            switch (err)
            {
                case Kernel32.ERROR_DEVICE_NOT_CONNECTED or Kernel32.ERROR_NO_SUCH_DEVICE
                    or LcdWin32Errors.ERROR_DEV_NOT_EXIST or LcdWin32Errors.ERROR_DEVICE_REMOVED:
                    throw new DeviceDisconnectedException($"SCSI command failed: the LCD disk is gone (Win32 error {err})");
                case Kernel32.ERROR_SEM_TIMEOUT:
                    return new ScsiCommandResult(ScsiCommandOutcome.TimedOut, request.Sptd.ScsiStatus, transferred, err);
                default:
                    return new ScsiCommandResult(ScsiCommandOutcome.TransportError, request.Sptd.ScsiStatus, transferred, err);
            }
        }
    }

    private void EnsureBuffer(int length)
    {
        if (_bufferSize >= length) return;
        if (_buffer is not null) NativeMemory.AlignedFree(_buffer);
        _buffer = null;
        _bufferSize = 0;
        _buffer = (byte*)NativeMemory.AlignedAlloc((nuint)length, BufferAlignment);
        _bufferSize = length;
    }

    /// <summary>
    /// Disk interface paths whose device hangs off a USB device with this VID:PID (walks each disk's PnP parents).
    /// Read-only: sends nothing to any device and needs no elevation.
    /// </summary>
    public static IReadOnlyList<string> FindDiskPaths(UsbId id)
    {
        var result = new List<string>();
        foreach (var path in Pnp.GetInterfacePaths(DiskInterfaceGuid))
        {
            var instance = Pnp.GetInterfaceInstanceId(path);
            for (var depth = 0; instance is not null && depth < 10; depth++)
            {
                if (instance.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) && UsbId.TryParse(instance, out var found))
                {
                    if (found == id) result.Add(path);
                    break;
                }
                instance = Pnp.GetParentInstanceId(instance);
            }
        }
        return result;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _handle.Dispose();
        if (_buffer is not null) NativeMemory.AlignedFree(_buffer);
        _buffer = null;
        _bufferSize = 0;
    }
}
