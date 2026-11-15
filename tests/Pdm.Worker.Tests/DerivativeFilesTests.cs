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
        Assert.Contains("(setq k 2)", script);                                                       // A3 bei 1:2 = 840 x 594
        Assert.Contains("(setq w (/ w k) h (/ h k))", script);
        Assert.Contains("\"_W\" (list (car mn) (cadr mn)) (list (car mx) (cadr mx))", script);       // Fenster = Blatt (ein Logo aendert die Grenzen nicht)
        Assert.DoesNotContain("PDM-Plankopf", script);                                                // ohne Logo keine Plankopf-Suche
        Assert.Contains("PDM-Blatt: ", script);                                                       // Blattgroesse fuer das Logo in der PDF

        var withLogo = AutoCadPlot.Script("x.pdf", "monochrome.ctb", 2, new PlotLogo(@"C:\PDM\logo.png"));
        Assert.Contains("\"*Planinhalt/Bauabschnitt*\"", withLogo);                                   // nur mit W+E-Plankopf
        Assert.DoesNotContain("-IMAGE", withLogo);                                                    // Logo kommt per PdfSharp in die PDF
        Assert.Equal((1189.0, 841.0), AutoCadPlot.SheetSize("Befehl: ...\nPDM-Blatt: 1189.000 x 841.000\"\\nPDM-Blatt\""));
        Assert.Null(AutoCadPlot.SheetSize("kein Blatt"));
        Assert.Contains("ISO full bleed A3 (420.00 x 297.00 MM)", script);
        Assert.Contains("ISO full bleed A0 (841.00 x 1189.00 MM)", script);                          // A0 gibt es nur hochkant benannt
        Assert.Contains("\"C:/Temp/Blatt 1.pdf\"", script);
        Assert.Contains("\"monochrome.ctb\"", script);
        Assert.Contains("(setq k 0.5)", AutoCadPlot.Script("x.pdf", unitsPerMm: 0.5));                // Punkt als Dezimaltrenner
        Assert.DoesNotContain("PDM-Gelb", script);                                                   // schwarz-weiss: Farben bleiben
        var color = AutoCadPlot.Script("x.pdf", ".", 1);
        Assert.Contains("PDM-Gelb", color);                                                          // farbig: Gelb wird schwarz wie im HiCAD-Druck
        Assert.Contains("\".\" \"_Y\"", color);                                                      // Plotstil "." = Farben wie gezeichnet
    }

    /// <summary>Offene Klammer = die Kernkonsole wartet ewig auf Eingabe (15.11.2026 beim Logo-Skript passiert).</summary>
    private static void AssertBalanced(string lisp)
    {
        var depth = 0;
        var inString = false;
        for (var i = 0; i < lisp.Length; i++)
        {
            var c = lisp[i];
            if (c == '\\' && inString) { i++; continue; }
            if (c == '"') inString = !inString;
            else if (!inString && c == '(') depth++;
            else if (!inString && c == ')') { depth--; Assert.True(depth >= 0, "zu viele schließende Klammern"); }
        }
        Assert.False(inString, "offener Text");
        Assert.Equal(0, depth);
    }

    [Fact]
    public void Skripte_haben_geschlossene_Klammern()
    {
        var logo = new PlotLogo(@"C:\PDM\logo.png");
        AssertBalanced(AutoCadPlot.Script("x.pdf", "monochrome.ctb", 2, logo));
        AssertBalanced(AutoCadPlot.Script("x.pdf", ".", 1, logo));
        var dwg = AutoCadPlot.DwgLogoScript(@"C:\Job\plankopf-logo.png", logo, 2);
        AssertBalanced(dwg);
        Assert.Contains("(cons 1 \"plankopf-logo.png\")", dwg);                                        // relativer Bildverweis
        Assert.Contains("(setvar \"IMAGEFRAME\" 2)", dwg);                                             // Rahmen nicht drucken
        Assert.Contains("(* k 125.43)", dwg);                                                          // Lage im Blattmassstab
        Assert.Contains("_.QSAVE", dwg);
    }

    [Fact]
    public void Logo_sitzt_an_der_rechten_unteren_Blattecke()
    {
        // A0 quer (3370 x 2384 pt), Blatt 1189 x 841 mm fuellt die Seite: 1 mm = 2.834 pt
        var logo = new PlotLogo("logo.png");
        var r = PdfStamp.LogoRect(3370.39, 2383.94, 1189, 841, logo, 1200, 519);
        var pt = 72 / 25.4;
        Assert.Equal(3370.39 - 125.43 * pt, r.X, 1);                                                // linke Kante 125,43 mm vor dem rechten Rand
        Assert.Equal(36.88 * pt, r.Width, 1);
        Assert.Equal(2383.94 - 22.11 * pt, r.Y + r.Height, 1);                                       // Unterkante 22,11 mm ueber dem unteren Rand
        // A3-Blatt (420 x 297) auf A3: gleiche Lage relativ zur Ecke
        var a3 = PdfStamp.LogoRect(1190.55, 841.89, 420, 297, logo, 1200, 519);
        Assert.Equal(1190.55 - 125.43 * pt, a3.X, 1);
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
