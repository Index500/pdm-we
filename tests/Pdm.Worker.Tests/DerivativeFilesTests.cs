using PdfSharp.Pdf;
using Pdm.Derivatives;

namespace Pdm.Worker.Tests;

/// <summary>E7: gemeinsame Teile fuer Ableitungen (HiCAD-Plugin und Worker): Plotskript und PDFs zusammenfuehren.</summary>
public sealed class DerivativeFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pdm-deriv-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Plotskript_waehlt_das_Papier_nach_Groesse_und_Blattmassstab()
    {
        var script = AutoCadPlot.Script(@"C:\Temp\Blatt 1.pdf", "monochrome.ctb", unitsPerMm: 2);
        Assert.Contains("(setq k 2 w (/ w k) h (/ h k))", script);                                  // A3 bei 1:2 = 840 x 594
        Assert.Contains("ISO full bleed A3 (420.00 x 297.00 MM)", script);
        Assert.Contains("ISO full bleed A0 (841.00 x 1189.00 MM)", script);                          // A0 gibt es nur hochkant benannt
        Assert.Contains("\"C:/Temp/Blatt 1.pdf\"", script);
        Assert.Contains("\"monochrome.ctb\"", script);
        Assert.Contains("(setq k 0.5 ", AutoCadPlot.Script("x.pdf", unitsPerMm: 0.5));                // Punkt als Dezimaltrenner
    }

    [Fact]
    public void PDFs_je_Blatt_werden_in_Reihenfolge_zusammengefuehrt()
    {
        Directory.CreateDirectory(_root);
        var inputs = new List<string>();
        for (var i = 1; i <= 3; i++)
        {
            using var doc = new PdfDocument();
            for (var p = 0; p < i; p++) doc.AddPage();
            var path = Path.Combine(_root, $"{i}.pdf");
            doc.Save(path);
            inputs.Add(path);
        }
        Assert.Equal(6, DerivativeFiles.MergePdfs(inputs, Path.Combine(_root, "alle.pdf")));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }
}
