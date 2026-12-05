using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using TCC.Core;

namespace TCC.Infrastructure;

/// <summary>Elevation and driver presence checks.</summary>
public static class Elevation
{
    public static bool IsElevated => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>PawnIO is the signed kernel driver LibreHardwareMonitor uses for CPU and Super I/O registers.</summary>
    public static bool IsPawnIoInstalled
    {
        get
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
                return key is not null;
            }
            catch { return false; }
        }
    }

    /// <summary>Starts a new elevated instance (UAC prompt). Returns false if the user declined.</summary>
    public static bool RestartElevated(string arguments = "")
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, arguments) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (System.ComponentModel.Win32Exception) // ERROR_CANCELLED
        {
            return false;
        }
    }
}

public enum StartupMode
{
    Disabled,
    /// <summary>HKCU Run key: starts at sign-in with normal rights. No admin needed.</summary>
    Normal,
    /// <summary>Scheduled task with highest privileges: starts elevated at sign-in without a UAC prompt (full sensors).</summary>
    Elevated,
}

/// <summary>Windows start-up registration. Never installs a service.</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string TaskName => $"{ProductInfo.ProductName} (elevated start-up)";
    private static string ValueName => ProductInfo.ProductName;
    public const string MinimizedArgument = "--minimized";
    /// <summary>Command-line switch run by the uninstaller: removes this user's start-up entry.</summary>
    public const string UninstallCleanupArgument = "--uninstall-cleanup";

    /// <summary>
    /// Removes the per-user Run entry and, when elevated, the elevated start-up task. Never throws: used by the
    /// uninstaller, where a failure must not block removal.
    /// </summary>
    public static void RemoveAll()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch { /* best effort */ }
        try
        {
            if (Elevation.IsElevated && TaskExists()) RunSchtasks($"/Delete /F /TN \"{TaskName}\"", throwOnError: false);
        }
        catch { /* best effort */ }
    }

    public static StartupMode Current
    {
        get
        {
            if (TaskExists()) return StartupMode.Elevated;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string ? StartupMode.Normal : StartupMode.Disabled;
        }
    }

    /// <summary>Applies a mode. <see cref="StartupMode.Elevated"/> (and removing it) requires an elevated process.</summary>
    public static void Apply(StartupMode mode)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown executable path");
        using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (mode == StartupMode.Normal) key.SetValue(ValueName, $"\"{exe}\" {MinimizedArgument}");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }

        if (mode == StartupMode.Elevated)
        {
            if (!Elevation.IsElevated) throw new UnauthorizedAccessException("Elevated start-up can only be configured from an elevated instance.");
            RunSchtasks($"/Create /F /TN \"{TaskName}\" /SC ONLOGON /RL HIGHEST /DELAY 0000:10 /TR \"\\\"{exe}\\\" {MinimizedArgument}\"");
        }
        else if (TaskExists())
        {
            if (!Elevation.IsElevated) throw new UnauthorizedAccessException("Removing the elevated start-up task requires administrator rights.");
            RunSchtasks($"/Delete /F /TN \"{TaskName}\"");
        }
    }

    private static bool TaskExists() => RunSchtasks($"/Query /TN \"{TaskName}\"", throwOnError: false) == 0;

    private static int RunSchtasks(string args, bool throwOnError = true)
    {
        using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(10000);
        if (throwOnError && p.ExitCode != 0) throw new InvalidOperationException($"schtasks failed: {err.Trim()}");
        return p.ExitCode;
    }
}

/// <summary>Suspend / resume notifications without a window (PowerRegisterSuspendResumeNotification).</summary>
public sealed unsafe partial class PowerEvents : IDisposable
{
    private const uint DEVICE_NOTIFY_CALLBACK = 2;
    private const uint PBT_APMSUSPEND = 0x4, PBT_APMRESUMESUSPEND = 0x7, PBT_APMRESUMEAUTOMATIC = 0x12;
    private GCHandle _self;
    private nint _registration;
    private readonly nint _params;

    public event Action? Suspending;
    public event Action? Resumed;

    public PowerEvents()
    {
        _self = GCHandle.Alloc(this);
        _params = Marshal.AllocHGlobal(2 * IntPtr.Size);
        ((nint*)_params)[0] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, uint>)&Callback;
        ((nint*)_params)[1] = GCHandle.ToIntPtr(_self);
        PowerRegisterSuspendResumeNotification(DEVICE_NOTIFY_CALLBACK, _params, out _registration);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static uint Callback(nint context, uint type, nint setting)
    {
        try
        {
            if (GCHandle.FromIntPtr(context).Target is PowerEvents p)
            {
                if (type == PBT_APMSUSPEND) p.Suspending?.Invoke();
                else if (type is PBT_APMRESUMEAUTOMATIC or PBT_APMRESUMESUSPEND) p.Resumed?.Invoke();
            }
        }
        catch { /* never throw into the OS */ }
        return 0;
    }

    public void Dispose()
    {
        if (_registration != 0) PowerUnregisterSuspendResumeNotification(_registration);
        _registration = 0;
        if (_self.IsAllocated) _self.Free();
        Marshal.FreeHGlobal(_params);
    }

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerRegisterSuspendResumeNotification(uint flags, nint recipient, out nint registration);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerUnregisterSuspendResumeNotification(nint registration);
}

/// <summary>Ensures one running instance; a second launch signals the first to show its window.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly EventWaitHandle _exit;
    private readonly RegisteredWaitHandle? _wait;
    private readonly RegisteredWaitHandle? _exitWait;

    /// <summary>Command-line switch that asks a running instance to shut down cleanly (used by the installer).</summary>
    public const string ExitArgument = "--exit";

    public SingleInstance(string id)
    {
        _mutex = new Mutex(true, $"Local\\{id}-instance", out var created);
        IsFirst = created;
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\{id}-activate");
        _exit = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\{id}-exit");
        if (IsFirst)
        {
            _wait = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => ActivationRequested?.Invoke(), null, Timeout.Infinite, false);
            _exitWait = ThreadPool.RegisterWaitForSingleObject(_exit, (_, _) => ExitRequested?.Invoke(), null, Timeout.Infinite, false);
        }
    }

    public bool IsFirst { get; }
    public event Action? ActivationRequested;
    public event Action? ExitRequested;

    public void SignalFirstInstance() => _activate.Set();
    public void SignalExit() => _exit.Set();

    /// <summary>Waits until the first instance has released its lock (i.e. has shut down). Second instances only.</summary>
    public bool WaitForFirstInstanceExit(TimeSpan timeout)
    {
        if (IsFirst) return true;
        try
        {
            if (!_mutex.WaitOne(timeout)) return false;
            _mutex.ReleaseMutex();
            return true;
        }
        catch (AbandonedMutexException)
        {
            return true; // the first instance ended without releasing: it is gone either way
        }
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _exitWait?.Unregister(null);
        _activate.Dispose();
        _exit.Dispose();
        if (IsFirst) { try { _mutex.ReleaseMutex(); } catch { } }
        _mutex.Dispose();
    }
}
