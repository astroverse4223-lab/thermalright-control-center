using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using TCC.App.Pages;
using TCC.Core;
using TCC.Core.Devices;
using TCC.DeviceDiscovery;
using Windows.Graphics;

namespace TCC.App;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> PageTypes = new()
    {
        ["home"] = typeof(HomePage),
        ["devices"] = typeof(DevicesPage),
        ["studio"] = typeof(StudioPage),
        ["themes"] = typeof(ThemesPage),
        ["monitor"] = typeof(MonitorPage),
        ["lighting"] = typeof(LightingPage),
        ["fans"] = typeof(FansPage),
        ["profiles"] = typeof(ProfilesPage),
        ["settings"] = typeof(SettingsPage),
        ["diagnostics"] = typeof(DiagnosticsPage),
    };

    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public MainWindow()
    {
        InitializeComponent();
        Title = ProductInfo.ProductName;
        TitleText.Text = ProductInfo.ProductName;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        try { SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.BaseAlt }; }
        catch { Root.Background = (Brush)Application.Current.Resources["GraphiteBackgroundBrush"]; }

        RestorePlacement();
        AppWindow.Closing += (_, e) =>
        {
            if (App.Current.IsExiting) return;
            e.Cancel = true;
            CloseRequested?.Invoke();
        };

        var start = App.Core.Settings.Current.FirstRunCompleted ? App.Core.Settings.Current.LastPage : "home";
        Navigate(PageTypes.ContainsKey(start) ? start : "home");
        _statusTimer.Tick += (_, _) => { if (IsShown) UpdateStatus(); };
        _statusTimer.Start();
        UpdateStatus();
    }

    /// <summary>The user pressed the window's close button.</summary>
    public event Action? CloseRequested;

    public void Navigate(string tag)
    {
        if (!PageTypes.TryGetValue(tag, out var type)) return;
        var item = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        if (item is not null && !ReferenceEquals(Nav.SelectedItem, item))
        {
            Nav.SelectedItem = item;   // raises SelectionChanged → navigates
            return;
        }
        if (ContentFrame.CurrentSourcePageType != type)
            ContentFrame.Navigate(type, null, new EntranceNavigationTransitionInfo());
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem { Tag: string tag } || !PageTypes.TryGetValue(tag, out var type)) return;
        if (ContentFrame.CurrentSourcePageType != type)
            ContentFrame.Navigate(type, null, new EntranceNavigationTransitionInfo());
        App.Core.Settings.Update("ui", s => s.LastPage = tag);
    }

    private void UpdateStatus()
    {
        var devices = App.Core.Devices.Devices;
        var connected = devices.Count(d => d.Status == ManagedDeviceStatus.Connected);
        var real = devices.Count(d => !d.IsSimulated);
        DeviceStatusText.Text = devices.Count == 0
            ? "No devices"
            : $"{connected} connected · {real} hardware{(devices.Any(d => d.IsSimulated) ? " · simulated present" : "")}";
        SimulationBadge.Visibility = devices.Any(d => d.IsSimulated) ? Visibility.Visible : Visibility.Collapsed;
        var profile = App.Core.Profiles.Active;
        var rule = App.Core.Profiles.ActiveRule;
        ProfileBadgeText.Text = (profile?.Name ?? "No profile") + (rule is not null ? $" · auto: {rule.Name}" : "") + (App.Core.Led.LightsOff ? " · lights off" : "");
    }

    /// <summary>False while the window is hidden in the notification area (or never shown): pages pause their refresh.</summary>
    public bool IsShown { get; private set; }
    public event Action<bool>? ShownChanged;

    private void SetShown(bool shown)
    {
        if (IsShown == shown) return;
        IsShown = shown;
        ShownChanged?.Invoke(shown);
        if (shown) UpdateStatus();
    }

    public void ShowAndActivate()
    {
        AppWindow.Show();
        SetShown(true);
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Activate();
    }

    public void HideToTray()
    {
        AppWindow.Hide();
        SetShown(false);
    }

    private void RestorePlacement()
    {
        var w = App.Core.Settings.Current.Window;
        var width = Math.Max(1000, w.Width);
        var height = Math.Max(680, w.Height);
        if (w.X is { } x && w.Y is { } y && IsOnScreen(x, y))
            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        else
            AppWindow.Resize(new SizeInt32(width, height));
        if (w.Maximized && AppWindow.Presenter is OverlappedPresenter p) p.Maximize();
    }

    private static bool IsOnScreen(int x, int y)
    {
        var area = DisplayArea.GetFromPoint(new PointInt32(x + 40, y + 20), DisplayAreaFallback.None);
        return area is not null;
    }

    public void SavePlacement()
    {
        var maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        var pos = AppWindow.Position;
        var size = AppWindow.Size;
        App.Core.Settings.Update("ui", s =>
        {
            s.Window.Maximized = maximized;
            if (!maximized && size.Width > 0)
            {
                s.Window.X = pos.X;
                s.Window.Y = pos.Y;
                s.Window.Width = size.Width;
                s.Window.Height = size.Height;
            }
        });
        App.Core.Settings.SaveNow();
    }
}
