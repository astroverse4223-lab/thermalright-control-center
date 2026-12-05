using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TCC.App.Pages;

/// <summary>Base page: runs <see cref="OnTick"/> on the UI thread while the page is visible.</summary>
public class TccPage : Page
{
    private readonly DispatcherTimer _timer = new();

    protected TccPage()
    {
        _timer.Tick += (_, _) => SafeTick();
        Loaded += (_, _) =>
        {
            _timer.Interval = TickInterval;
            SafeTick();
            _timer.Start();
            OnShown();
            if (App.Window is { } w) w.ShownChanged += OnWindowShownChanged;
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            OnHidden();
            if (App.Window is { } w) w.ShownChanged -= OnWindowShownChanged;
        };
    }

    /// <summary>True while the main window is visible; pages skip work (refresh, previews) while it is in the tray.</summary>
    protected static bool WindowShown => App.Window?.IsShown ?? false;

    private void OnWindowShownChanged(bool shown)
    {
        if (shown)
        {
            SafeTick();
            _timer.Start();
        }
        else _timer.Stop();
        try { OnWindowVisibilityChanged(shown); }
        catch { /* page may be unloading */ }
    }

    /// <summary>Called when the window is hidden to / restored from the notification area while this page is current.</summary>
    protected virtual void OnWindowVisibilityChanged(bool shown) { }

    protected virtual TimeSpan TickInterval => TimeSpan.FromSeconds(1);

    protected virtual void OnTick() { }
    protected virtual void OnShown() { }
    protected virtual void OnHidden() { }

    private void SafeTick()
    {
        try { OnTick(); }
        catch (Exception ex) { Microsoft.Extensions.Logging.LoggerExtensions.LogDebug(App.Core.Loggers.CreateLogger(GetType().Name), ex, "Page refresh failed"); }
    }

    /// <summary>Runs an action on the UI thread (for events raised by background services).</summary>
    protected static void OnUi(Action action) => App.Dispatcher.TryEnqueue(() =>
    {
        try { action(); }
        catch { /* page may be unloading */ }
    });

    /// <summary>Like <see cref="OnUi"/> for live previews: dropped while the window is hidden, nobody can see them.</summary>
    protected static void OnUiPreview(Action action)
    {
        if (!WindowShown) return;
        OnUi(action);
    }
}
