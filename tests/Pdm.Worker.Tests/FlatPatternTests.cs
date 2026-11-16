using Pdm.Derivatives;

namespace Pdm.Worker.Tests;

/// <summary>DXF-Abwicklungen aus HiCAD (Probelauf 14.11.2026): je Position eine Datei, kurze Hinweise.</summary>
public sealed class FlatPatternTests
{
    private static FlatPatternSheet S(string file, int pos, double t, double l, double w, int count = 1) =>
        new(@"C:\roh\" + file, pos, "Bl " + t, count, t, l, w, "S235JR");

    [Fact]
    public void Je_Position_eine_Datei_abweichende_Masse_bleiben()
    {
        var sheets = new[]
        {
            S("a.dxf", 122, 15, 171, 162, 5), S("b.dxf", 122, 15, 171.3, 162), S("c.dxf", 122, 15, 162, 171),   // gleiche Platine, andere Lage
            S("d.dxf", 106, 25, 450, 450, 17), S("d.dxf", 106, 25, 450, 450),                                     // dieselbe Datei doppelt gemeldet
            S("e.dxf", 5000, 4, 30612, 453), S("f.dxf", 5000, 4, 1200, 453),                                       // gleiche Position, anderes Mass
            S("g.dxf", 0, 2, 100, 50), S("h.dxf", 0, 2, 100, 50),                                                  // ohne Position: alle behalten
        };

        var chosen = FlatPatterns.Select(sheets);

        Assert.Equal(["Pos122", "Pos106", "Pos5000", "Pos5000_2", "", ""], chosen.Select(c => c.Suffix).ToList());
        Assert.Equal([false, false, false, true, false, false], chosen.Select(c => c.Deviating).ToList());
        Assert.Equal(5, chosen[0].Sheet.Count);   // erste Meldung traegt die Stueckzahl der Position
    }

    [Fact]
    public void Instanzen_ohne_Position_werden_ueber_den_Dateinamen_zugeordnet()
    {
        // Probelauf 14.11.2026 (0.24.0): weitere Instanzen meldet HiCAD mit Position 0 und 0 Stueck
        var sheets = new[]
        {
            S("Bl 15_Pos102.dxf", 102, 15, 300, 200, 24),
            S("0xBl 15_Pos--102.dxf", 0, 15, 300, 200, 0), S("0xBl 15_Pos--102(1).dxf", 0, 15, 200, 300, 0),
            S("1xBl 20_Pos--107(1).dxf", 0, 20, 100, 80, 0),                 // Position nur aus dem Namen
            S("Abwicklung.dxf", 0, 2, 50, 50),                                // weder Position noch Name: bleibt
        };

        var chosen = FlatPatterns.Select(sheets);

        Assert.Equal(["Pos102", "Pos107", ""], chosen.Select(c => c.Suffix).ToList());
        Assert.Equal(107, FlatPatterns.PositionFromName(@"C:\x\1xBl 20_Pos--107(1).dxf"));
        Assert.Null(FlatPatterns.PositionFromName(@"C:\x\Abwicklung.dxf"));
    }

    [Fact]
    public void Alte_Dateien_unter_anderem_Namen_wandern_nach_Veraltet()
    {
        var root = Path.Combine(Path.GetTempPath(), "pdm-test-" + Guid.NewGuid().ToString("N"));
        var order = Path.Combine(root, "26099 - Test", "06_Zeichnungen");
        var job = Path.Combine(root, "job");
        Directory.CreateDirectory(order);
        Directory.CreateDirectory(job);
        try
        {
            File.WriteAllText(Path.Combine(order, "Szene_rev.001_Pos1.dxf"), "A");          // gleicher Name, gleicher Inhalt: bleibt
            File.WriteAllText(Path.Combine(order, "Szene_rev.001_Pos1_4.dxf"), "A");        // anderer Name, gleicher Inhalt: veraltet
            File.WriteAllText(Path.Combine(order, "Szene_rev.001_Pos2.dxf"), "alt");        // gleicher Name, neuer Inhalt: ersetzt
            var a = Path.Combine(job, "Szene_rev.001_Pos1.dxf"); File.WriteAllText(a, "A");
            var b = Path.Combine(job, "Szene_rev.001_Pos2.dxf"); File.WriteAllText(b, "B");
            var work = new Pdm.Contracts.JobWork(Guid.NewGuid(), Pdm.Contracts.DerivativeFormat.Dxf, Guid.NewGuid(), "D000001", "26099 - Test/06_Zeichnungen",
                "Szene.SZA", 3, "001", true, null, null, "Szene_rev.001.dxf", [], []);

            DerivativeFiles.CopyToOrderFolder(work, [a, b], [root]);

            Assert.Equal(["Szene_rev.001_Pos1.dxf", "Szene_rev.001_Pos2.dxf"],
                Directory.GetFiles(order, "*.dxf").Select(Path.GetFileName).OrderBy(n => n).ToList());
            Assert.Equal("B", File.ReadAllText(Path.Combine(order, "Szene_rev.001_Pos2.dxf")));
            var archived = Directory.GetFiles(Path.Combine(order, "Veraltet")).Select(Path.GetFileName).ToList();
            Assert.Contains("Szene_rev.001_Pos1_4.dxf", archived);
            Assert.Contains(archived, n => n!.StartsWith("Szene_rev.001_Pos2_ersetzt-", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Hinweis_nennt_den_Auftragsordner_ohne_zu_kopieren()
    {
        var root = Path.Combine(Path.GetTempPath(), "pdm-test-" + Guid.NewGuid().ToString("N"));
        var order = Path.Combine(root, "26099 - Test", "06_Zeichnungen");
        Directory.CreateDirectory(order);
        try
        {
            var work = new Pdm.Contracts.JobWork(Guid.NewGuid(), Pdm.Contracts.DerivativeFormat.Pdf, Guid.NewGuid(), "D000001", "26099 - Test/06_Zeichnungen",
                "Szene.SZA", 3, "001", true, null, null, "Szene_rev.001.pdf", [], []);
            Assert.Equal("Kopie in den Auftragsordner: " + order, DerivativeFiles.OrderFolderNote(work, [root]));
            Assert.Empty(Directory.GetFiles(order));                                   // kopiert wird erst nach dem Abschluss
            Assert.StartsWith("Kein Arbeitsbereich", DerivativeFiles.OrderFolderNote(work with { FolderPath = "26098 - Fehlt/06_Zeichnungen" }, [root]));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Unterordner_aus_dem_Projekt_liegt_im_Auftragsordner()
    {
        // Arbeitsbereich "Aufträge", Auftragsordner eine Ebene tiefer (2025\26099 - Test), Unterordner gibt es noch nicht
        var root = Path.Combine(Path.GetTempPath(), "pdm-test-" + Guid.NewGuid().ToString("N"));
        var order = Path.Combine(root, "2025", "26099 - Test");
        var job = Path.Combine(root, "job");
        Directory.CreateDirectory(Path.Combine(order, "06_Zeichnungen"));
        Directory.CreateDirectory(job);
        try
        {
            var pdf = Path.Combine(job, "Szene_rev.001.pdf"); File.WriteAllText(pdf, "P");
            var work = new Pdm.Contracts.JobWork(Guid.NewGuid(), Pdm.Contracts.DerivativeFormat.Pdf, Guid.NewGuid(), "D000001", "26099 - Test/06_Zeichnungen",
                "Szene.SZA", 3, "001", true, null, null, "Szene_rev.001.pdf", [], [], OrderSubfolder: "08_Fertigung/PDF");
            var target = Path.Combine(order, "08_Fertigung", "PDF");

            Assert.Equal("Kopie in den Auftragsordner: " + target, DerivativeFiles.OrderFolderNote(work, [root]));
            DerivativeFiles.CopyToOrderFolder(work, [pdf], [root]);

            Assert.True(File.Exists(Path.Combine(target, "Szene_rev.001.pdf")));
            Assert.Empty(Directory.GetFiles(Path.Combine(order, "06_Zeichnungen")));     // nicht neben die Quelldatei
            Assert.Null(DerivativeFiles.TargetFolder(work with { OrderSubfolder = "../Fremd" }, [root]));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Viele_Kopien_werden_eine_Zeile()
    {
        var few = new[] { @"Kopie im Auftragsordner: C:\A\x.pdf", @"Kopie im Auftragsordner: C:\A\x.stp" };
        Assert.Equal(few, DerivativeFiles.Summarize(few, @"C:\A"));

        var many = Enumerable.Range(1, 41).Select(i => $@"Kopie im Auftragsordner: C:\A\x_Pos{i}.dxf")
            .Concat(Enumerable.Range(1, 5).Select(i => $"Veraltet verschoben: y{i}.dxf → Veraltet\\y{i}.dxf")).ToList();
        Assert.Equal(
            [@"Veraltet verschoben: 5 Dateien → C:\A\Veraltet", @"Kopie im Auftragsordner: 41 Dateien in C:\A"],
            DerivativeFiles.Summarize(many, @"C:\A"));
    }
}
