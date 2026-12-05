using System.Runtime.InteropServices;
using TCC.Core.Sensors;

namespace TCC.HardwareMonitoring;

/// <summary>
/// Fallback source using documented Windows APIs that need no driver or elevation:
/// CPU utilization (GetSystemTimes), effective CPU clock (PDH, the Task Manager method) and physical memory
/// (GlobalMemoryStatusEx).
/// </summary>
public sealed partial class OsSensorSource : ISensorSource
{
    private long _lastIdle, _lastKernel, _lastUser;
    private nint _pdhQuery, _perfCounter, _freqCounter;

    public string Name => "Windows";
    public int Priority => 10;
    public IReadOnlyList<SensorAvailabilityNote> Notes => [];

    public void Open()
    {
        GetSystemTimes(out _lastIdle, out _lastKernel, out _lastUser);
        if (PdhOpenQueryW(null, 0, out _pdhQuery) == 0)
        {
            if (PdhAddEnglishCounterW(_pdhQuery, @"\Processor Information(_Total)\% Processor Performance", 0, out _perfCounter) != 0) _perfCounter = 0;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\Processor Information(_Total)\Processor Frequency", 0, out _freqCounter) != 0) _freqCounter = 0;
            PdhCollectQueryData(_pdhQuery);
        }
    }

    public void Sample(SnapshotBuilder b)
    {
        if (_pdhQuery != 0 && _perfCounter != 0 && _freqCounter != 0 && PdhCollectQueryData(_pdhQuery) == 0
            && TryRead(_perfCounter, out var perf) && TryRead(_freqCounter, out var baseMhz) && baseMhz > 0)
        {
            b.TrySet(MetricId.CpuClock, baseMhz * perf / 100.0, Name);
        }

        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            long dIdle = idle - _lastIdle, dKernel = kernel - _lastKernel, dUser = user - _lastUser;
            var total = dKernel + dUser; // kernel time includes idle time
            if (total > 0) b.TrySet(MetricId.CpuLoad, Math.Clamp(100.0 * (total - dIdle) / total, 0, 100), Name);
            (_lastIdle, _lastKernel, _lastUser) = (idle, kernel, user);
        }

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            var totalMb = mem.ullTotalPhys / 1048576.0;
            var usedMb = (mem.ullTotalPhys - mem.ullAvailPhys) / 1048576.0;
            b.TrySet(MetricId.RamLoad, mem.dwMemoryLoad, Name);
            b.TrySet(MetricId.RamUsed, usedMb, Name);
            b.RamTotalMb ??= totalMb;
        }
    }

    public void Dispose()
    {
        if (_pdhQuery != 0) PdhCloseQuery(_pdhQuery);
        _pdhQuery = 0;
    }

    private static bool TryRead(nint counter, out double value)
    {
        value = 0;
        if (PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE, out _, out var v) != 0 || v.CStatus != 0) return false;
        value = v.DoubleValue;
        return true;
    }

    private const uint PDH_FMT_DOUBLE = 0x00000200;

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE
    {
        public uint CStatus;
        public double DoubleValue; // union; aligned at offset 8 on x64
    }

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhOpenQueryW(string? dataSource, nint userData, out nint query);

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounterW(nint query, string path, nint userData, out nint counter);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCloseQuery(nint query);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out long idle, out long kernel, out long user);
}
