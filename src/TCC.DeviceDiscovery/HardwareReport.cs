using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TCC.Core;
using TCC.Core.Devices;

namespace TCC.DeviceDiscovery;

/// <summary>Result of an (optional) identification handshake, attached to the report.</summary>
public sealed record IdentificationResult(
    string DeviceKey,
    bool Success,
    string? Model,
    string? ModelCode,
    int? LedCount,
    int? ZoneCount,
    byte? PmByte,
    byte? SubByte,
    bool FromCache,
    string? RawResponseHex,
    string? Error);

/// <summary>Hardware diagnostic report. Contains device facts only: no user files, names or unrelated system data.</summary>
public sealed record HardwareReport
{
    public DateTimeOffset GeneratedAt { get; init; } = DateTimeOffset.Now;
    public string ApplicationVersion { get; init; } = ProductInfo.Version;
    public string OsVersion { get; init; } = Environment.OSVersion.VersionString;
    public bool IsElevated { get; init; }
    public IReadOnlyList<DiscoveredDevice> Devices { get; init; } = [];
    public IReadOnlyList<IdentificationResult> Identifications { get; init; } = [];
    public IReadOnlyList<string> ConflictingSoftware { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Processes of the original vendor software that would compete for the same USB devices.</summary>
    public static IReadOnlyList<string> FindConflictingSoftware()
    {
        string[] names = ["TRCC", "USBLCD", "USBLCDNEW", "TRCCCAP"];
        var found = new List<string>();
        foreach (var n in names)
        {
            try
            {
                var procs = Process.GetProcessesByName(n);
                if (procs.Length > 0) found.Add($"{n}.exe (running, {procs.Length} process(es))");
                foreach (var p in procs) p.Dispose();
            }
            catch { /* access denied etc. */ }
        }
        return found;
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(), new UsbIdJsonConverter() },
    };

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {ProductInfo.ProductName} — Hardware Diagnostic Report");
        sb.AppendLine();
        sb.AppendLine($"- Generated: {GeneratedAt:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"- Application version: {ApplicationVersion}");
        sb.AppendLine($"- Operating system: {OsVersion}");
        sb.AppendLine($"- Running elevated: {(IsElevated ? "yes" : "no")}");
        sb.AppendLine($"- Thermalright candidates found: {Devices.Count}");
        sb.AppendLine();

        if (ConflictingSoftware.Count > 0)
        {
            sb.AppendLine("## Conflicting software");
            foreach (var c in ConflictingSoftware) sb.AppendLine($"- ⚠ {c} — close it before controlling devices from this application.");
            sb.AppendLine();
        }

        if (Devices.Count == 0)
        {
            sb.AppendLine("No Thermalright USB devices were found. Check the internal USB header cable of the cooler/AIO and that the device appears in Device Manager.");
        }

        foreach (var d in Devices)
        {
            var ident = Identifications.FirstOrDefault(i => i.DeviceKey == d.Key);
            sb.AppendLine($"## {d.Key} — {ident?.Model ?? d.DisplayName}");
            sb.AppendLine();
            sb.AppendLine("| Property | Value |");
            sb.AppendLine("|---|---|");
            Row(sb, "USB VID:PID", d.UsbId.ToString());
            Row(sb, "Protocol family", d.Family.ToString());
            Row(sb, "Detection confidence", $"{(ident is { Success: true } ? DetectionConfidence.Confirmed : d.Confidence)} — {d.ConfidenceReason}");
            if (d.Catalog is not null)
            {
                Row(sb, "Support level", DeviceScanner.Describe(d.Catalog.Support));
                if (d.Family == DeviceFamily.HidLed && KnownDevices.HardwareVerifiedLedModels.Count > 0)
                    Row(sb, "Hardware-verified models", string.Join(", ", KnownDevices.HardwareVerifiedLedModels.Keys));
                Row(sb, "Catalog products", string.Join(", ", d.Catalog.KnownProducts));
            }
            Row(sb, "Bus-reported name", d.Pnp.BusReportedDescription);
            Row(sb, "Windows name", d.Pnp.DisplayName);
            Row(sb, "Manufacturer string", d.Descriptors?.Manufacturer ?? d.HidCollections.FirstOrDefault()?.Manufacturer);
            Row(sb, "Product string", d.Descriptors?.Product ?? d.HidCollections.FirstOrDefault()?.Product);
            Row(sb, "Serial string", d.Descriptors?.SerialNumber ?? d.HidCollections.FirstOrDefault()?.SerialNumber);
            Row(sb, "Device release", d.Descriptors is null ? null : $"0x{d.Descriptors.DeviceRelease:X4}");
            Row(sb, "USB version / speed", d.Descriptors is null ? null : $"USB {d.Descriptors.UsbVersionText}, {d.Descriptors.Speed}");
            Row(sb, "Max power", d.Descriptors?.MaxPowerMilliamps is { } mA ? $"{mA} mA" : null);
            Row(sb, "Driver", $"{d.DriverService} — {d.DriverNote}");
            Row(sb, "Driver version", d.Pnp.DriverVersion is null ? null : $"{d.Pnp.DriverVersion} ({d.Pnp.DriverProvider})");
            Row(sb, "Location", d.Location);
            if (ident is not null)
            {
                Row(sb, "Identification", ident.Success
                    ? $"OK{(ident.FromCache ? " (from cache — handshake already used this power cycle)" : "")}: {ident.Model} [{ident.ModelCode}], PM=0x{ident.PmByte:X2} SUB=0x{ident.SubByte:X2}"
                    : $"Failed: {ident.Error}");
                Row(sb, "LED count / zones", ident.LedCount is null ? null : $"{ident.LedCount} LEDs, {ident.ZoneCount} zone(s)");
                Row(sb, "Display resolution", "Not applicable (segment/LED display, no pixel panel)");
                Row(sb, "Raw handshake reply", ident.RawResponseHex);
            }
            sb.AppendLine();

            if (d.Descriptors is { Interfaces.Count: > 0 })
            {
                sb.AppendLine("**Interfaces and endpoints**");
                sb.AppendLine();
                foreach (var i in d.Descriptors.Interfaces)
                {
                    sb.AppendLine($"- Interface {i.Number} (alt {i.AlternateSetting}): class {i.ClassName} sub 0x{i.SubClass:X2} proto 0x{i.Protocol:X2}" +
                                  (i.HidReportDescriptorLength is { } l ? $", HID report descriptor {l} bytes" : "") +
                                  (i.Name is null ? "" : $", \"{i.Name}\""));
                    foreach (var e in i.Endpoints) sb.AppendLine($"  - {e}");
                }
                sb.AppendLine();
            }
            else if (d.DescriptorError is not null)
            {
                sb.AppendLine($"Descriptors unavailable: {d.DescriptorError}");
                sb.AppendLine();
            }

            if (d.HidCollections.Count > 0)
            {
                sb.AppendLine("**HID collections**");
                sb.AppendLine();
                foreach (var h in d.HidCollections)
                {
                    var c = h.Capabilities;
                    sb.AppendLine(c is null
                        ? $"- {h.InstanceId}: capabilities unavailable ({h.OpenError})"
                        : $"- Usage page 0x{c.UsagePage:X4} usage 0x{c.Usage:X4}; input {c.InputReportLength} B, output {c.OutputReportLength} B, feature {c.FeatureReportLength} B (lengths include the report-id byte)" +
                          (h == d.ControlCollection ? " ← control channel" : ""));
                }
                sb.AppendLine();
            }

            foreach (var w in d.Warnings) sb.AppendLine($"> ⚠ {w}");
            if (d.Warnings.Count > 0) sb.AppendLine();
        }

        if (Notes.Count > 0)
        {
            sb.AppendLine("## Notes");
            foreach (var n in Notes) sb.AppendLine($"- {n}");
        }
        return sb.ToString();
    }

    private static void Row(StringBuilder sb, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        sb.AppendLine($"| {key} | {value.Replace("|", "\\|")} |");
    }

    private sealed class UsbIdJsonConverter : JsonConverter<UsbId>
    {
        public override UsbId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            UsbId.Parse(reader.GetString() ?? "");

        public override void Write(Utf8JsonWriter writer, UsbId value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}
