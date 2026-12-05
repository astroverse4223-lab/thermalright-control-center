using System.Globalization;
using System.Text.RegularExpressions;

namespace TCC.Core.Devices;

/// <summary>USB vendor/product identifier pair.</summary>
public readonly partial record struct UsbId(ushort Vid, ushort Pid)
{
    public override string ToString() => $"{Vid:X4}:{Pid:X4}";

    /// <summary>Parses "0416:8001", "VID_0416&amp;PID_8001" or a full PnP instance id.</summary>
    public static bool TryParse(string? text, out UsbId id)
    {
        id = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var m = PnpPattern().Match(text);
        if (!m.Success) m = ColonPattern().Match(text);
        if (!m.Success) return false;

        id = new UsbId(
            ushort.Parse(m.Groups["vid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            ushort.Parse(m.Groups["pid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        return true;
    }

    public static UsbId Parse(string text) =>
        TryParse(text, out var id) ? id : throw new FormatException($"Not a USB id: '{text}'");

    [GeneratedRegex(@"VID_(?<vid>[0-9A-Fa-f]{4}).*?PID_(?<pid>[0-9A-Fa-f]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex PnpPattern();

    [GeneratedRegex(@"^\s*(?:0x)?(?<vid>[0-9A-Fa-f]{4})\s*:\s*(?:0x)?(?<pid>[0-9A-Fa-f]{4})\s*$")]
    private static partial Regex ColonPattern();
}
