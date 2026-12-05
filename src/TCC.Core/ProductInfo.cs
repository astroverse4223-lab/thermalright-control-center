using System.Reflection;

namespace TCC.Core;

/// <summary>
/// Single source of truth for product naming. Change these constants to rebrand the application.
/// </summary>
public static class ProductInfo
{
    public const string ProductName = "Thermalright Control Center";
    public const string ShortName = "TCC";
    /// <summary>Folder name used under %LOCALAPPDATA% / %APPDATA%. Changing it orphans existing settings.</summary>
    public const string DataFolderName = "ThermalrightControlCenter";
    public const string ProjectUrl = "https://github.com/astroverse4223-lab/thermalright-control-center";

    public static string Version =>
        typeof(ProductInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(ProductInfo).Assembly.GetName().Version?.ToString()
        ?? "0.0.0";
}
