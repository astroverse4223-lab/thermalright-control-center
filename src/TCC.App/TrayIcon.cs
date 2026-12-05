using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using Microsoft.UI.Xaml.Controls;
using TCC.Core;

namespace TCC.App;

/// <summary>Notification-area icon with quick actions. Runs without Efficiency Mode so device output is not throttled.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly TaskbarIcon _icon;

    public TrayIcon(App app)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(new MenuFlyoutItem { Text = $"Open {ProductInfo.ShortName}", Command = new RelayCommand(app.ShowMainWindow) });
        menu.Items.Add(new MenuFlyoutSeparator());

        var profiles = new MenuFlyoutSubItem { Text = "Profile" };
        foreach (var p in Profiles.BuiltInProfiles.All)
        {
            var id = p.Id;
            profiles.Items.Add(new MenuFlyoutItem { Text = p.Name, Command = new RelayCommand(() => App.Core.Profiles.Activate(id)) });
        }
        menu.Items.Add(profiles);
        menu.Items.Add(new MenuFlyoutItem { Text = "Lights off / on", Command = new RelayCommand(() => App.Core.Led.SetLightsOff(!App.Core.Led.LightsOff)) });
        menu.Items.Add(new MenuFlyoutItem { Text = "Hardware monitor", Command = new RelayCommand(() => app.NavigateTo("monitor")) });
        menu.Items.Add(new MenuFlyoutItem { Text = "Diagnostics", Command = new RelayCommand(() => app.NavigateTo("diagnostics")) });
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem { Text = "Exit", Command = new RelayCommand(() => _ = app.ExitAsync()) });

        _icon = new TaskbarIcon
        {
            ToolTipText = ProductInfo.ProductName,
            ContextMenuMode = ContextMenuMode.PopupMenu,
            ContextFlyout = menu,
            LeftClickCommand = new RelayCommand(app.ShowMainWindow),
            NoLeftClickDelay = true,
        };
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath)) _icon.Icon = new System.Drawing.Icon(iconPath);
        _icon.Visibility = App.Core.Settings.Current.ShowTrayIcon ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        _icon.ForceCreate(enablesEfficiencyMode: false);
        App.Core.Settings.Changed += area =>
        {
            if (area != "general") return;
            App.Dispatcher.TryEnqueue(() => _icon.Visibility = App.Core.Settings.Current.ShowTrayIcon
                ? Microsoft.UI.Xaml.Visibility.Visible
                : Microsoft.UI.Xaml.Visibility.Collapsed);
        };
    }

    public void Dispose() => _icon.Dispose();
}
