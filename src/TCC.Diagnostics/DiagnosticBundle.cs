using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TCC.Core;
using TCC.DeviceDiscovery;

namespace TCC.Diagnostics;

/// <summary>Everything the application contributes to a diagnostic bundle.</summary>
public sealed class DiagnosticBundleInput
{
    public required HardwareReport HardwareReport { get; init; }
    /// <summary>Human-readable sensor summary (metric availability and notes).</summary>
    public string? SensorSummary { get; init; }
    /// <summary>Raw settings JSON; media paths are reduced to file names and personal data is redacted.</summary>
    public string? SettingsJson { get; init; }
    /// <summary>Additional "key: value" lines for system.txt (runtime state, device states, queue statistics…).</summary>
    public IReadOnlyList<string> RuntimeInfo { get; init; } = [];
    public string? LogsDirectory { get; init; }
    public string? CrashDirectory { get; init; }
    /// <summary>USB serial strings are removed unless the user opts in.</summary>
    public bool IncludeSerialNumbers { get; init; }
    public int MaxLogFiles { get; init; } = 3;
}

/// <summary>
/// Builds a zip that a user can attach to a bug report. It contains only application data — never documents,
/// browser data or a full system inventory — and is redacted (user name, profile path, computer name, e-mail).
/// A README inside lists exactly what was collected.
/// </summary>
public static class DiagnosticBundle
{
    public static string Create(DiagnosticBundleInput input, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var redact = Redaction.ForCurrentUser();
        var stamp = $"tcc-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}";
        var path = Path.Combine(outputDirectory, stamp + ".zip");
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(outputDirectory, $"{stamp}-{n}.zip"); // two bundles in one second
        var contents = new List<string>();
        // Windows embeds a device's USB serial in instance ids and HID paths, so removing the "serial" fields alone is not enough.
        var serials = input.IncludeSerialNumbers ? [] : KnownSerials(input.HardwareReport);

        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string name, string text, string description)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                foreach (var serial in serials) text = text.Replace(serial, "<removed>", StringComparison.OrdinalIgnoreCase);
                w.Write(redact.Apply(text));
                contents.Add($"  {name,-32} {description}");
            }

            var reportJson = input.HardwareReport.ToJson();
            var reportMd = input.HardwareReport.ToMarkdown();
            if (!input.IncludeSerialNumbers)
            {
                reportJson = RedactSerialsJson(reportJson);
                reportMd = Regex.Replace(reportMd, @"(\|\s*Serial string\s*\|\s*)[^|\r\n]*", "$1<removed> ");
            }
            Add("hardware-report.md", reportMd, "Detected Thermalright devices, drivers and identification results");
            Add("hardware-report.json", reportJson, "Same, machine-readable");
            Add("system.txt", SystemInfo(input), "OS / runtime / application state");
            if (input.SensorSummary is { } sensors) Add("sensors.txt", sensors, "Which sensors are available and why others are not");
            if (input.SettingsJson is { } settings) Add("settings.json", SanitizeSettings(settings), "Application settings (media paths reduced to file names)");

            if (input.LogsDirectory is { } logs && Directory.Exists(logs))
                foreach (var file in new DirectoryInfo(logs).GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(input.MaxLogFiles))
                    Add($"logs/{file.Name}", ReadShared(file.FullName, 4 * 1024 * 1024), "Application log");

            if (input.CrashDirectory is { } crashes && Directory.Exists(crashes))
                foreach (var file in new DirectoryInfo(crashes).GetFiles("*.txt").OrderByDescending(f => f.LastWriteTimeUtc).Take(5))
                    Add($"crash/{file.Name}", ReadShared(file.FullName, 1024 * 1024), "Crash report");

            var readme = new StringBuilder()
                .AppendLine($"{ProductInfo.ProductName} {ProductInfo.Version} diagnostic bundle")
                .AppendLine($"Created {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz}")
                .AppendLine()
                .AppendLine("Contents:")
                .AppendLine(string.Join(Environment.NewLine, contents))
                .AppendLine()
                .AppendLine("Privacy: user name, profile path, computer name and e-mail addresses were replaced with placeholders.")
                .AppendLine(input.IncludeSerialNumbers ? "USB serial strings ARE included (you opted in)." : "USB serial strings were removed.")
                .AppendLine("No documents, browser data, installed-program lists or network information are collected.")
                .ToString();
            var r = zip.CreateEntry("README.txt");
            using var rw = new StreamWriter(r.Open(), new UTF8Encoding(false));
            rw.Write(readme);
        }
        return path;
    }

    private static string SystemInfo(DiagnosticBundleInput input)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Application:   {ProductInfo.ProductName} {ProductInfo.Version}");
        sb.AppendLine($"OS:            {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"Runtime:       {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})");
        sb.AppendLine($"Elevated:      {input.HardwareReport.IsElevated}");
        sb.AppendLine($"Conflicting:   {(input.HardwareReport.ConflictingSoftware.Count == 0 ? "none" : string.Join(", ", input.HardwareReport.ConflictingSoftware))}");
        foreach (var line in input.RuntimeInfo) sb.AppendLine(line);
        return sb.ToString();
    }

    private static List<string> KnownSerials(HardwareReport report) =>
        report.Devices
            .SelectMany(d => d.HidCollections.Select(h => h.SerialNumber).Prepend(d.Descriptors?.SerialNumber))
            .Select(s => s?.Trim())
            .Where(s => s is { Length: >= 4 })
            .Select(s => s!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(s => s.Length)
            .ToList();

    private static string RedactSerialsJson(string json)
    {
        var node = JsonNode.Parse(json);
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var key in o.Select(kv => kv.Key).ToList())
                    {
                        if (key.Contains("serial", StringComparison.OrdinalIgnoreCase) && o[key] is JsonValue) o[key] = "<removed>";
                        else Walk(o[key]);
                    }
                    break;
                case JsonArray a:
                    foreach (var item in a) Walk(item);
                    break;
            }
        }
        Walk(node);
        return node?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? json;
    }

    /// <summary>Reduces any "mediaPath"/"path" string values to their file name.</summary>
    public static string SanitizeSettings(string json)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException) { return "<settings could not be parsed>"; }
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var key in o.Select(kv => kv.Key).ToList())
                    {
                        if (key.EndsWith("path", StringComparison.OrdinalIgnoreCase) && o[key] is JsonValue v && v.TryGetValue<string>(out var s))
                            o[key] = Path.GetFileName(s);
                        else Walk(o[key]);
                    }
                    break;
                case JsonArray a:
                    foreach (var item in a) Walk(item);
                    break;
            }
        }
        Walk(node);
        return node?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "";
    }

    private static string ReadShared(string path, int maxBytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length > maxBytes) fs.Seek(-maxBytes, SeekOrigin.End);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }
}
