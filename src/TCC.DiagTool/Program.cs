using System.Security.Principal;
using TCC.Core;
using TCC.Core.Color;
using TCC.Core.Devices;
using TCC.DeviceDiscovery;
using TCC.Protocols.Led;
using TCC.Usb;

// tcc-diag: hardware discovery / identification utility.
//   scan                      Passive scan. Sends NOTHING to any device.
//   identify [--key K]        Sends the documented identification handshake to High-confidence LED controllers only.
//   report [--identify] [--out DIR]   Writes Markdown + JSON reports.
//   led-color #RRGGBB [--key K]       Lights every LED of an identified controller.
//   led-test [--key K]        Cycles red / green / blue / white / off.
//   sensor-log [--seconds N] [--smoothing S] [--out FILE]   CSV of all temperature sensors once a second (read-only).

var verb = args.FirstOrDefault()?.ToLowerInvariant() ?? "scan";
string? Opt(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
bool Flag(string name) => args.Contains(name);

var cachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    ProductInfo.DataFolderName, "led_probe_cache.json");
var cache = new FileLedProbeCache(cachePath);
var scanner = new DeviceScanner();

try
{
    switch (verb)
    {
        case "scan":
        {
            var report = BuildReport(scanner.Scan(new ScanOptions { ReadDescriptors = !Flag("--no-descriptors") }), []);
            Console.WriteLine(report.ToMarkdown());
            return 0;
        }
        case "identify":
        {
            var devices = scanner.Scan();
            var results = await IdentifyAll(devices, Opt("--key"));
            Console.WriteLine(BuildReport(devices, results).ToMarkdown());
            return results.All(r => r.Success) ? 0 : 2;
        }
        case "report":
        {
            var devices = scanner.Scan();
            var results = Flag("--identify") ? await IdentifyAll(devices, Opt("--key")) : [];
            var report = BuildReport(devices, results);
            var dir = Opt("--out") ?? Environment.CurrentDirectory;
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var md = Path.Combine(dir, $"tcc-hardware-report-{stamp}.md");
            var json = Path.Combine(dir, $"tcc-hardware-report-{stamp}.json");
            await File.WriteAllTextAsync(md, report.ToMarkdown());
            await File.WriteAllTextAsync(json, report.ToJson());
            Console.WriteLine($"Wrote {md}\nWrote {json}");
            return 0;
        }
        case "led-color":
        {
            var color = Rgb.Parse(args.ElementAtOrDefault(1) ?? throw new ArgumentException("Usage: led-color #RRGGBB"));
            await using var dev = await ConnectLed(scanner.Scan(), Opt("--key"));
            await dev.SendFrameAsync(Enumerable.Repeat(color, dev.Layout!.LedCount).ToArray());
            Console.WriteLine($"Sent {color} to all {dev.Layout.LedCount} LEDs of {dev.Identity.DisplayName}. Queue: {dev.Statistics}");
            return 0;
        }
        case "led-test":
        {
            await using var dev = await ConnectLed(scanner.Scan(), Opt("--key"));
            foreach (var (name, c) in new[] { ("red", new Rgb(255, 0, 0)), ("green", new Rgb(0, 255, 0)), ("blue", new Rgb(0, 0, 255)), ("white", Rgb.White), ("off", Rgb.Black) })
            {
                Console.WriteLine($"  {name}");
                await dev.SendFrameAsync(Enumerable.Repeat(c, dev.Layout!.LedCount).ToArray());
                await Task.Delay(1200);
            }
            Console.WriteLine($"Done. Queue: {dev.Statistics}");
            return 0;
        }
        case "sensors":
        {
            await using var monitor = new TCC.HardwareMonitoring.HardwareMonitor(
                [new TCC.HardwareMonitoring.LibreHardwareMonitorSource(), new TCC.HardwareMonitoring.OsSensorSource()]);
            await monitor.StartAsync();
            while (monitor.Current.Timestamp == DateTimeOffset.MinValue) await Task.Delay(100); await Task.Delay(1500); // two samples so load counters have a delta
            var snap = monitor.Current;
            Console.WriteLine($"CPU: {snap.CpuName}\nGPU: {snap.GpuName}\nBoard: {snap.MotherboardName}\n");
            foreach (var id in Enum.GetValues<TCC.Core.Sensors.MetricId>())
                Console.WriteLine($"  {id,-24} {(snap.Get(id) is { } v ? $"{v,10:0.0}  [{snap.MetricSources.GetValueOrDefault(id, "computed")}]" : "      n/a")}");
            Console.WriteLine($"\nFans: {string.Join("; ", snap.Fans.Select(f => $"{f.Name}={f.Rpm?.ToString("0") ?? "n/a"} rpm"))}");
            Console.WriteLine($"Raw sensors: {snap.Sensors.Count}");
            if (Flag("--raw"))
                foreach (var s in snap.Sensors) Console.WriteLine($"  {s.HardwareType,-12} {s.HardwareName,-30} {s.Kind,-11} {s.Name,-28} {s.Value?.ToString("0.##") ?? "-"}");
            foreach (var n in monitor.AvailabilityNotes) Console.WriteLine($"! {n.Area}: {n.Message}\n    → {n.Remedy}");
            return 0;
        }
        case "sensor-log":
        {
            // Records every temperature sensor and the CPU load once per sample, next to the CPU temperature the LED
            // digits show (with --smoothing seconds, as in the app), to see which sensors swing and by how much.
            var seconds = int.TryParse(Opt("--seconds"), out var sec) ? Math.Clamp(sec, 5, 3600) : 60;
            var smoothing = double.TryParse(Opt("--smoothing"), System.Globalization.CultureInfo.InvariantCulture, out var sm) ? sm : 15;
            var outPath = Opt("--out") ?? Path.Combine(Environment.CurrentDirectory, $"sensor-log-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            await using var monitor = new TCC.HardwareMonitoring.HardwareMonitor(
                [new TCC.HardwareMonitoring.LibreHardwareMonitorSource(), new TCC.HardwareMonitoring.OsSensorSource()]);
            await monitor.StartAsync();
            while (monitor.Current.Timestamp == DateTimeOffset.MinValue) await Task.Delay(100);
            var first = monitor.Current;
            var columns = first.Sensors
                .Where(x => x.Kind == TCC.Core.Sensors.SensorKind.Temperature || (x.Kind == TCC.Core.Sensors.SensorKind.Load && x.Name == "CPU Total"))
                .Select(x => (x.Id, Header: $"{x.HardwareName}: {x.Name}".Replace(",", " ").Replace("\"", "'"))).ToList();
            var smoother = new TCC.Core.Sensors.MetricSmoother();
            await using var csv = new StreamWriter(outPath, append: false, new System.Text.UTF8Encoding(false));
            await csv.WriteLineAsync(string.Join(",", new[] { "seconds", "app CPU temperature", $"digits ({smoothing:0.#} s smoothing)" }.Concat(columns.Select(c => c.Header))));
            Console.WriteLine($"Recording {columns.Count} sensors for {seconds} s to {outPath} (elevated={new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)})");
            var start = first.Timestamp;
            var last = DateTimeOffset.MinValue;
            while ((monitor.Current.Timestamp - start).TotalSeconds < seconds)
            {
                var snap = monitor.Current;
                if (snap.Timestamp == last) { await Task.Delay(50); continue; }
                last = snap.Timestamp;
                var shown = smoother.Smooth(snap, TimeSpan.FromSeconds(smoothing)).Get(TCC.Core.Sensors.MetricId.CpuTemperature);
                var values = snap.Sensors.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().Value);
                string F(double? v) => v?.ToString("0.##", inv) ?? "";
                await csv.WriteLineAsync(string.Join(",", new[] { ((snap.Timestamp - start).TotalSeconds).ToString("0.0", inv),
                        F(snap.Get(TCC.Core.Sensors.MetricId.CpuTemperature)), F(shown) }
                    .Concat(columns.Select(c => F(values.GetValueOrDefault(c.Id))))));
            }
            Console.WriteLine("Done.");
            return 0;
        }
        case "theme-render":
        {
            // Renders every built-in theme (or a media file) with live sensors to PNGs — what an LCD would receive.
            var size = (Opt("--size") ?? "320x320").Split('x');
            int w = int.Parse(size[0]), h = int.Parse(size[1]);
            var outDir = Opt("--out") ?? Path.Combine(Environment.CurrentDirectory, "theme-render");
            Directory.CreateDirectory(outDir);
            await using var monitor = new TCC.HardwareMonitoring.HardwareMonitor(
                [new TCC.HardwareMonitoring.LibreHardwareMonitorSource(), new TCC.HardwareMonitoring.OsSensorSource()]);
            await monitor.StartAsync();
            while (monitor.Current.Timestamp == DateTimeOffset.MinValue) await Task.Delay(100);
            await Task.Delay(2500); // a few history samples for graphs
            var rotation = int.TryParse(Opt("--rotate"), out var rot) ? rot : 0;
            var contents = new List<TCC.Display.IDisplayContent>();
            if (Opt("--media") is { } media)
            {
                var src = TCC.Display.FrameSourceFactory.Open(media);
                Console.WriteLine($"Media: {src.Width}x{src.Height}, duration {src.Duration?.ToString() ?? "still"}");
                contents.Add(new TCC.Display.MediaContent(src, Path.GetFileName(media)));
            }
            else
            {
                contents.AddRange(TCC.LcdStudio.StarterThemes.Create(w, h)
                    .Select(t => new TCC.LcdStudio.ThemeContent(t, null, () => monitor.Current, monitor.History)));
            }
            foreach (var content in contents)
            {
                await using var display = new TCC.Display.DisplayController(rotation is 90 or 270 ? h : w, rotation is 90 or 270 ? w : h);
                display.Options = new TCC.Display.DisplayOptions { Rotation = rotation };
                display.SetContent(content);
                var frames = Opt("--media") is null ? 1 : 4;
                for (var i = 0; i < frames; i++)
                {
                    if (i > 0) await Task.Delay(700);
                    var frame = display.RenderOnce()!;
                    using var bmp = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(frame.Width, frame.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));
                    System.Runtime.InteropServices.Marshal.Copy(frame.Bgra, 0, bmp.GetPixels(), frame.Bgra.Length);
                    var file = Path.Combine(outDir, $"{string.Concat(content.Name.Split(Path.GetInvalidFileNameChars()))}-{w}x{h}{(frames > 1 ? $"-{i}" : "")}.png");
                    await using var fs = File.Create(file);
                    bmp.Encode(fs, SkiaSharp.SKEncodedImageFormat.Png, 100);
                    Console.WriteLine($"  {file}  ({frame.RenderMs:0.0} ms)");
                }
            }
            return 0;
        }
        case "led-live":
        {
            // End-to-end: real sensors → effect engine → segment layout → command queue → device.
            var seconds = int.TryParse(Opt("--seconds"), out var sec) ? sec : 15;
            await using var dev = await ConnectLed(scanner.Scan(), Opt("--key"));
            await using var monitor = new TCC.HardwareMonitoring.HardwareMonitor(
                [new TCC.HardwareMonitoring.LibreHardwareMonitorSource(), new TCC.HardwareMonitoring.OsSensorSource()]);
            await monitor.StartAsync();
            while (monitor.Current.Timestamp == DateTimeOffset.MinValue) await Task.Delay(100);
            var layout = TCC.Lighting.Segments.SegmentLayouts.For((LedStyle)dev.Layout!.StyleId, dev.Layout!.StyleSub);
            var settings = new TCC.Lighting.LedDeviceSettings { PageSeconds = 3 };
            if (Opt("--mode") is { } mode) settings.Global.Mode = Enum.Parse<TCC.Lighting.LedEffectMode>(mode, true);
            await using var controller = new TCC.Lighting.LedController(layout, monitor, settings) { Device = dev };
            var lastPage = -1;
            controller.FrameRendered += f =>
            {
                if (f.Page == lastPage) return;
                lastPage = f.Page;
                Console.WriteLine($"  page: {f.PageName,-16} lit LEDs: {f.Lit.Count(x => x),2}/{f.Lit.Length}  " +
                                  $"cpu {monitor.Current.Get(TCC.Core.Sensors.MetricId.CpuLoad):0}%  gpu {monitor.Current.Get(TCC.Core.Sensors.MetricId.GpuTemperature):0}°C / {monitor.Current.Get(TCC.Core.Sensors.MetricId.GpuLoad):0}%");
            };
            controller.Start();
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            await controller.StopAsync();
            Console.WriteLine($"Done. Device queue: {dev.Statistics}");
            return 0;
        }
        default:
            Console.Error.WriteLine($"Unknown command '{verb}'. Commands: scan, identify, report, led-color, led-test, led-live, sensors");
            return 1;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 3;
}

