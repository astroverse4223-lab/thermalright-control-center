using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TCC.Infrastructure;

namespace TCC.App.Controls;

/// <summary>
/// Guided PawnIO installation, only on the user's request: explain and ask, download and verify the official installer,
/// run it with administrator rights, then offer the elevated restart that CPU temperature also needs.
/// </summary>
public static class PawnIoDialog
{
    private enum Stage { Confirm, Working, Done }

    public static async Task ShowAsync(XamlRoot root)
    {
        var stage = Stage.Confirm;
        var restart = false;
        var body = new StackPanel { Spacing = 10, MaxWidth = 460 };
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Install the PawnIO driver?",
            Content = body,
            PrimaryButtonText = "Download and install",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        void Say(string text, bool muted = false)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            if (muted) t.Foreground = Ui.MutedBrush;
            body.Children.Add(t);
        }
        void Link(string text, string url)
        {
            var link = new HyperlinkButton { Content = text, Padding = new Thickness(0) };
            link.Click += (_, _) => Ui.OpenUrl(url);
            body.Children.Add(link);
        }

        Say("CPU temperature, CPU power and motherboard fan control need PawnIO, a signed driver made by namazso. LibreHardwareMonitor and FanControl use it too.");
        Say($"This downloads the official PawnIO {PawnIoSetup.Version} installer (3.4 MB) from the publisher's GitHub page, checks that it is exactly the expected file, and runs it. Windows will ask for administrator permission.");
        Say("You can remove PawnIO later in Windows Settings → Apps → Installed apps. Uninstalling this app leaves PawnIO in place, because other programs may use it.", muted: true);
        Link("About PawnIO (pawnio.eu)", PawnIoSetup.HomePage);

        // While the installer runs, the dialog must stay open (Esc included).
        dialog.Closing += (_, e) => { if (stage == Stage.Working) e.Cancel = true; };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (stage == Stage.Done) { restart = true; return; } // "Restart …" closes the dialog
            if (stage != Stage.Confirm) { args.Cancel = true; return; }

            args.Cancel = true;
            var deferral = args.GetDeferral();
            stage = Stage.Working;
            dialog.Title = "Installing PawnIO";
            dialog.IsPrimaryButtonEnabled = false;
            dialog.CloseButtonText = "";
            body.Children.Clear();
            var status = new TextBlock { Text = "Downloading the official installer…", TextWrapping = TextWrapping.Wrap };
            var bar = new ProgressBar { Maximum = 100 };
            body.Children.Add(status);
            body.Children.Add(bar);

            PawnIoInstallResult result;
            try
            {
                var progress = new Progress<double>(f => { bar.Value = f * 100; status.Text = $"Downloading the official installer… {f:P0}"; });
                var path = await PawnIoSetup.DownloadAsync(PawnIoSetup.DownloadDirectory, progress);
                status.Text = "Verified. Waiting for Windows permission, then installing…";
                bar.IsIndeterminate = true;
                try { result = await PawnIoSetup.InstallAsync(path); }
                finally { PawnIoSetup.TryDelete(path); }
            }
            catch (PawnIoVerificationException ex)
            {
                result = new(PawnIoInstallOutcome.Failed, ex.Message);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
            {
                result = new(PawnIoInstallOutcome.Failed, $"The download failed: {ex.Message}");
            }
            App.Core.Loggers.CreateLogger("PawnIoSetup").LogInformation("PawnIO setup finished: {Outcome} (exit code {Code}) {Message}",
                result.Outcome, result.ExitCode, result.Message);

            stage = Stage.Done;
            body.Children.Clear();
            dialog.IsPrimaryButtonEnabled = true;
            dialog.PrimaryButtonText = "";
            dialog.CloseButtonText = "OK";
            dialog.DefaultButton = ContentDialogButton.Close;
            switch (result.Outcome)
            {
                case PawnIoInstallOutcome.Installed:
                    dialog.Title = "PawnIO is installed";
                    Say(result.Message);
                    Say(Elevation.IsElevated
                        ? "Restart this app so its sensors start using the driver."
                        : "Windows only lets programs with administrator rights read CPU temperature, so restart this app with full sensor access. " +
                          "To do that automatically at every sign-in, choose Settings → Start with Windows → On, with full sensor access.");
                    dialog.PrimaryButtonText = Elevation.IsElevated ? "Restart now" : "Restart with full sensor access";
                    dialog.CloseButtonText = "Later";
                    dialog.DefaultButton = ContentDialogButton.Primary;
                    break;
                case PawnIoInstallOutcome.InstalledRestartRequired:
                    dialog.Title = "Restart Windows to finish";
                    Say(result.Message);
                    Say("After restarting, open this app and choose Hardware Monitor → Restart with full sensor access.");
                    break;
                case PawnIoInstallOutcome.Declined:
                    dialog.Title = "Nothing was installed";
                    Say(result.Message);
                    break;
                default:
                    dialog.Title = "PawnIO was not installed";
                    Say(result.Message);
                    Say("You can install it yourself from the PawnIO website.", muted: true);
                    Link("Open pawnio.eu", PawnIoSetup.HomePage);
                    break;
            }
            deferral.Complete();
        };

        await dialog.ShowAsync();
        if (restart) await App.Current.RestartElevatedAsync();
    }
}
