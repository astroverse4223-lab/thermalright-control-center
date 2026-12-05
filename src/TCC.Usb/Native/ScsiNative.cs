using System.Runtime.InteropServices;

namespace TCC.Usb.Native;

/// <summary>ntddscsi.h definitions for IOCTL_SCSI_PASS_THROUGH_DIRECT.</summary>
internal static class ScsiIoctl
{
    /// <summary>CTL_CODE(IOCTL_SCSI_BASE, 0x0405, METHOD_BUFFERED, FILE_READ_ACCESS | FILE_WRITE_ACCESS).</summary>
    public const uint IOCTL_SCSI_PASS_THROUGH_DIRECT = 0x4D014;
    public const byte SCSI_IOCTL_DATA_OUT = 0;
    public const byte SCSI_IOCTL_DATA_IN = 1;
    public const byte SCSI_IOCTL_DATA_UNSPECIFIED = 2;
    public const int SenseLength = 32;
    public const int CdbMaxLength = 16;
}

/// <summary>SCSI_PASS_THROUGH_DIRECT with natural alignment (56 bytes on x64).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SCSI_PASS_THROUGH_DIRECT
{
    public ushort Length;
    public byte ScsiStatus;
    public byte PathId;
    public byte TargetId;
    public byte Lun;
    public byte CdbLength;
    public byte SenseInfoLength;
    public byte DataIn;
    public uint DataTransferLength;
    public uint TimeOutValue;
    public void* DataBuffer;
    public uint SenseInfoOffset;
    public fixed byte Cdb[16];
}

/// <summary>Pass-through request followed by its sense buffer, as one DeviceIoControl in/out block.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SCSI_PASS_THROUGH_DIRECT_WITH_SENSE
{
    public SCSI_PASS_THROUGH_DIRECT Sptd;
    public uint Filler; // keeps the sense buffer ULONG-aligned, as in the Windows driver samples
    public fixed byte Sense[ScsiIoctl.SenseLength];
}
