using Pdm.Client;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Kopieren mit neuer Nummer: Kopiersatz vom Server, Kopie auf dem Arbeitsplatz mit umgebogenen Referenzen.</summary>
public sealed class CopyTests
{
    private const string Alice = "WAGNER\\alice";

    /// <summary>25031: Baugruppe mit zwei Blechen und einem Normteil aus der Bibliothek, dazu die Zeichnung der Baugruppe.</summary>
    private sealed record Set(string Asm, string Part1, string Part2, string Screw, string Drawing, Guid AsmId, Guid Part1Id, Guid Part2Id, Guid ScrewId, Guid DrawingId);

    private static async Task<Set> CheckInAsync(PdmClient client, TestWorkspace ws, TextInventor inventor)
    {
        var asm = ws.Write("25031 - Autohaus/01_Baugruppe/25031.iam", "ASM\nPROP:Part Number=25031");
        var p1 = ws.Write("25031 - Autohaus/02_Bauteile/25031_01.ipt", "P1\nPROP:Part Number=25031_01\nPROP:CAK_INDEX=002");
        var p2 = ws.Write("25031 - Autohaus/02_Bauteile/Winkel.ipt", "P2\nPROP:Part Number=W-4711");
        var screw = ws.Write("Bibliothek/ISO 4017 M8x20.ipt", "SCREW");
        var drw = ws.Write("25031 - Autohaus/06_Zeichnungen/25031.idw", "DRW");
        TextInventor.SetReferences(asm, p1, p2, screw);
        TextInventor.SetReferences(drw, asm);
        var r = (await WorkspaceCheckIn.Prepare(ws.Root, [asm, drw], source: inventor, previews: NoPreviews.Instance).Builder.ExecuteAsync(client)).Result.Files;
        Guid Id(string path) => r.Single(f => string.Equals(Path.GetFullPath(f.ClientId), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)).DocumentId;
        return new Set(asm, p1, p2, screw, drw, Id(asm), Id(p1), Id(p2), Id(screw), Id(drw));
    }

    [Fact]
    public async Task Kopiersatz_enthaelt_alle_Referenzen_und_die_Zeichnung()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var s = await CheckInAsync(client, ws, new TextInventor());

        var plan = await client.GetCopyPlanAsync(new CopyPlanRequest(s.AsmId));

        Assert.Equal(5, plan.Files.Count);
        var root = plan.Files[0];
        Assert.True(root.IsRoot);
        Assert.Equal(s.AsmId, root.DocumentId);
        Assert.Equal(new[] { s.Part1Id, s.Part2Id, s.ScrewId }.Order(), root.Children.Order());
        Assert.Equal("25031", root.Properties["Part Number"]);
        var drawing = plan.Files[^1];
        Assert.True(drawing.IsDrawing);
        Assert.Equal(s.DrawingId, drawing.DocumentId);
        Assert.Equal([s.AsmId], drawing.Children);

