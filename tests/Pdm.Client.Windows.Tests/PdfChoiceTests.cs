using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Client.Windows.Tests;

/// <summary>PDF-Ansicht im Explorer: welches PDF gezeigt wird und welche Warnung darueber steht.</summary>
public sealed class PdfChoiceTests
{
    private static DocumentSummary Doc(string file, int version = 3, string revision = "002") =>
        new(Guid.NewGuid(), "D000010", "25031 - Werkstatt/06_Zeichnungen", file, CadSystem.Inventor, DocumentKind.Drawing,
            LifecycleState.Released, revision, version, null);

    private static DerivativeInfo Pdf(int version, bool current, bool released = true, string revision = "002", DerivativeFormat format = DerivativeFormat.Pdf) =>
        new(Guid.NewGuid(), Guid.NewGuid(), version, revision, released, format, $"25031_v{version}.pdf", "hash" + version, 100,
            new DateTime(2026, 11, version, 8, 0, 0, DateTimeKind.Utc), "alice", "Test", current);

    [Fact]
    public void Aktuelles_PDF_vor_veraltetem_ohne_Warnung()
    {
        var current = Pdf(3, current: true);
        var choice = PdfChoice.Pick(Doc("25031.idw"), [Pdf(2, false, revision: "001"), current, Pdf(3, true, format: DerivativeFormat.Dwg)], null)!;
        Assert.Equal(current.BlobHash, choice.BlobHash);
        Assert.Equal("d-" + current.Id.ToString("N"), choice.Key);
        Assert.Null(choice.Banner);
        Assert.Contains("Version 3, Index 002", choice.Info);
    }

    [Fact]
    public void Nur_veraltetes_PDF_zeigt_Warnung_mit_Index()
    {
        var choice = PdfChoice.Pick(Doc("25031.idw", version: 4, revision: "003"), [Pdf(2, false, revision: "001"), Pdf(3, false)], null)!;
        Assert.Equal("hash3", choice.BlobHash);
        Assert.StartsWith("Veraltet: Das PDF zeigt Version 3, Index 002, aktuell ist Version 4, Index 003.", choice.Banner);
    }

    [Fact]
    public void Entwurf_und_PDF_Dokument_und_kein_PDF()
    {
        Assert.StartsWith("Entwurf", PdfChoice.Pick(Doc("25031.idw"), [Pdf(3, true, released: false)], null)!.Banner);

        var own = PdfChoice.Pick(Doc("Datenblatt.PDF", version: 2), [], "blobhash")!;
        Assert.Equal(("blobhash", "Datenblatt.PDF", "v-blobhash"), (own.BlobHash, own.FileName, own.Key));
        Assert.Null(own.Banner);

        Assert.Null(PdfChoice.Pick(Doc("25031.idw"), [Pdf(3, true, format: DerivativeFormat.Step)], null));
    }

    [Fact]
    public void PDF_je_Blatt_gehoert_zum_gezeigten_Stand()
    {
        var pdf3 = Pdf(3, true);
        var sheets3 = Pdf(3, true, format: DerivativeFormat.PdfSheets) with { FileName = "25031_rev.002_Blaetter.zip" };
        var sheets2 = Pdf(2, false, revision: "001", format: DerivativeFormat.PdfSheets);
        var draft3 = Pdf(3, false, released: false, format: DerivativeFormat.PdfSheets);

        var choice = PdfChoice.Pick(Doc("25031.idw"), [pdf3, sheets2, sheets3, draft3], null)!;
        Assert.Equal(sheets3, choice.Sheets);
        Assert.Null(PdfChoice.Pick(Doc("25031.idw"), [pdf3, sheets2], null)!.Sheets);           // nur aelterer Stand: keine Einzel-PDFs
        Assert.Null(PdfChoice.Pick(Doc("Datenblatt.pdf"), [sheets3], "abc")!.Sheets);         // PDF-Dokument: nie

        Assert.Equal(3, PdfChoice.SheetNumber("BV TAXI NAGEL_rev.001_Blatt3.pdf"));
        Assert.Null(PdfChoice.SheetNumber("BV TAXI NAGEL_rev.001.pdf"));
    }
}
