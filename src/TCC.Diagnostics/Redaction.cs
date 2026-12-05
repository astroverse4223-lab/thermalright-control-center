using System.Text.RegularExpressions;

namespace TCC.Diagnostics;

/// <summary>
/// Removes personal information from text before it leaves the machine: the user profile path, user name, computer
/// name and e-mail addresses. Hardware model names are kept because they are needed to diagnose compatibility.
/// </summary>
public sealed partial class Redaction
{
    private readonly List<(Regex Pattern, string Replacement)> _rules = [];

    public Redaction(string? userProfile, string? userName, string? machineName)
    {
        // E-mail first: an address whose local part is the user name would otherwise become "<user>@domain".
        _rules.Add((EmailPattern(), "<email>"));
        if (!string.IsNullOrWhiteSpace(userProfile))
            _rules.Add((new Regex(Regex.Escape(userProfile.TrimEnd('\\')), RegexOptions.IgnoreCase), "%USERPROFILE%"));
        if (!string.IsNullOrWhiteSpace(userName) && userName.Length >= 3)
            _rules.Add((new Regex($@"(?<![\w]){Regex.Escape(userName)}(?![\w])", RegexOptions.IgnoreCase), "<user>"));
        if (!string.IsNullOrWhiteSpace(machineName) && machineName.Length >= 3)
            _rules.Add((new Regex($@"(?<![\w]){Regex.Escape(machineName)}(?![\w])", RegexOptions.IgnoreCase), "<computer>"));
    }

    public static Redaction ForCurrentUser() =>
        new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);

    public string Apply(string text)
    {
        foreach (var (pattern, replacement) in _rules) text = pattern.Replace(text, replacement);
        return text;
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailPattern();
}
