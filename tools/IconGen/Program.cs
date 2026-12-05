using SkiaSharp;

// Renders the application icon: graphite rounded tile, blue accent ring, two 7-segment digits ("TC" monogram feel).
// Usage: IconGen <outputDir>
var outDir = args.Length > 0 ? args[0] : ".";
Directory.CreateDirectory(outDir);

int[] icoSizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
var pngs = new List<(int Size, byte[] Data)>();
foreach (var s in icoSizes) pngs.Add((s, Render(s)));

// ICO container with PNG-compressed entries (supported since Windows Vista).
using (var fs = File.Create(Path.Combine(outDir, "AppIcon.ico")))
using (var w = new BinaryWriter(fs))
{
    w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)pngs.Count);
    var offset = 6 + 16 * pngs.Count;
    foreach (var (size, data) in pngs)
    {
        w.Write((byte)(size >= 256 ? 0 : size)); w.Write((byte)(size >= 256 ? 0 : size));
        w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1); w.Write((ushort)32);
        w.Write(data.Length); w.Write(offset);
        offset += data.Length;
    }
    foreach (var (_, data) in pngs) w.Write(data);
}

foreach (var s in new[] { 44, 50, 150, 256, 512 })
    File.WriteAllBytes(Path.Combine(outDir, $"Logo{s}.png"), Render(s));
// Installer artwork (WiX UI): 493×312 dialog (welcome/finish pages; text is drawn by Windows Installer on the light
// right-hand part) and 493×58 banner (title text on the light left-hand part).
WriteBmp(Path.Combine(outDir, "InstallerDialog.bmp"), RenderInstallerDialog());
WriteBmp(Path.Combine(outDir, "InstallerBanner.bmp"), RenderInstallerBanner());
Console.WriteLine($"Icons written to {Path.GetFullPath(outDir)}");

static SKBitmap RenderInstallerDialog()
{
    var bmp = new SKBitmap(493, 312, SKColorType.Bgra8888, SKAlphaType.Opaque);
    using var c = new SKCanvas(bmp);
    c.Clear(SKColors.White);
    using (var panel = new SKPaint())
    {
        panel.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(164, 312),
            [new SKColor(0x22, 0x27, 0x2F), new SKColor(0x0E, 0x11, 0x16)], SKShaderTileMode.Clamp);
        c.DrawRect(new SKRect(0, 0, 164, 312), panel);
    }
    using (var accent = new SKPaint { Color = new SKColor(0x40, 0x9C, 0xFF) }) c.DrawRect(new SKRect(162, 0, 164, 312), accent);
    using var icon = SKImage.FromEncodedData(Render(112));
    c.DrawImage(icon, new SKRect(26, 70, 138, 182), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    using var font = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 15);
    using var text = new SKPaint { IsAntialias = true, Color = new SKColor(0xE6, 0xEA, 0xF0) };
    c.DrawText("Thermalright", 82, 214, SKTextAlign.Center, font, text);
    c.DrawText("Control Center", 82, 234, SKTextAlign.Center, font, text);
    return bmp;
}

