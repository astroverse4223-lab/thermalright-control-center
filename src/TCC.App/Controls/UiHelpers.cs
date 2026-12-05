using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TCC.Core.Color;
using Windows.Storage.Pickers;
using Windows.UI;

namespace TCC.App.Controls;

public static class Ui
{
    public static Color ToColor(this Rgb c, byte a = 255) => Color.FromArgb(a, c.R, c.G, c.B);
    public static Rgb ToRgb(this Color c) => new(c.R, c.G, c.B);
    public static SolidColorBrush Brush(this Rgb c, byte a = 255) => new(c.ToColor(a));
    public static Brush Resource(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>Copies BGRA pixels into a WriteableBitmap, creating or resizing it as needed.</summary>
    public static WriteableBitmap UpdateBitmap(WriteableBitmap? bitmap, byte[] bgra, int width, int height)
    {
        if (bitmap is null || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
            bitmap = new WriteableBitmap(width, height);
        using (var stream = bitmap.PixelBuffer.AsStream())
            stream.Write(bgra, 0, Math.Min(bgra.Length, width * height * 4));
        bitmap.Invalidate();
        return bitmap;
    }

    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string message, string primary = "Continue", string close = "Cancel")
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primary,
            CloseButtonText = close,
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public static async Task ShowMessageAsync(XamlRoot root, string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new ScrollViewer { Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }, MaxHeight = 420 },
            CloseButtonText = "OK",
        };
        await dialog.ShowAsync();
    }

    public static async Task<string?> PromptAsync(XamlRoot root, string title, string initial = "", string primary = "OK")
    {
        var box = new TextBox { Text = initial, MinWidth = 320 };
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = box,
            PrimaryButtonText = primary,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }

    private static nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(App.Window!);

    public static async Task<string?> PickOpenFileAsync(params string[] extensions)
    {
        var picker = new FileOpenPicker { ViewMode = PickerViewMode.Thumbnail, SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var e in extensions) picker.FileTypeFilter.Add(e);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    public static async Task<string?> PickSaveFileAsync(string suggestedName, string description, string extension)
    {
        var picker = new FileSavePicker { SuggestedFileName = suggestedName, SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeChoices.Add(description, [extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    public static async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    public static void OpenUrl(string url) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });

    /// <summary>A small rounded pill with text.</summary>
    public static Border Pill(string text, Brush foreground, Color background) => new()
    {
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 2, 8, 2),
        Background = new SolidColorBrush(background),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = foreground },
    };

    public static Color WithAlpha(this Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    public static readonly Color Accent = Color.FromArgb(255, 0x40, 0x9C, 0xFF);
    public static readonly Color Success = Color.FromArgb(255, 0x3D, 0xD6, 0x8C);
    public static readonly Color Warning = Color.FromArgb(255, 0xFF, 0xB0, 0x20);
    public static readonly Color Danger = Color.FromArgb(255, 0xFF, 0x5A, 0x5A);
    public static readonly Color Muted = Color.FromArgb(255, 0x9A, 0xA4, 0xB2);
    public static SolidColorBrush AccentBrush => new(Accent);
    public static SolidColorBrush MutedBrush => new(Muted);
    public static SolidColorBrush White => new(Colors.White);
}
