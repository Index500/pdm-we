using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Client.Windows.Tests;

public sealed class WindowsClientTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pdm-wintest-" + Guid.NewGuid().ToString("N"));

    public WindowsClientTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Echtes Bild erzeugen - fuer Bilddateien liefert Windows immer ein Vorschaubild.</summary>
    private string WriteImage(string relative)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pixels = new byte[64 * 64 * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = 200; pixels[i + 1] = 80; pixels[i + 2] = 20; pixels[i + 3] = 255; }
        var bmp = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
        return path;
    }

    [Fact]
    public async Task Shell_Vorschau_liefert_ein_PNG_auch_aus_einem_Hintergrund_Thread()
    {
        var image = WriteImage("bild.png");

        // bewusst aus einem MTA-Thread: der Provider muss selbst auf STA wechseln
        var png = await Task.Run(() => new ShellPreviewProvider(128).TryCreatePng(image));

        Assert.NotNull(png);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png!.Take(4).ToArray());   // PNG-Signatur
        var decoded = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.True(decoded.PixelWidth is > 0 and <= 128);
    }

    [Fact]
    public void Shell_Vorschau_liefert_null_statt_Dateisymbol_wenn_es_kein_Vorschaubild_gibt()
    {
        var text = Write("notiz.txt", "keine Vorschau");

        Assert.Null(new ShellPreviewProvider().TryCreatePng(text));
    }

    [Fact]
    public void HiCAD_Szenen_bekommen_kein_Windows_Platzhalterbild()
    {
        // Der HiCAD-Shell-Handler liefert hier ein Produkt-Werbebild - das darf nicht als Vorschau erscheinen.
        var scene = Write("26001.sza", "keine echte Szene");

        Assert.Null(new ShellPreviewProvider().TryCreatePng(scene));
    }

    [Theory]
    [InlineData(@"Aufträge\2025\25031 - Autohaus Günster\06_Zeichnungen\01_Baugruppe\25031.iam", @"Aufträge\2025")]
    [InlineData(@"Aufträge\2024\240010 Schweißbar\06_Zeichnungen\x.ipt", @"Aufträge\2024")]
    [InlineData(@"Projekte\Helicopter Aufnahme\a.iam", null)]
    public void Arbeitsbereich_ist_der_Ordner_ueber_dem_Auftragsordner(string relativeFile, string? expectedRelativeRoot)
    {
        var file = Write(relativeFile, "x");

        var root = WorkspaceCheckIn.FindWorkspaceRoot(file);

        Assert.Equal(expectedRelativeRoot is null ? null : Path.Combine(_root, expectedRelativeRoot), root);
    }

    [Fact]
    public void Checkin_Vorbereitung_erkennt_CAD_System_und_meldet_Dateien_ausserhalb()
    {
        var sza = Write(@"Aufträge\2026\26001 - Günster\06_Zeichnungen\26001.SZA", "HICAD");
        var pdf = Write(@"Aufträge\2026\26001 - Günster\06_Zeichnungen\26001_rev.001.pdf", "PDF");
        var outside = Write(@"Anderswo\fremd.sza", "X");
        var root = WorkspaceCheckIn.FindWorkspaceRoot(sza)!;

        var plan = WorkspaceCheckIn.Prepare(root, [sza, pdf, outside]);
        var request = plan.Builder.BuildRequest();

        Assert.Equal(2, request.Files.Count);
        var scene = request.Files.Single(f => f.FileName == "26001.SZA");
        Assert.Equal(CadSystem.HiCad, scene.CadSystem);
        Assert.Equal(DocumentKind.Scene, scene.Kind);
        Assert.Equal("26001 - Günster/06_Zeichnungen", scene.FolderPath);
        Assert.Equal(DocumentKind.Derived, request.Files.Single(f => f.FileName.EndsWith(".pdf")).Kind);
        Assert.Contains(plan.Warnings, w => w.Contains("außerhalb des Arbeitsbereichs") && w.Contains("fremd.sza"));
    }

    [Theory]
    [InlineData(420, 297, "A3")]
    [InlineData(297, 420, "A3")]
    [InlineData(1189, 841, "A0")]
    [InlineData(297.4, 210, "A4")]
    [InlineData(500, 300, null)]
    public void Blattformat_wird_aus_den_Abmessungen_erkannt(double width, double height, string? expected) =>
        Assert.Equal(expected, InventorFileReader.SheetFormat(width, height));

    [Theory]
    [InlineData(".pdf", "25031_rev.001", DocumentKind.Derived)]
    [InlineData(".pdf", "25031_v3_ENTWURF", DocumentKind.Derived)]
    [InlineData(".dwg", "25031_rev.001_Blatt_2", DocumentKind.Drawing)]
    [InlineData(".pdf", "Datenblatt S235", DocumentKind.Other)]
    [InlineData(".stp", "Lieferant Motor", DocumentKind.Other)]
    [InlineData(".ipt", "Blech_1000", DocumentKind.Part)]
    public void Ableitungen_werden_am_Namen_erkannt_Datenblaetter_nicht(string ext, string name, DocumentKind expected) =>
        Assert.Equal(expected, WorkspaceCheckIn.KindFromExtension(ext, name));

    [Theory]
    [InlineData(51970, BomStructure.Normal)]
    [InlineData(51971, BomStructure.Phantom)]
    [InlineData(51972, BomStructure.Reference)]
    [InlineData(51973, BomStructure.Purchased)]
    [InlineData(51974, BomStructure.Inseparable)]
    [InlineData(51969, null)]          // Standard
    [InlineData(51975, null)]          // variiert
    public void Stuecklistenstruktur_aus_Inventor(int value, BomStructure? expected) =>
        Assert.Equal(expected, InventorFileReader.MapBom(value));

    [Fact]
    public void Normteil_Kaufteil_und_gefertigtes_Profil_werden_unterschieden()
    {
        var screw = LibraryParts.FromProperties("DIN EN 14399-4 - M12 x 45.ipt", new Dictionary<string, string>
        {
            ["Part Number"] = "DIN EN 14399-4 - M12 x 45", ["Description"] = "Sechskantschraube",
            [PdmPropertyNames.BomStructure] = "Purchased", [PdmPropertyNames.ContentFamily] = "DIN EN 14399-4",
        });
        var bought = LibraryParts.FromProperties("Wuerth_0450114.ipt", new Dictionary<string, string> { [PdmPropertyNames.BomStructure] = "Purchased" });
        var profile = LibraryParts.FromProperties("DIN EN 10219-2 - 26,9 x 3 - 117.ipt", new Dictionary<string, string>
        {
            [PdmPropertyNames.BomStructure] = "Normal", [PdmPropertyNames.ContentFamily] = "DIN EN 10219-2 (Kreisförmiges Hohlprofil - Kaltgeformt)",
        });

        Assert.Equal(ArticleKind.StandardPart, screw!.Kind);
        Assert.Equal("Sechskantschraube", screw.Name);
        Assert.Equal("DIN EN 14399-4 - M12 x 45", screw.StandardDesignation);
        Assert.Equal(ArticleKind.Purchased, bought!.Kind);
        Assert.Equal("Wuerth_0450114", bought.Key);
        Assert.Null(profile);                                                    // wird gefertigt: eigenes Teil mit Dokument
        Assert.Equal(ArticleKind.Other, LibraryParts.FromProperties("x.ipt", null, always: true)!.Kind);
        Assert.Equal(LibraryParts.NormalizeKey("DIN EN 14399-4 -  m12 x 45 "), LibraryParts.NormalizeKey(screw.Key));
    }

    [Theory]
    [InlineData(0.1, "1:10")]
    [InlineData(0.04, "1:25")]
    [InlineData(1, "1:1")]
    [InlineData(2, "2:1")]
    [InlineData(0, null)]
    public void Massstab_wird_als_Text_dargestellt(double scale, string? expected) =>
        Assert.Equal(expected, InventorFileReader.ScaleText(scale));
}