static SKBitmap RenderInstallerBanner()
{
    var bmp = new SKBitmap(493, 58, SKColorType.Bgra8888, SKAlphaType.Opaque);
    using var c = new SKCanvas(bmp);
    c.Clear(SKColors.White);
    using (var accent = new SKPaint { Color = new SKColor(0x40, 0x9C, 0xFF) }) c.DrawRect(new SKRect(0, 56, 493, 58), accent);
    using var icon = SKImage.FromEncodedData(Render(44));
    c.DrawImage(icon, new SKRect(438, 7, 482, 51), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    return bmp;
}

// 24-bit bottom-up BMP (Skia has no BMP encoder; Windows Installer wants BMP).
static void WriteBmp(string path, SKBitmap bitmap)
{
    using (bitmap)
    {
        int w = bitmap.Width, h = bitmap.Height, stride = (w * 3 + 3) & ~3;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write((byte)'B'); bw.Write((byte)'M'); bw.Write(54 + stride * h); bw.Write(0); bw.Write(54);
        bw.Write(40); bw.Write(w); bw.Write(h); bw.Write((ushort)1); bw.Write((ushort)24); bw.Write(0); bw.Write(stride * h);
        bw.Write(2835); bw.Write(2835); bw.Write(0); bw.Write(0);
        var row = new byte[stride];
        for (var y = h - 1; y >= 0; y--)
        {
            for (var x = 0; x < w; x++)
            {
                var px = bitmap.GetPixel(x, y);
                row[x * 3] = px.Blue; row[x * 3 + 1] = px.Green; row[x * 3 + 2] = px.Red;
            }
            bw.Write(row);
        }
    }
}

static byte[] Render(int size)
{
    using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
    var c = surface.Canvas;
    c.Clear(SKColors.Transparent);
    float s = size;
    var tile = new SKRect(s * 0.04f, s * 0.04f, s * 0.96f, s * 0.96f);
    var radius = s * 0.22f;

    using (var bg = new SKPaint { IsAntialias = true })
    {
        bg.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(s, s),
            [new SKColor(0x2B, 0x30, 0x38), new SKColor(0x12, 0x15, 0x1A)], SKShaderTileMode.Clamp);
        c.DrawRoundRect(tile, radius, radius, bg);
    }
    using (var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1f, s * 0.045f) })
    {
        ring.Shader = SKShader.CreateSweepGradient(new SKPoint(s / 2, s / 2),
            [new SKColor(0x3A, 0x9B, 0xFF), new SKColor(0x00, 0xD4, 0xFF), new SKColor(0x5B, 0x5B, 0xFF), new SKColor(0x3A, 0x9B, 0xFF)]);
        var inset = s * 0.13f;
        c.DrawRoundRect(new SKRect(inset, inset, s - inset, s - inset), radius * 0.7f, radius * 0.7f, ring);
    }

    // Two 7-segment digits showing "38" — a temperature readout motif.
    using var seg = new SKPaint { IsAntialias = true, Color = new SKColor(0x4F, 0xB4, 0xFF) };
    using var glow = new SKPaint { IsAntialias = true, Color = new SKColor(0x4F, 0xB4, 0xFF, 0x60), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(0.5f, s * 0.02f)) };
    var digitW = s * 0.19f; var digitH = s * 0.34f; var top = s * 0.33f; var gap = s * 0.06f;
    var left = s / 2 - digitW - gap / 2;
    DrawDigit(c, glow, left, top, digitW, digitH, s, "abcdg");
    DrawDigit(c, seg, left, top, digitW, digitH, s, "abcdg");      // 3
    DrawDigit(c, glow, left + digitW + gap, top, digitW, digitH, s, "abcdefg");
    DrawDigit(c, seg, left + digitW + gap, top, digitW, digitH, s, "abcdefg"); // 8
    using var img = surface.Snapshot();
    using var data = img.Encode(SKEncodedImageFormat.Png, 100);
    return data.ToArray();
}

static void DrawDigit(SKCanvas c, SKPaint p, float x, float y, float w, float h, float s, string segs)
{
    var t = Math.Max(1f, s * 0.035f);
    var half = h / 2;
    void H(float yy) => c.DrawRoundRect(new SKRect(x + t * 0.6f, yy - t / 2, x + w - t * 0.6f, yy + t / 2), t / 2, t / 2, p);
    void V(float xx, float y0, float y1) => c.DrawRoundRect(new SKRect(xx - t / 2, y0 + t * 0.6f, xx + t / 2, y1 - t * 0.6f), t / 2, t / 2, p);
    if (segs.Contains('a')) H(y);
    if (segs.Contains('g')) H(y + half);
    if (segs.Contains('d')) H(y + h);
    if (segs.Contains('f')) V(x, y, y + half);
    if (segs.Contains('b')) V(x + w, y, y + half);
    if (segs.Contains('e')) V(x, y + half, y + h);
    if (segs.Contains('c')) V(x + w, y + half, y + h);
}
