using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TCC.Usb.Native;

/// <summary>winusb.dll interop (winusb.h / winusbio.h).</summary>
internal static unsafe partial class WinUsb
{
    /// <summary>PIPE_TRANSFER_TIMEOUT policy: ULONG milliseconds, 0 = never time out.</summary>
    public const uint PIPE_TRANSFER_TIMEOUT = 0x03;

    [LibraryImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinUsb_Initialize(SafeFileHandle deviceHandle, out nint interfaceHandle);

    [LibraryImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinUsb_Free(nint interfaceHandle);

    [LibraryImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinUsb_QueryInterfaceSettings(nint interfaceHandle, byte alternateSetting, out USB_INTERFACE_DESCRIPTOR descriptor);

    [LibraryImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinUsb_QueryPipe(nint interfaceHandle, byte alternateSetting, byte pipeIndex, out WINUSB_PIPE_INFORMATION pipe);

    [LibraryImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinUsb_SetPipePolicy(nint interfaceHandle, byte pipeId, uint policyType, uint valueLength, void* value);

    [LibraryImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinUsb_WritePipe(nint interfaceHandle, byte pipeId, byte* buffer, uint bufferLength,
        out uint lengthTransferred, NativeOverlapped* overlapped);

    [LibraryImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinUsb_ReadPipe(nint interfaceHandle, byte pipeId, byte* buffer, uint bufferLength,
        out uint lengthTransferred, NativeOverlapped* overlapped);
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct USB_INTERFACE_DESCRIPTOR
{
    public byte bLength;
    public byte bDescriptorType;
    public byte bInterfaceNumber;
    public byte bAlternateSetting;
    public byte bNumEndpoints;
    public byte bInterfaceClass;
    public byte bInterfaceSubClass;
    public byte bInterfaceProtocol;
    public byte iInterface;
}

internal enum USBD_PIPE_TYPE
{
    UsbdPipeTypeControl = 0,
    UsbdPipeTypeIsochronous = 1,
    UsbdPipeTypeBulk = 2,
    UsbdPipeTypeInterrupt = 3,
}

[StructLayout(LayoutKind.Sequential)]
internal struct WINUSB_PIPE_INFORMATION
{
    public USBD_PIPE_TYPE PipeType;
    public byte PipeId;
    public ushort MaximumPacketSize;
    public byte Interval;
}

/// <summary>Win32 error codes used by the LCD transports that NativeMethods.cs does not define.</summary>
internal static class LcdWin32Errors
{
    public const uint FILE_ATTRIBUTE_NORMAL = 0x80;
    public const int ERROR_PATH_NOT_FOUND = 3;
    public const int ERROR_DEV_NOT_EXIST = 55;
    public const int ERROR_DEVICE_REMOVED = 1617;
}