HardwareReport BuildReport(IReadOnlyList<DiscoveredDevice> devices, IReadOnlyList<IdentificationResult> results)
{
    var notes = new List<string>
    {
        "The scan is passive: it reads Windows Plug and Play properties, HID capabilities and standard USB descriptors only.",
    };
    if (results.Count > 0) notes.Add("Identification sent the documented 64-byte LED handshake (DA DB DC DD, command 0x01) to High-confidence LED controllers only.");
    return new HardwareReport
    {
        IsElevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator),
        Devices = devices,
        Identifications = results,
        ConflictingSoftware = HardwareReport.FindConflictingSoftware(),
        Notes = notes,
    };
}

async Task<IReadOnlyList<IdentificationResult>> IdentifyAll(IReadOnlyList<DiscoveredDevice> devices, string? key)
{
    var results = new List<IdentificationResult>();
    foreach (var d in devices.Where(d => key is null || d.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
    {
        if (d.Family != DeviceFamily.HidLed) continue; // LCD families: identification requires their own (unverified) handshakes.
        if (!d.MayHandshake || d.ControlCollection is null)
        {
            results.Add(new IdentificationResult(d.Key, false, null, null, null, null, null, null, false, null,
                $"Not identified: confidence {d.Confidence}. No commands were sent."));
            continue;
        }
        await using var dev = CreateLed(d);
        try
        {
            await dev.ConnectAsync();
            var l = dev.Layout!;
            results.Add(new IdentificationResult(d.Key, true, l.DisplayName, l.ModelCode, l.LedCount, l.ZoneCount, l.PmByte, l.SubByte,
                l.FromCache, dev.LastHandshake?.Raw is { Length: > 0 } raw ? Convert.ToHexString(raw) : null, null));
        }
        catch (Exception ex)
        {
            results.Add(new IdentificationResult(d.Key, false, null, null, null, null, null, null, false, null, ex.Message));
        }
    }
    return results;
}

async Task<HidLedDevice> ConnectLed(IReadOnlyList<DiscoveredDevice> devices, string? key)
{
    var d = devices.FirstOrDefault(x => x.Family == DeviceFamily.HidLed && x.MayHandshake &&
                                        (key is null || x.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
            ?? throw new InvalidOperationException("No High-confidence Thermalright LED controller found.");
    var dev = CreateLed(d);
    await dev.ConnectAsync();
    return dev;
}

HidLedDevice CreateLed(DiscoveredDevice d)
{
    var path = d.ControlCollection!.DevicePath;
    var identity = new DeviceIdentity(d.Key, d.UsbId, d.Family, d.DisplayName, null, d.Descriptors?.SerialNumber, d.Location, false);
    return new HidLedDevice(identity, () => WinHidTransport.Open(path), cache, d.ProbeCacheKey);
}
