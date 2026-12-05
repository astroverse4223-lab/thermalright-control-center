using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using TCC.Infrastructure;
using TCC.Runtime;

namespace TCC.App;

public partial class App : Application
{
    private SingleInstance? _instance;
    private MainWindow? _window;
    private TrayIcon? _tray;
    private ILogger? _log;
    private bool _exiting;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            HandleCrash(e.Exception, "UI thread");
            e.Handled = true;   // keep running: the UI stays usable and the crash is recorded
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) HandleCrash(ex, "background thread"); };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            _log?.LogWarning(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };
    }

    public static new App Current => (App)Application.Current;
    public static AppCore Core { get; private set; } = null!;
    public static AppPaths Paths { get; private set; } = null!;
    public static DispatcherQueue Dispatcher { get; private set; } = null!;
    public static MainWindow? Window => Current._window;

    /// <summary>A crash report written during this session (shown on Home).</summary>
    public static string? SessionCrashReport { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Dispatcher = DispatcherQueue.GetForCurrentThread();
        var commandLine = Environment.GetCommandLineArgs();
        var cleanup = commandLine.Contains(StartupRegistration.UninstallCleanupArgument);
        var exitOnly = cleanup || commandLine.Contains(SingleInstance.ExitArgument);
        _instance = new SingleInstance("ThermalrightControlCenter.Instance");
        if (cleanup) StartupRegistration.RemoveAll();
        if (!_instance.IsFirst || exitOnly)
        {
            // Another instance is running: bring it to the front (or ask it to shut down) and leave.
            if (!_instance.IsFirst)
            {
                if (exitOnly)
                {
                    // Wait for the running instance to finish (fans restored, files released) so an installer can proceed.
                    _instance.SignalExit();
                    _instance.WaitForFirstInstanceExit(TimeSpan.FromSeconds(15));
                    // The lock is released just before the process ends; also wait for the process itself.
                    using var self = System.Diagnostics.Process.GetCurrentProcess();
                    foreach (var other in System.Diagnostics.Process.GetProcessesByName(self.ProcessName).Where(p => p.Id != self.Id))
                        using (other) { try { other.WaitForExit(5000); } catch { /* already gone or not ours */ } }
                }
                else _instance.SignalFirstInstance();
            }
            _instance.Dispose();
            Exit();
            return;
        }
        HookInstanceEvents();

        Paths = new AppPaths();
        Paths.EnsureCreated();
        var loggers = LoggingSetup.Create(Paths, verbose: false);
        _log = loggers.CreateLogger<App>();
        Core = new AppCore(Paths, loggers);
        LoggingSetup.SetVerbose(Core.Settings.Current.VerboseLogging);

        var startMinimized = Environment.GetCommandLineArgs().Contains(StartupRegistration.MinimizedArgument) || Core.Settings.Current.StartMinimized;
        _window = new MainWindow();
        _window.CloseRequested += OnCloseRequested;
        _tray = new TrayIcon(this);
        if (!startMinimized || !Core.Settings.Current.ShowTrayIcon) _window.ShowAndActivate();

        _ = StartCoreAsync();
    }

    private async Task StartCoreAsync()
    {
        try
        {
            await Task.Run(Core.StartAsync);
        }
        catch (Exception ex)
        {
            _log?.LogError(ex, "Back-end start failed");
            HandleCrash(ex, "startup");
        }
    }

    public void ShowMainWindow()
    {
        if (_window is null) return;
        _window.ShowAndActivate();
    }

    public void NavigateTo(string tag)
    {
        ShowMainWindow();
        _window?.Navigate(tag);
    }

    /// <summary>The window's close button: hide to the tray (default) or exit, per settings.</summary>
    private void OnCloseRequested()
    {
        if (_exiting) return;
        if (Core.Settings.Current.CloseBehavior == Profiles.CloseBehavior.MinimizeToTray && Core.Settings.Current.ShowTrayIcon)
        {
            _window?.HideToTray();
            return;
        }
        _ = ExitAsync();
    }

    public bool IsExiting => _exiting;

    /// <summary>Clean shutdown: restore fan control, stop output, save settings, then exit.</summary>
    public async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _window?.SavePlacement();
        try
        {
            await Task.Run(async () => await Core.DisposeAsync()).WaitAsync(TimeSpan.FromSeconds(8));
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "Shutdown did not complete cleanly");
        }
        _tray?.Dispose();
        LoggingSetup.Shutdown();
        _window?.Close();
        // Release the single-instance lock last: "--exit" callers (the installer) wait on it.
        _instance?.Dispose();
        Exit();
    }

    /// <summary>Restarts the application with administrator rights (UAC prompt), for full sensor access.</summary>
    public async Task RestartElevatedAsync()
    {
        // Release the single-instance lock first, otherwise the elevated instance would hand off to this one and exit.
        _instance?.Dispose();
        _instance = null;
        if (Elevation.RestartElevated())
        {
            await ExitAsync();
            return;
        }
        _instance = new SingleInstance("ThermalrightControlCenter.Instance");
        HookInstanceEvents();
    }

    private void HookInstanceEvents()
    {
        if (_instance is null) return;
        _instance.ActivationRequested += () => Dispatcher.TryEnqueue(ShowMainWindow);
        _instance.ExitRequested += () => Dispatcher.TryEnqueue(() => _ = ExitAsync());
    }

    private void HandleCrash(Exception ex, string source)
    {
        try
        {
            _log?.LogCritical(ex, "Unhandled exception ({Source})", source);
            if (Paths is not null) SessionCrashReport = AppCore.WriteCrashReport(Paths, ex, source);
            Core?.Fans?.Controller.RestoreAll();
        }
        catch
        {
            // Never throw from the crash handler.
        }
    }
}
