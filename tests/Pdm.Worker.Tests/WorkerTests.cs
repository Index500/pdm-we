using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Pdm.Client.Windows;
using Pdm.Derivatives;
using Pdm.Worker;

namespace Pdm.Worker.Tests;

/// <summary>Worker (E4) ohne Inventor: PDF-Stempel, Zuordnung der Referenzen, Auftragsordner.</summary>
public sealed class WorkerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pdm-worker-" + Guid.NewGuid().ToString("N"));

    public WorkerTests() => Directory.CreateDirectory(_root);

    private string TwoPagePdf()
    {
        var path = Path.Combine(_root, "zeichnung.pdf");
        using var doc = new PdfDocument();
        for (var i = 0; i < 2; i++)
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromMillimeter(420);
            page.Height = XUnit.FromMillimeter(297);
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawRectangle(XPens.Black, 20, 20, page.Width.Point - 40, page.Height.Point - 40);
        }
        doc.Save(path);
        return path;
    }

    [Fact]
    public void Fusszeile_freigegeben_und_Entwurf()
    {
        var released = PdfStamp.Footer("D000001", "25031.idw", true, "001", 1, new DateTime(2026, 11, 11, 9, 0, 0, DateTimeKind.Utc), @"WAGNER\mwagn", DateTime.Now);
        var draft = PdfStamp.Footer("D000001", "25031.idw", false, "-", 3, null, null, new DateTime(2026, 11, 11, 14, 3, 0));

        Assert.Equal("PDM W+E · D000001 · 25031.idw · Index 001 · freigegeben 11.11.2026 von mwagn", released);
        Assert.Equal("PDM W+E · D000001 · 25031.idw · Version 3 · ENTWURF · erzeugt 11.11.2026 14:03", draft);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stempel_wird_auf_allen_Seiten_eingebrannt(bool draft)
    {
        var pdf = TwoPagePdf();
        var before = new FileInfo(pdf).Length;

        var pages = PdfStamp.Apply(pdf, "PDM W+E · Test", draft);

        Assert.Equal(2, pages);
        Assert.True(new FileInfo(pdf).Length > before);
        using var check = PdfReader.Open(pdf, PdfDocumentOpenMode.Import);   // weiterhin gueltiges PDF
        Assert.Equal(2, check.PageCount);
    }

    [Fact]
    public void Ohne_Fusszeile_bleibt_nur_das_Entwurf_Wasserzeichen()
    {
        // TwoPagePdf schreibt immer dieselbe Datei: Groesse jeweils direkt nach dem Stempeln messen
        var plain = TwoPagePdf();
        Assert.Equal(2, PdfStamp.Apply(plain, null, draft: false));
        var plainSize = new FileInfo(plain).Length;
        using (var check = PdfReader.Open(plain, PdfDocumentOpenMode.Import)) Assert.Equal(2, check.PageCount);

        var draft = TwoPagePdf();
        Assert.Equal(2, PdfStamp.Apply(draft, null, draft: true));
        Assert.True(new FileInfo(draft).Length > plainSize);    // Wasserzeichen kommt dazu
    }

    [Fact]
    public void PDF_je_Blatt_nur_bei_mehreren_Seiten()
    {
        var pdf = TwoPagePdf();
        PdfStamp.Apply(pdf, "PDM W+E · Test", draft: false);

        var sheets = DerivativeFiles.SplitPdf(pdf);

        Assert.Equal(["zeichnung_Blatt1.pdf", "zeichnung_Blatt2.pdf"], sheets.Select(Path.GetFileName));
        foreach (var s in sheets)
        {
            using var one = PdfReader.Open(s, PdfDocumentOpenMode.Import);
            Assert.Equal(1, one.PageCount);
        }
        var zip = DerivativeFiles.ZipSheets(pdf, sheets);
        Assert.Equal("zeichnung_Blaetter.zip", Path.GetFileName(zip));
        using (var archive = System.IO.Compression.ZipFile.OpenRead(zip))
            Assert.Equal(["zeichnung_Blatt1.pdf", "zeichnung_Blatt2.pdf"], archive.Entries.Select(e => e.Name));

        // eine Seite: keine Einzel-PDFs
        var single = Path.Combine(_root, "einblatt.pdf");
        using (var doc = new PdfDocument()) { doc.AddPage(); doc.Save(single); }
        Assert.Empty(DerivativeFiles.SplitPdf(single));
    }

    [Fact]
    public void Referenz_wird_ueber_Dateiname_und_Ordner_zugeordnet()
    {
        string[] candidates =
        [
            @"C:\w\job\dateien\25031\02_Bauteile\Blech_1000.ipt",
            @"C:\w\job\dateien\25033\02_Bauteile\Blech_1000.ipt",
            @"C:\w\job\dateien\25031\01_Baugruppe\25031.iam",
        ];

        Assert.Equal(candidates[2], InventorReferenceFixer.Match(@"C:\OneDrive\Aufträge\2025\25031\01_Baugruppe\25031.iam", candidates));
        Assert.Equal(candidates[0], InventorReferenceFixer.Match(@"C:\OneDrive\Aufträge\2025\25031\02_Bauteile\BLECH_1000.ipt", candidates));
        Assert.Equal(candidates[1], InventorReferenceFixer.Match(@"D:\alt\25033\02_Bauteile\Blech_1000.ipt", candidates));
        Assert.Null(InventorReferenceFixer.Match(@"C:\Normteile\DIN 933 M8x20.ipt", candidates));
    }

    [Fact]
    public void Auftragsordner_wird_auch_eine_Ebene_tiefer_gefunden()
    {
        var auftraege = Path.Combine(_root, "Aufträge");
        var target = Path.Combine(auftraege, "2025", "25031 - Günster", "06_Zeichnungen", "01_Baugruppe");
        Directory.CreateDirectory(target);

        Assert.Equal(target, JobProcessor.FindOrderFolder([auftraege], "25031 - Günster/06_Zeichnungen/01_Baugruppe"));
        Assert.Equal(target, JobProcessor.FindOrderFolder([Path.Combine(auftraege, "2025")], "25031 - Günster/06_Zeichnungen/01_Baugruppe"));
        Assert.Null(JobProcessor.FindOrderFolder([auftraege], "25099 - Unbekannt/06_Zeichnungen"));
    }

    [Fact]
    public void Einstellungen_aus_Kommandozeile()
    {
        var s = WorkerSettings.Load(["--server=http://pdm-server:5189", @"--workspace=D:\Aufträge", @"--workdir=C:\Temp\w"]);

        Assert.Equal("http://pdm-server:5189/", s.Server.ToString());
        Assert.Equal([@"D:\Aufträge"], s.Workspaces);
        Assert.Equal(@"C:\Temp\w", s.WorkRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }
}
