using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SkiaSharp;
using TCC.LcdStudio;

namespace TCC.Integration.Tests;

public class ThemeLibraryTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly ThemeLibrary _lib;

    public ThemeLibraryTests() => _lib = new ThemeLibrary(_tmp.Combine("themes"));

    public void Dispose() => _tmp.Dispose();

    private static byte[] Png(SKColor color)
    {
        using var bmp = new SKBitmap(4, 4);
        bmp.Erase(color);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private string WriteFile(string name, byte[] content)
    {
        var path = _tmp.Combine("src", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private string Package(string? themeJson, params (string Name, byte[] Content)[] entries)
    {
        var path = _tmp.Combine("pkg-" + Guid.NewGuid().ToString("N") + ThemeLibrary.PackageExtension);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        if (themeJson is not null)
            using (var w = new StreamWriter(zip.CreateEntry(ThemeLibrary.ThemeFileName).Open())) w.Write(themeJson);
        foreach (var (name, content) in entries)
            using (var s = zip.CreateEntry(name).Open()) s.Write(content);
        return path;
    }

    private static string ThemeReferencing(params string[] files)
    {
        var doc = new ThemeDocument { Name = "Imported" };
        foreach (var f in files) doc.Widgets.Add(new ImageWidget { File = f });
        // ToJson does not validate, so unsafe names reach the importer exactly as an attacker would write them.
        return doc.ToJson();
    }

    private string[] UserThemeDirs() => Directory.GetDirectories(_lib.Folder);

    /// <summary>Every file under the test's temp root, relative paths (to prove nothing escaped).</summary>
    private string[] AllFiles() => Directory.GetFiles(_tmp.Path, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(_tmp.Path, f)).ToArray();

    [Fact]
    public void List_StartsWithBuiltIns_ThenUserThemesNewestFirst()
    {
        var a = _lib.Save(new ThemeDocument { Id = "aaa", Name = "A" });
        Thread.Sleep(20);
        var b = _lib.Save(new ThemeDocument { Id = "bbb", Name = "B" });

        var list = _lib.List(320, 320);
        Assert.Equal(7, list.Count);
        Assert.All(list.Take(5), e => Assert.True(e.IsBuiltIn));
        Assert.Equal(["bbb", "aaa"], list.Skip(5).Select(e => e.Id));
        Assert.Equal(Path.Combine(_lib.Folder, "aaa"), a.Folder);
        Assert.True(File.Exists(Path.Combine(a.Folder!, ThemeLibrary.ThemeFileName)));
        Assert.Equal("B", _lib.Find("BBB", 320, 320)!.Name);
        Assert.Null(_lib.Find("missing", 320, 320));
        Assert.Equal(Path.Combine(b.Folder!, ThemeLibrary.PreviewFileName), b.PreviewPath);
    }

    [Fact]
    public void Save_IsAtomic_KeepsABackup_AndRaisesChanged()
    {
        var changed = 0;
        _lib.Changed += (_, _) => changed++;
        var doc = new ThemeDocument { Id = "mine", Name = "v1" };
        _lib.Save(doc);
        doc.Name = "v2";
        var entry = _lib.Save(doc);

        var file = Path.Combine(entry.Folder!, ThemeLibrary.ThemeFileName);
        Assert.Equal("v2", ThemeDocument.FromJson(File.ReadAllText(file)).Name);
        Assert.Equal("v1", ThemeDocument.FromJson(File.ReadAllText(file + ".bak")).Name);
        Assert.False(File.Exists(file + ".tmp"));
        Assert.Equal(2, changed);
    }

    [Fact]
    public void SavingABuiltIn_CreatesAnEditableCopy()
    {
        var builtIn = _lib.List(320, 320)[0].Document;
        Assert.True(builtIn.IsBuiltIn);
        var entry = _lib.Save(builtIn);
        Assert.NotEqual(builtIn.Id, entry.Id);
        Assert.StartsWith("t", entry.Id);
        Assert.False(entry.IsBuiltIn);
        Assert.Equal(builtIn.Id, _lib.List(320, 320)[0].Id);   // built-in untouched
    }

    [Fact]
    public void List_SkipsCorruptThemes_AndUsesTheFolderNameAsId()
    {
        _lib.Save(new ThemeDocument { Id = "good", Name = "Good" });
        Directory.CreateDirectory(Path.Combine(_lib.Folder, "broken"));
        File.WriteAllText(Path.Combine(_lib.Folder, "broken", ThemeLibrary.ThemeFileName), "{ not json");
        Directory.CreateDirectory(Path.Combine(_lib.Folder, "renamed"));
        File.WriteAllText(Path.Combine(_lib.Folder, "renamed", ThemeLibrary.ThemeFileName), new ThemeDocument { Id = "other", Name = "R" }.ToJson());
        Directory.CreateDirectory(Path.Combine(_lib.Folder, "empty"));

        var user = _lib.List(320, 320).Where(e => !e.IsBuiltIn).ToList();
        Assert.Equal(["good", "renamed"], user.Select(e => e.Id).Order());
    }

    [Fact]
    public void Duplicate_CopiesMedia_AndDelete_RemovesTheFolder()
    {
        var doc = new ThemeDocument { Id = "orig", Name = "Original" };
        _lib.Save(doc);
        var media = _lib.ImportMedia("orig", WriteFile("logo.png", Png(SKColors.Red)));
        doc.Widgets.Add(new ImageWidget { File = media });
        var source = _lib.Save(doc);

        var copy = _lib.Duplicate(source);
        Assert.NotEqual(source.Id, copy.Id);
        Assert.Equal("Original (copy)", copy.Name);
        Assert.True(File.Exists(Path.Combine(copy.Folder!, media)));

        var builtInCopy = _lib.Duplicate(_lib.List(320, 320)[1], "Mine");
        Assert.Equal("Mine", builtInCopy.Name);
        Assert.Null(builtInCopy.Document.Author);   // "Built-in" authorship is dropped

        _lib.Delete(source.Id);
        Assert.False(Directory.Exists(source.Folder));
        Assert.DoesNotContain(_lib.List(320, 320), e => e.Id == source.Id);
        _lib.Delete("does-not-exist");               // no-op
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../outside")]
    [InlineData(@"..\outside")]
    [InlineData(@"C:\Windows")]
    [InlineData("a/b")]
    [InlineData("")]
    public void FolderFor_RejectsUnsafeIds(string id)
    {
        Assert.Throws<ArgumentException>(() => _lib.FolderFor(id));
        Assert.Throws<ArgumentException>(() => _lib.Delete(id));
    }

    [Fact]
    public void ImportMedia_AllowsOnlyMedia_AndAvoidsCollisions()
    {
        _lib.Save(new ThemeDocument { Id = "m", Name = "M" });
        var src = WriteFile("my photo.png", Png(SKColors.Blue));
        Assert.Equal("my-photo.png", _lib.ImportMedia("m", src));
        Assert.Equal("my-photo-2.png", _lib.ImportMedia("m", src));
        Assert.Equal("clip.mp4", _lib.ImportMedia("m", WriteFile("clip.MP4", [0, 0, 0])));

        foreach (var bad in new[] { "tool.exe", "script.ps1", "lib.dll", "page.html", "theme.json", "noext" })
            Assert.Throws<InvalidDataException>(() => _lib.ImportMedia("m", WriteFile(bad, [1, 2, 3])));
        Assert.Throws<ArgumentException>(() => _lib.ImportMedia("../escape", src));
    }

    [Fact]
    public void ExportImport_RoundTrip_RestoresThemeMediaAndPreview()
    {
        var doc = ThemeDocumentTests.EveryWidget();
        doc.Id = "export-me";
        _lib.Save(doc);
        var png = Png(SKColors.Green);
        File.WriteAllBytes(Path.Combine(_lib.FolderFor(doc.Id), "logo.png"), png);
        File.WriteAllBytes(Path.Combine(_lib.FolderFor(doc.Id), "bg.gif"), [0x47, 0x49, 0x46]);
        _lib.SavePreview(doc.Id, png);
        var entry = _lib.Find(doc.Id, 480, 320)!;

        var package = _tmp.Combine("out", "theme" + ThemeLibrary.PackageExtension);
        Directory.CreateDirectory(Path.GetDirectoryName(package)!);
        _lib.Export(entry, package);
        Assert.False(File.Exists(package + ".tmp"));
        using (var zip = ZipFile.OpenRead(package))
            Assert.Equal(["bg.gif", "logo.png", "preview.png", "theme.json"], zip.Entries.Select(e => e.FullName).Order());

        var imported = _lib.Import(package);
        Assert.NotEqual(doc.Id, imported.Id);
        Assert.False(imported.IsBuiltIn);
        Assert.Equal(png, File.ReadAllBytes(Path.Combine(imported.Folder!, "logo.png")));
        Assert.True(File.Exists(Path.Combine(imported.Folder!, "bg.gif")));
        Assert.True(File.Exists(imported.PreviewPath));
        // Same content apart from identity and timestamp.
        var a = entry.Document.DeepClone();
        var b = imported.Document.DeepClone();
        a.Id = b.Id = "x";
        a.Modified = b.Modified = default;
        Assert.Equal(a.ToJson(), b.ToJson());
    }

    // ── Import security ────────────────────────────────────────────────────

    [Fact]
    public void Import_IgnoresPathTraversalAndAbsoluteEntries()
    {
        var payload = Png(SKColors.Red);
        var package = Package(ThemeReferencing("evil.png"),
            ("../evil.png", payload),
            (@"..\evil.png", payload),
            ("../../evil.png", payload),
            ("sub/evil.png", payload),
            (@"sub\evil.png", payload),
            ("/evil.png", payload),
            ("C:/evil.png", payload),
            (@"C:\evil.png", payload),
            (@"\\server\share\evil.png", payload));

        var entry = _lib.Import(package);

        Assert.Equal([ThemeLibrary.ThemeFileName], Directory.GetFiles(entry.Folder!).Select(Path.GetFileName));
        Assert.DoesNotContain(AllFiles(), f => f.EndsWith("evil.png", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Import_DropsUnsafeReferencesInsideThemeJson()
    {
        var payload = Png(SKColors.Red);
        var package = Package(ThemeReferencing("../../outside.png", @"C:\Windows\evil.png", "fine.png"),
            ("../../outside.png", payload), ("fine.png", payload));
        var entry = _lib.Import(package);

        var files = entry.Document.Widgets.OfType<ImageWidget>().Select(w => w.File).ToList();
        Assert.Equal([null, null, "fine.png"], files);
        Assert.Equal(["fine.png", ThemeLibrary.ThemeFileName], Directory.GetFiles(entry.Folder!).Select(Path.GetFileName).Order());
        Assert.DoesNotContain(AllFiles(), f => f.EndsWith("outside.png", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Import_ExtractsOnlyReferencedAllowListedFiles()
    {
        var package = Package(ThemeReferencing("payload.exe", "script.ps1", "lib.dll", "logo.png"),
            ("payload.exe", [0x4D, 0x5A]),
            ("script.ps1", Encoding.UTF8.GetBytes("Remove-Item C:\\ -Recurse")),
            ("lib.dll", [0x4D, 0x5A]),
            ("logo.png", Png(SKColors.Red)),
            ("extra.png", Png(SKColors.Blue)),          // allowed type but not referenced
            ("preview.png", Png(SKColors.Green)),
            ("desktop.ini", [1]));

        var entry = _lib.Import(package);
        Assert.Equal(["logo.png", "preview.png", ThemeLibrary.ThemeFileName], Directory.GetFiles(entry.Folder!).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Import_RejectsTooManyEntries()
    {
        var entries = Enumerable.Range(0, ThemeLibrary.MaxPackageEntries).Select(i => ($"f{i}.png", new byte[] { 1 })).ToArray();
        var package = Package(ThemeReferencing(), entries);   // 64 media + theme.json = 65 entries
        var ex = Assert.Throws<InvalidDataException>(() => _lib.Import(package));
        Assert.Contains("too many", ex.Message);
        Assert.Empty(UserThemeDirs());
    }

    [Fact]
    public void Import_RejectsOversizedThemeJson()
    {
        var huge = "{\"name\":\"x\"" + new string(' ', 5 * 1024 * 1024) + "}";
        var ex = Assert.Throws<InvalidDataException>(() => _lib.Import(Package(huge)));
        Assert.Contains("too large", ex.Message);
        Assert.Empty(UserThemeDirs());
    }

    [Fact]
    public void Import_RejectsPackagesThatExpandBeyondTheLimit()
    {
        // A tiny zip whose central directory claims a 2 GB entry (zip-bomb shape). No large file is written.
        var package = Package(ThemeReferencing("big.png"), ("big.png", [1, 2, 3]));
        PatchUncompressedSize(package, "big.png", int.MaxValue);
        using (var check = ZipFile.OpenRead(package))
            Assert.Equal(int.MaxValue, check.GetEntry("big.png")!.Length);

        var ex = Assert.Throws<InvalidDataException>(() => _lib.Import(package));
        Assert.Contains("size limit", ex.Message);
        Assert.Empty(UserThemeDirs());
    }

    [Fact]
    public void Import_RejectsNonThemes_AndLeavesNoDebris()
    {
        Assert.Throws<InvalidDataException>(() => _lib.Import(Package(null, ("logo.png", [1]))));
        Assert.Throws<InvalidDataException>(() => _lib.Import(Package("{\"schemaVersion\": 99}")));
        Assert.ThrowsAny<Exception>(() => _lib.Import(Package("{ definitely not json")));
        Assert.Throws<FileNotFoundException>(() => _lib.Import(_tmp.Combine("missing.tcctheme")));
        var notZip = _tmp.Combine("fake.tcctheme");
        File.WriteAllText(notZip, "PK? no");
        Assert.ThrowsAny<Exception>(() => _lib.Import(notZip));
        Assert.Empty(UserThemeDirs());
    }

    /// <summary>Rewrites the uncompressed-size field of a central-directory record.</summary>
    private static void PatchUncompressedSize(string zipPath, string entryName, int size)
    {
        var bytes = File.ReadAllBytes(zipPath);
        var name = Encoding.UTF8.GetBytes(entryName);
        var patched = false;
        for (var i = 0; i + 46 < bytes.Length; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)) != 0x02014B50) continue;
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i + 28));
            if (!bytes.AsSpan(i + 46, nameLength).SequenceEqual(name)) continue;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i + 24), size);
            patched = true;
        }
        Assert.True(patched);
        File.WriteAllBytes(zipPath, bytes);
    }
}
