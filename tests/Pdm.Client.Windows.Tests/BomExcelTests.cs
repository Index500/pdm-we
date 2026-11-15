using System.IO;
using ClosedXML.Excel;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Client.Windows.Tests;

/// <summary>E14: Stueckliste als Excel - ohne Vorlage und mit eigener Vorlage (Fuellen ueber Beschriftungen).</summary>
public sealed class BomExcelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pdm-bomxl-" + Guid.NewGuid().ToString("N"));

    public BomExcelTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static BomRow Row(string pos, int level, decimal qty, string name, ArticleKind kind, string? material = null, string? norm = null) =>
        new(pos, qty, null, "A0000" + pos, kind, name, "26099-" + pos, norm, null, null, LifecycleState.Released, "001", BomStructure.Normal, material, level);

    private static BomInfo Bom() => new(
        new DocumentSummary(Guid.NewGuid(), "D000002", "26099 - PDM Probelauf/06_Zeichnungen", "BV TAXI NAGEL.SZA", CadSystem.HiCad, DocumentKind.Scene,
            LifecycleState.Released, "001", 3, null),
        3, BomMode.Structured,
        [
            Row("5", 0, 1, "Baugruppe HEA 160", ArticleKind.Assembly),
            Row("118", 1, 1, "Bl 25", ArticleKind.Part, "S235JR"),
            Row("10000", 1, 4, "FAZ II 24/30 A4", ArticleKind.StandardPart, norm: "FAZ II 24/30 A4"),
            Row("2", 0, 1, "Abdeckung", ArticleKind.Part, "DC01"),
        ]);

    private static readonly BomHead Head = new("26099", "Testkunde", "PDM Probelauf", "mwagn", new DateTime(2026, 11, 15));

    [Fact]
    public void Ohne_Vorlage_Kopf_Ebenen_und_Baugruppen_fett()
    {
        var file = Path.Combine(_root, "ohne.xlsx");
        BomExcel.Write(Bom(), Head, null, file);

        using var wb = new XLWorkbook(file);
        var ws = wb.Worksheet(1);
        Assert.Equal("Stückliste", ws.Cell("A1").GetString());
        Assert.Equal("26099", ws.Cell("B2").GetString());                       // rechts neben "Auftrag Nr.:"
        Assert.Equal("Testkunde", ws.Cell("F2").GetString());
        Assert.Equal("PDM Probelauf", ws.Cell("B3").GetString());
        Assert.Equal("D000002  BV TAXI NAGEL.SZA", ws.Cell("F3").GetString());
        Assert.Equal("Version 3 · Index 001", ws.Cell("F4").GetString());
        Assert.Equal(new DateTime(2026, 11, 15), ws.Cell("D4").GetDateTime());

        Assert.Equal(BomExcel.DefaultColumns, Enumerable.Range(1, BomExcel.DefaultColumns.Length).Select(c => ws.Cell(6, c).GetString()));
        Assert.Equal([1d, 2d, 2d, 1d], Enumerable.Range(7, 4).Select(r => ws.Cell(r, 1).GetDouble()));      // Ebene
        Assert.Equal(118d, ws.Cell(8, 2).GetDouble());                                                        // Pos. als Zahl
        Assert.Equal(1, ws.Cell(8, 5).Style.Alignment.Indent);                                                // Benennung eingerueckt
        Assert.True(ws.Cell(7, 5).Style.Font.Bold);                                                           // Baugruppe fett
        Assert.False(ws.Cell(8, 5).Style.Font.Bold);
        Assert.Equal(("S235JR", "26099-118"), (ws.Cell(8, 7).GetString(), ws.Cell(8, 6).GetString()));
        Assert.Equal(("FAZ II 24/30 A4", "Normteil"), (ws.Cell(9, 8).GetString(), ws.Cell(9, 10).GetString()));
    }

    [Fact]
    public void Eigene_Vorlage_wird_ueber_Beschriftungen_gefuellt_und_bleibt_unveraendert()
    {
        // Vorlage mit anderer Lage und Reihenfolge, Spalten teils unbekannt (bleiben leer), alte Beispielzeile
        var template = Path.Combine(_root, BomExcel.TemplateName);
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Stückliste");
            ws.Cell("B2").Value = "Kunde:";
            ws.Cell("B3").Value = "Auftrag Nr.:";
            ws.Cell("E3").Value = "Datum:";
            ws.Cell("A8").Value = "Benennung";
            ws.Cell("B8").Value = "Pos.";
            ws.Cell("C8").Value = "Stk.";
            ws.Cell("D8").Value = "Material";
            ws.Cell("E8").Value = "Bemerkung";
            ws.Cell("A9").Value = "Beispiel";
            ws.Cell("A10").Value = "Beispiel 2";
            ws.Cell("E9").Value = "bleibt";
            wb.SaveAs(template);
        }
        var before = File.ReadAllBytes(template);
        var file = Path.Combine(_root, "mit.xlsx");

        BomExcel.Write(Bom(), Head, template, file);

        Assert.Equal(before, File.ReadAllBytes(template));
        using var result = new XLWorkbook(file);
        var s = result.Worksheet(1);
        Assert.Equal(("Testkunde", "26099"), (s.Cell("C2").GetString(), s.Cell("C3").GetString()));
        Assert.Equal(new DateTime(2026, 11, 15), s.Cell("F3").GetDateTime());
        Assert.Equal(["Baugruppe HEA 160", "Bl 25", "FAZ II 24/30 A4", "Abdeckung"], Enumerable.Range(9, 4).Select(r => s.Cell(r, 1).GetString()));
        Assert.Equal([1d, 1d, 4d, 1d], Enumerable.Range(9, 4).Select(r => s.Cell(r, 3).GetDouble()));
        Assert.Equal("S235JR", s.Cell("D10").GetString());
        Assert.Equal("bleibt", s.Cell("E9").GetString());                     // unbekannte Spalte wird nicht angefasst
    }

    [Fact]
    public void Vorlage_im_Auftragsordner_vor_der_zentralen()
    {
        var order = Path.Combine(_root, "26099 - Test");
        var drawings = Directory.CreateDirectory(Path.Combine(order, "06_Zeichnungen")).FullName;
        Assert.NotEqual(Path.Combine(drawings, BomExcel.TemplateName), BomExcel.FindTemplate(order));
        File.WriteAllText(Path.Combine(drawings, BomExcel.TemplateName), "x");
        Assert.Equal(Path.Combine(drawings, BomExcel.TemplateName), BomExcel.FindTemplate(order));
    }
}