        var without = await client.GetCopyPlanAsync(new CopyPlanRequest(s.AsmId, IncludeDrawings: false));
        Assert.Equal(4, without.Files.Count);
        Assert.DoesNotContain(without.Files, f => f.IsDrawing);
    }

    [Fact]
    public async Task Kopie_fuer_neuen_Auftrag_bekommt_neue_Nummern_und_verwendet_nicht_kopierte_Originale()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var inventor = new TextInventor();
        var s = await CheckInAsync(client, ws, inventor);
        Directory.CreateDirectory(Path.Combine(ws.Root, "26012 - Neubau"));
        var plan = await client.GetCopyPlanAsync(new CopyPlanRequest(s.AsmId));

        // wie der Dialog vorschlaegt: alles aus dem Auftragsordner, nicht die Bibliothek; Winkel bleibt bewusst das Original
        var items = plan.Files.Where(f => f.FolderPath.StartsWith("25031") && f.DocumentId != s.Part2Id)
            .Select(f => new CopyItem(f, DocumentCopy.SuggestFolder(f.FolderPath, "26012 - Neubau"), DocumentCopy.SuggestName(f.FileName, "25031", "26012")))
            .ToList();
        var outcome = await DocumentCopy.RunAsync(client, plan, items, ws.Root, roots: [ws.Root], replacer: inventor, properties: inventor, source: inventor, previews: NoPreviews.Instance);

        // 0.67.0: Die Kopien bekommen Nummern aus dem PDM, auch wenn die Originale nach dem Auftrag hiessen.
        // Reihenfolge: erst die Modelle (Baugruppe, dann Bauteil), danach die Zeichnung zu ihrem Modell.
        var asm2 = Path.Combine(ws.Root, "26012 - Neubau", "01_Baugruppe", "EN-10001.iam");
        var p12 = Path.Combine(ws.Root, "26012 - Neubau", "02_Bauteile", "EN-10002.ipt");
        var drw2 = Path.Combine(ws.Root, "26012 - Neubau", "06_Zeichnungen", "EN-10001.idw");
        Assert.Equal(3, outcome.Copies.Count);
        Assert.All(outcome.Copies, c => Assert.NotEqual(c.Source.Number, c.Number));
        Assert.Equal([p12, s.Part2, s.Screw], TextInventor.References(asm2));        // Kopie + Originale
        Assert.Equal([asm2], TextInventor.References(drw2));
        Assert.Equal([s.Asm], TextInventor.References(s.Drawing));                  // Original unberuehrt
        Assert.Equal("EN-10001", TextInventor.Properties(asm2)["Part Number"]);
        Assert.Equal("EN-10002", TextInventor.Properties(p12)["Part Number"]);
        Assert.Equal("EN-10001", TextInventor.Properties(drw2)["Part Number"]);     // Zeichnung traegt die Nummer ihres Modells
        Assert.Equal("", TextInventor.Properties(p12)["CAK_INDEX"]);
        Assert.Equal("W-4711", TextInventor.Properties(s.Part2)["Part Number"]);
        Assert.Empty(outcome.Notes);

        var asmCopy = outcome.Copies.Single(c => c.Source.IsRoot);
        Assert.Equal(3, outcome.CheckIn.Result.Files.Count(f => f.Created));
        Assert.Equal(1, (await client.GetDocumentAsync(s.AsmId)).Summary.LatestVersion);   // Original keine neue Version
        Assert.Contains(await client.GetWhereUsedAsync(s.Part2Id), w => w.DocumentId == asmCopy.DocumentId);
        var detail = await client.GetDocumentAsync(asmCopy.DocumentId);
        Assert.Equal("26012 - Neubau/01_Baugruppe", detail.Summary.FolderPath);
        Assert.Contains($"Kopie von {(await client.GetDocumentAsync(s.AsmId)).Summary.Number}", detail.Versions[0].Comment);
        var relations = await client.GetRelationsAsync(asmCopy.DocumentId);
        Assert.Contains(relations.Targets, r => r.Type == RelationType.Other && r.Document?.Id == s.AsmId && r.Note!.StartsWith("Kopie von"));
    }

    [Fact]
    public async Task Kopie_wird_abgelehnt_wenn_ein_Ziel_schon_existiert_und_hinterlaesst_nichts()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var inventor = new TextInventor();
        var s = await CheckInAsync(client, ws, inventor);
        var plan = await client.GetCopyPlanAsync(new CopyPlanRequest(s.AsmId, IncludeDrawings: false));

        // gleicher Auftrag: "_Kopie"; das Teil soll aber genau wie ein vorhandenes heissen
        var items = plan.Files.Where(f => f.FolderPath.StartsWith("25031"))
            .Select(f => new CopyItem(f, f.FolderPath, f.DocumentId == s.Part1Id ? "Winkel.ipt" : DocumentCopy.SuggestName(f.FileName, "25031", "25031")))
            .ToList();
        var ex = await Assert.ThrowsAsync<CopyRejectedException>(() =>
            DocumentCopy.RunAsync(client, plan, items, ws.Root, roots: [ws.Root], replacer: inventor, properties: inventor, source: inventor, previews: NoPreviews.Instance));

        Assert.Contains(ex.Details, d => d.Contains("Winkel.ipt") && d.Contains("im PDM"));
        Assert.False(File.Exists(Path.Combine(ws.Root, "25031 - Autohaus", "01_Baugruppe", "25031_Kopie.iam")));
    }

    [Theory]
    // 0.67.0: Jede Kopie eines Inventor-Bauteils ist ein eigenes Teil und bekommt eine Nummer aus dem PDM - auch wenn
    // das Original noch einen Klartextnamen traegt. Sonst muesste man sie hinterher von Hand nachholen und raten.
    [InlineData("EN-10001.ipt", "25031", "26012", "(neue EN-Nummer).ipt")]
    [InlineData("EN-10002.iam", "25031", "25031", "(neue EN-Nummer).iam")]
    [InlineData("EN-10001_2.ipt", "25031", "26012", "(neue EN-Nummer).ipt")]
    [InlineData("Winkel.ipt", "25031", "26012", "(neue EN-Nummer).ipt")]
    [InlineData("25031_03.ipt", "25031", "26012", "(neue EN-Nummer).ipt")]
    [InlineData("25031_03.ipt", "25031", "25031", "(neue EN-Nummer).ipt")]               // gleicher Auftrag
    [InlineData("Kranaufhängung.iam", "25031", "25031", "(neue EN-Nummer).iam")]
    // Inventor-Zeichnungen heissen wie ihr Modell
    [InlineData("ZNG-10001.idw", "25031", "26012", "(neue Zeichnungsnummer).idw")]
    [InlineData("EN-10001.idw", "25031", "26012", "(neue Zeichnungsnummer).idw")]
    [InlineData("EN-10001_2.idw", "25031", "26012", "(neue Zeichnungsnummer).idw")]      // zweite Zeichnung zum Modell
    [InlineData("25031.idw", "25031", "26012", "(neue Zeichnungsnummer).idw")]
    [InlineData("Kranaufhängung.idw", "25031", "25031", "(neue Zeichnungsnummer).idw")]
    // HiCAD-Szenen und alles andere: Projektnummer tauschen, sonst "_Kopie"
    [InlineData("25031_03.sza", "25031", "26012", "26012_03.sza")]
    [InlineData("250311.sza", "25031", "26012", "250311_Kopie.sza")]                     // andere Nummer, nur gleicher Anfang
    [InlineData("Halle.sza", "25031", "26012", "Halle_Kopie.sza")]
    [InlineData("25031_Stückliste.xlsx", "25031", "26012", "26012_Stückliste.xlsx")]
    public void Namensvorschlag(string name, string from, string to, string expected) =>
        Assert.Equal(expected, DocumentCopy.SuggestName(name, from, to));

    /// <summary>
    /// 0.68.0: Die Begleitdateien der Inventor-Simulation (AIP\FEA) sind keine Konstruktion - die Kopie rechnet sie neu.
    /// Sie sind im Kopierdialog nicht vorgewählt; sonst scheitert die Kopie an Dateien, die im Auftragsordner schon liegen.
    /// </summary>
    [Theory]
    [InlineData("f9zmjbqg1.fmsh", true)]
    [InlineData("f9zmjbqgw.fres", true)]
    [InlineData("f9zmjbqg0.fwiz", true)]
    [InlineData("f9zmjbqf4.fins", true)]
    [InlineData("f9zmjbqg0.fsat", true)]
    [InlineData("f9zmjbqg0.ftes", true)]
    [InlineData("EN-10001.ipt", false)]
    [InlineData("Kranaufhängung.iam", false)]
    [InlineData("25033_02.idw", false)]
    [InlineData("Berechnung.pdf", false)]
    public void Simulationsdateien_erkennen(string file, bool expected) =>
        Assert.Equal(expected, DocumentCopy.IsSimulationFile(file));

    /// <summary>
    /// 0.68.1: Die Zeichnung einer Baugruppe verweist auch auf deren Teile - in beliebiger Reihenfolge. Ihre Nummer
    /// kommt vom Hauptmodell: dem kopierten Wurzelelement, sonst einer Baugruppe, sonst dem ersten Modell. Vorher
    /// entschied die Reihenfolge, und die Zeichnung der Baugruppe bekam die Nummer eines ihrer Bleche.
    /// </summary>
    [Fact]
    public void Zeichnung_folgt_dem_Hauptmodell_nicht_der_Reihenfolge()
    {
        var blech = Source("Blech.ipt", DocumentKind.Part, isRoot: false);
        var winkel = Source("Winkel.ipt", DocumentKind.Part, isRoot: false);
        var baugruppe = Source("Kranaufhängung.iam", DocumentKind.Assembly, isRoot: true);
        var unterbau = Source("Unterbau.iam", DocumentKind.Assembly, isRoot: false);

        Assert.Equal(baugruppe, DocumentCopy.MainModel([blech, winkel, baugruppe]));      // Wurzel zaehlt, egal wo sie steht
        Assert.Equal(unterbau, DocumentCopy.MainModel([blech, unterbau, winkel]));        // ohne Wurzel: die Baugruppe
        Assert.Equal(blech, DocumentCopy.MainModel([blech, winkel]));                     // nur Teile: das erste
        Assert.Null(DocumentCopy.MainModel([]));                                          // kein Modell mitkopiert
    }

    private static CopySource Source(string fileName, DocumentKind kind, bool isRoot) => new(
        Guid.NewGuid(), "D000001", "25031 - Autohaus/01_Baugruppe", fileName, CadSystem.Inventor, kind, 1, "hash", 0,
        [], isRoot, IsDrawing: false, new Dictionary<string, string>());

    /// <summary>
    /// 0.62.0: Die mitkopierte Zeichnung heisst wie das kopierte Modell. Eine Zeichnung ohne mitkopiertes Modell
    /// (hier die alte ZNG-Zeichnung) bekommt eine eigene Nummer aus dem EN-Kreis.
    /// </summary>
    [Fact]
    public async Task Kopierte_Zeichnung_heisst_wie_das_kopierte_Modell()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var inventor = new TextInventor();
        var model = ws.Write("25031 - Autohaus/02_Bauteile/EN-10001.ipt", "P1\nPROP:Part Number=EN-10001");
        var drawing = ws.Write("25031 - Autohaus/06_Zeichnungen/EN-10001.idw", "DRW\nPROP:Part Number=EN-10001");
        var alone = ws.Write("25031 - Autohaus/06_Zeichnungen/ZNG-10001.idw", "DRW2\nPROP:Part Number=ZNG-10001");
        TextInventor.SetReferences(drawing, model);
        var checkedIn = (await WorkspaceCheckIn.Prepare(ws.Root, [drawing, alone], source: inventor, previews: NoPreviews.Instance)
            .Builder.ExecuteAsync(client)).Result.Files;
        Guid Id(string path) => checkedIn.Single(f => string.Equals(Path.GetFullPath(f.ClientId), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)).DocumentId;
        Assert.Equal("EN-10001", await client.NextNumberAsync(PartNumbers.Key));         // der Kreis steht auf 10002

        // Modell mit seiner Zeichnung kopieren
        var plan = await client.GetCopyPlanAsync(new CopyPlanRequest(Id(model)));
        var items = plan.Files.Select(f => new CopyItem(f, f.FolderPath, DocumentCopy.SuggestName(f.FileName, "25031", "25031"))).ToList();
        Assert.Equal(["(neue EN-Nummer).ipt", "(neue Zeichnungsnummer).idw"], items.Select(i => i.FileName));

        var outcome = await DocumentCopy.RunAsync(client, plan, items, ws.Root, roots: [ws.Root], replacer: inventor, properties: inventor,
            source: inventor, previews: NoPreviews.Instance);

        var modelCopy = Path.Combine(ws.Root, "25031 - Autohaus", "02_Bauteile", "EN-10002.ipt");
        var drawingCopy = Path.Combine(ws.Root, "25031 - Autohaus", "06_Zeichnungen", "EN-10002.idw");
        Assert.Equal([modelCopy, drawingCopy], outcome.Copies.Select(c => c.Path).Order());
        Assert.Equal("EN-10002", TextInventor.Properties(modelCopy)["Part Number"]);
        Assert.Equal("EN-10002", TextInventor.Properties(drawingCopy)["Part Number"]);   // Zeichnungsnummer = Bauteilnummer
        Assert.Equal([modelCopy], TextInventor.References(drawingCopy));                 // Kopie zeigt auf die Kopie

        // Zeichnung ohne mitkopiertes Modell: eigene Nummer aus dem EN-Kreis
        var lonePlan = await client.GetCopyPlanAsync(new CopyPlanRequest(Id(alone)));
        var loneItems = lonePlan.Files.Select(f => new CopyItem(f, f.FolderPath, DocumentCopy.SuggestName(f.FileName, "25031", "25031"))).ToList();
        var loneOutcome = await DocumentCopy.RunAsync(client, lonePlan, loneItems, ws.Root, roots: [ws.Root], replacer: inventor,
            properties: inventor, source: inventor, previews: NoPreviews.Instance);

        Assert.Equal(Path.Combine(ws.Root, "25031 - Autohaus", "06_Zeichnungen", "EN-10003.idw"), loneOutcome.Copies.Single().Path);
    }

    /// <summary>0.60.0: Die Kopie eines Bauteils mit EN-Nummer ist ein eigenes Teil und bekommt eine frische Nummer.</summary>
    [Fact]
    public async Task Kopie_eines_Bauteils_bekommt_eine_frische_EN_Nummer()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var inventor = new TextInventor();
        var part = ws.Write("25031 - Autohaus/02_Bauteile/EN-10001.ipt", "P1\nPROP:Part Number=EN-10001\nPROP:Description=Konsole links");
        var checkedIn = (await WorkspaceCheckIn.Prepare(ws.Root, [part], source: inventor, previews: NoPreviews.Instance).Builder.ExecuteAsync(client)).Result.Files;
        Assert.Equal("EN-10001", await client.NextNumberAsync(PartNumbers.Key));      // der Kreis steht auf 10002
        var plan = await client.GetCopyPlanAsync(new CopyPlanRequest(checkedIn.Single().DocumentId));
        var file = plan.Files.Single();

        var items = new List<CopyItem> { new(file, file.FolderPath, DocumentCopy.SuggestName(file.FileName, "25031", "25031")) };
        Assert.Equal("(neue EN-Nummer).ipt", items[0].FileName);                      // im Dialog sichtbar, noch keine Nummer geholt

        var outcome = await DocumentCopy.RunAsync(client, plan, items, ws.Root, roots: [ws.Root], replacer: inventor, properties: inventor,
            source: inventor, previews: NoPreviews.Instance);

        var copy = Path.Combine(ws.Root, "25031 - Autohaus", "02_Bauteile", "EN-10002.ipt");
        Assert.Equal(copy, outcome.Copies.Single().Path);
        Assert.Equal("EN-10002", TextInventor.Properties(copy)["Part Number"]);       // Datei und Bauteilnummer dieselbe neue Nummer
        Assert.Equal("EN-10001", TextInventor.Properties(part)["Part Number"]);       // Original unberührt
        var articles = await client.SearchArticlesAsync();
        Assert.Equal(["EN-10001", "EN-10002"], articles.Select(a => a.PartNumber).Order());
    }

    /// <summary>
    /// 0.71.0: Vorauswahl im Kopierdialog. Eine Kopie in denselben Auftrag ist eine Variante - nur die Wurzel bekommt
    /// eine neue Nummer, die unveraenderten Teile darunter bleiben dieselben Dokumente und werden mitverwendet. In einen
    /// anderen Auftrag wird alles aus dem Auftragsordner kopiert, sonst zeigte die neue Baugruppe auf Dateien des alten.
    /// Vorher bekam in beiden Faellen jedes Teil eine neue EN-Nummer.
    /// </summary>
    [Fact]
    public void Vorauswahl_verwendet_unveraenderte_Teile_im_selben_Auftrag_weiter()
    {
        var blech = Source("25031_01.ipt", DocumentKind.Part, isRoot: false);
        var winkel = Source("Winkel.ipt", DocumentKind.Part, isRoot: false);
        var schraube = Source("ISO 4017 M8x20.ipt", DocumentKind.Part, isRoot: false) with { FolderPath = "Bibliothek" };
        var netz = Source("f9zmjbqg1.fmsh", DocumentKind.Other, isRoot: false);
        var asm = Source("25031.iam", DocumentKind.Assembly, isRoot: true) with { Children = [blech.DocumentId, winkel.DocumentId, schraube.DocumentId] };
        var asmDrawing = Source("25031.idw", DocumentKind.Drawing, isRoot: false) with { IsDrawing = true, Children = [asm.DocumentId, blech.DocumentId] };
        var winkelDrawing = Source("Winkel.idw", DocumentKind.Drawing, isRoot: false) with { IsDrawing = true, Children = [winkel.DocumentId] };
        var plan = new CopyPlan([asm, blech, winkel, schraube, netz, asmDrawing, winkelDrawing]);

        // Variante im selben Auftrag: nur die Baugruppe und ihre Zeichnung - die Zeichnung des Winkels bleibt beim Original
        var variant = DocumentCopy.Preselect(plan, "25031 - Autohaus", reuseUnchanged: true, includeDrawings: true);
        Assert.Equal(new[] { asm.DocumentId, asmDrawing.DocumentId }.Order(), variant.Order());

        // Anderer Auftrag: alles aus dem Auftragsordner - ohne Normteil aus der Bibliothek und ohne Simulationsdatei
        var full = DocumentCopy.Preselect(plan, "25031 - Autohaus", reuseUnchanged: false, includeDrawings: true);
        Assert.Equal(new[] { asm.DocumentId, blech.DocumentId, winkel.DocumentId, asmDrawing.DocumentId, winkelDrawing.DocumentId }.Order(), full.Order());

        // Zeichnungen abgewaehlt: nur Modelle
        Assert.Equal(new[] { asm.DocumentId }, DocumentCopy.Preselect(plan, "25031 - Autohaus", reuseUnchanged: true, includeDrawings: false).ToArray());
        Assert.Equal(new[] { asm.DocumentId, blech.DocumentId, winkel.DocumentId }.Order(),
            DocumentCopy.Preselect(plan, "25031 - Autohaus", reuseUnchanged: false, includeDrawings: false).Order());

        // Derselbe Auftrag: die Projektnummer vorn entscheidet, nicht der ganze Ordnername
        Assert.True(DocumentCopy.SameOrder("25031 - Autohaus", "25031 - Autohaus (Halle 2)"));
        Assert.False(DocumentCopy.SameOrder("25031 - Autohaus", "26012 - Neubau"));
        Assert.True(DocumentCopy.SameOrder("Bibliothek", "Bibliothek"));
        Assert.False(DocumentCopy.SameOrder("Bibliothek", "25031 - Autohaus"));
    }

    [Fact]
    public void Ordnervorschlag_und_Projektnummer()
    {
        Assert.Equal("26012 - Neubau/02_Bauteile", DocumentCopy.SuggestFolder("25031 - Autohaus/02_Bauteile", "26012 - Neubau"));
        Assert.Equal("26012 - Neubau", DocumentCopy.SuggestFolder("25031 - Autohaus", "26012 - Neubau"));
        Assert.Equal("25031", DocumentCopy.ProjectNumberOf("25031 - Autohaus"));
        Assert.Null(DocumentCopy.ProjectNumberOf("Bibliothek"));
    }

    /// <summary>
    /// 0.72.0: Wiederholteile werden nie mitkopiert - die Kopie verwendet dasselbe Dokument mit derselben Nummer weiter,
    /// auch beim Kopieren in einen anderen Auftrag und auch, wenn man eine Variante im Wiederholteil-Ordner selbst macht.
    /// </summary>
    [Fact]
    public void Vorauswahl_laesst_Wiederholteile_in_Ruhe()
    {
        var blech = Source("25031_01.ipt", DocumentKind.Part, isRoot: false);
        var fuss = Source("Fussplatte.ipt", DocumentKind.Part, isRoot: false) with { FolderPath = "Wiederholteile" };
        var fussDrawing = Source("Fussplatte.idw", DocumentKind.Drawing, isRoot: false)
            with { FolderPath = "Wiederholteile", IsDrawing = true, Children = [fuss.DocumentId] };
        var asm = Source("25031.iam", DocumentKind.Assembly, isRoot: true) with { Children = [blech.DocumentId, fuss.DocumentId] };

        // Anderer Auftrag: alles aus dem Auftragsordner, aber nicht die Fussplatte aus den Wiederholteilen
        var full = DocumentCopy.Preselect(new CopyPlan([asm, blech, fuss, fussDrawing]), "25031 - Autohaus", reuseUnchanged: false, includeDrawings: true);
        Assert.Equal(new[] { asm.DocumentId, blech.DocumentId }.Order(), full.Order());

        // Variante eines Wiederholteils: nur die Wurzel bekommt eine neue Nummer, die Teile darunter bleiben
        var konsole = Source("Konsole.iam", DocumentKind.Assembly, isRoot: true) with { FolderPath = "Wiederholteile", Children = [fuss.DocumentId] };
        var variant = DocumentCopy.Preselect(new CopyPlan([konsole, fuss, fussDrawing]), "Wiederholteile", reuseUnchanged: false, includeDrawings: true);
        Assert.Equal(new[] { konsole.DocumentId }, variant.ToArray());
    }
}
