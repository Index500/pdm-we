using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>
/// HiCAD-Szenenteile (Entscheidung 15): Szene = Dokument, interne Teile = Artikel je Position mit Sachnummer
/// "Auftrag-Position", Normteile als gemeinsame Bibliotheksartikel; Stueckliste der Szene mit Werkstoff.
/// </summary>
public sealed class HiCadPartTests
{
    private const string Alice = "WAGNER\\alice";

    private sealed record Entry(string Pos, string Name, string? Material, int Count, ArticleKind Kind, bool Standard, string? Within = null);

    private static Entry Part(string pos, string name, string? material, int count = 1, ArticleKind kind = ArticleKind.Part, string? within = null) =>
        new(pos, name, material, count, kind, false, within);

    private static Entry Norm(string pos, string designation, int count, string? within = null) => new(pos, designation, null, count, ArticleKind.StandardPart, true, within);

    private static async Task<Guid> CheckInAsync(PdmClient client, TestWorkspace ws, string order, string content, IReadOnlyList<Entry> entries)
    {
        var file = ws.Write($"{order}/06_Zeichnungen/{order[..5]}.SZA", content);
        var builder = new CheckInBuilder(ws.Root).AddFile(file, CadSystem.HiCad, DocumentKind.Scene, new Dictionary<string, string>());
        foreach (var e in entries)
        {
            if (e.Standard) builder.AddLibraryPart(file, new LibraryPart(e.Name, ArticleKind.StandardPart, e.Name, e.Name), e.Count, BomStructure.Normal, e.Pos, e.Count, within: e.Within);
            else builder.AddScenePart(file, new ScenePart(e.Pos, e.Kind, e.Name, e.Material, SceneParts.PartNumber(order, e.Pos)), e.Count, within: e.Within);
        }
        return (await builder.ExecuteAsync(client)).Result.Files.Single().DocumentId;
    }

    [Fact]
    public void Vorkommen_werden_je_Baugruppe_zusammengefasst()
    {
        static ScenePosition O(string pos, ArticleKind kind = ArticleKind.Part, string? within = null, bool standard = false, string? material = null) =>
            new(pos, standard, kind, "T" + pos, material, 1, within);

        // Baugruppe 10 zweimal eingebaut, je 3x Teil 5 und 4 Schrauben; Teil 5 zusaetzlich einmal lose; Baugruppe 20 ohne Teile
        var occurrences = new List<ScenePosition> { O("10", ArticleKind.Assembly), O("10", ArticleKind.Assembly), O("5"), O("20", ArticleKind.Assembly) };
        for (var i = 0; i < 6; i++) occurrences.Add(O("5", within: "10", material: i == 3 ? "S235JR" : null));
        for (var i = 0; i < 8; i++) occurrences.Add(O("10001", ArticleKind.StandardPart, "10", standard: true));

        var grouped = SceneParts.Group(occurrences);
        Assert.Equal(
            [("5", (string?)null, 1), ("10", null, 2), ("20", null, 1), ("5", "10", 3), ("10001", "10", 4)],
            grouped.Select(p => (p.Position, p.Within, p.Count)).OrderBy(p => p.Within ?? "").ThenBy(p => p.Position.Length).ThenBy(p => p.Position).ToList());
        Assert.Equal("S235JR", grouped.Single(p => p is { Position: "5", Within: "10" }).Material);
        Assert.Null(grouped[0].Within);   // oberste Ebene zuerst
    }

    [Fact]
    public async Task Mehrstufige_Szene_Struktur_Stueckliste_und_Teileliste()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);

        // Szene: Rahmen (Pos 1) mit 2x Konsole (Pos 10: je 3x Blech 11 + 4 Schrauben), 1x Blech 11 lose im Rahmen, Abdeckung 2 oben
        var id = await CheckInAsync(client, ws, "26003 - Rahmen", "SZA mehrstufig",
        [
            Part("1", "Rahmen", null, kind: ArticleKind.Assembly),
            Part("2", "Abdeckung", "DC01"),
            Part("10", "Konsole", null, 2, ArticleKind.Assembly, within: "1"),
            Part("11", "Blech", "S235JR", within: "1"),
            Part("11", "Blech", "S235JR", 3, within: "10"),
            Norm("10001", "ISO 4017-M8x20-8.8", 4, within: "10"),
        ]);

        // Strukturbaum: Rahmen > Konsole > Blech/Schraube
        var tree = await client.GetStructureAsync(id);
        Assert.Equal(["1", "2"], tree.Select(n => n.ItemNumber).ToList());
        var rahmen = tree.Single(n => n.ItemNumber == "1");
        Assert.Equal(["10", "11"], rahmen.Children.Select(n => n.ItemNumber).OrderBy(x => x).ToList());
        var konsole = rahmen.Children.Single(n => n.ItemNumber == "10");
        Assert.Equal(2m, konsole.Quantity);
        Assert.Equal([("10001", 4m), ("11", 3m)], konsole.Children.Select(n => (n.ItemNumber!, n.Quantity)).OrderBy(x => x.Item1).ToList());

        // strukturierte Stueckliste: eingerueckt, Menge je Baugruppe
        var bom = await client.GetBomAsync(id);
        Assert.Equal(
            [("1", 0, 1m), ("10", 1, 2m), ("11", 2, 3m), ("10001", 2, 4m), ("11", 1, 1m), ("2", 0, 1m)],
            bom.Rows.Select(r => (r.Position, r.Level, r.Quantity)).ToList());
        Assert.Single(bom.Rows.Where(r => r.Position == "11").Select(r => r.ArticleNumber).Distinct());   // ein Artikel je Position

        // Teileliste: Baugruppen aufgeloest, Mengen multipliziert (Blech 2*3 + 1 = 7, Schrauben 2*4 = 8)
        var parts = await client.GetBomAsync(id, BomMode.PartsOnly);
        Assert.Equal([("Abdeckung", 1m), ("Blech", 7m), ("ISO 4017-M8x20-8.8", 8m)],
            parts.Rows.Select(r => (r.Name, r.Quantity)).OrderBy(r => r.Name).ToList());
    }

    [Fact]
    public async Task Projekt_spaeter_angelegt_bekommt_auch_die_Szenenartikel()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await CheckInAsync(client, ws, "26099 - PDM Probelauf", "SZA", [Part("1", "Rahmen", null, kind: ArticleKind.Assembly), Part("2", "Blech", "S235JR", within: "1")]);
        Assert.All(await client.SearchArticlesAsync("26099-"), a => Assert.Null(a.ProjectNumber));

        await client.CreateProjectAsync(new ProjectSaveRequest("26099", "PDM Probelauf", "Testkunde"));

        var articles = await client.SearchArticlesAsync("26099-");
        Assert.Equal(2, articles.Count);
        Assert.All(articles, a => Assert.Equal("26099", a.ProjectNumber));
    }

    [Fact]
    public async Task Within_nur_bei_HiCAD_Szenen()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var file = ws.Write("26001 - Günster/01_Modelle/Bg.iam", "iam");
        var builder = new CheckInBuilder(ws.Root).AddFile(file, CadSystem.Inventor, DocumentKind.Assembly, new Dictionary<string, string>())
            .AddLibraryPart(file, new LibraryPart("ISO 4017-M8x20", ArticleKind.StandardPart, "Schraube"), 2, within: "1");
        await Assert.ThrowsAsync<PdmClientException>(() => builder.ExecuteAsync(client));
    }

    [Fact]
    public void Sachnummer_aus_Auftrag_und_Position()
    {
        Assert.Equal("26001-1002", SceneParts.PartNumber("26001 - Günster/06_Zeichnungen", "1002"));
        Assert.Equal("26097-5", SceneParts.PartNumber("Aufträge/2026/26097 - Test", "5"));
        Assert.Equal("1002", SceneParts.PartNumber("Konstruktion", "1002"));        // ohne Auftrag: nur die Position
    }

    [Fact]
    public async Task Szenenteile_werden_Artikel_mit_Stueckliste_und_folgen_der_Szene()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        const string Order = "26001 - Günster";

        var id = await CheckInAsync(client, ws, Order, "SZA v1",
        [
            Part("1", "Lagerbock", null, kind: ArticleKind.Assembly),
            Part("1003", "Welle", "S235JR"),
            Norm("10002", "ISO 4762-M6x16-8.8", 4),
        ]);

        var bom = await client.GetBomAsync(id);
        Assert.Equal(3, bom.Rows.Count);
        var welle = bom.Rows.Single(r => r.Name == "Welle");
        Assert.Equal(("1003", 1m, "26001-1003", "S235JR", ArticleKind.Part), (welle.Position, welle.Quantity, welle.PartNumber, welle.Material, welle.Kind));
        var screw = bom.Rows.Single(r => r.Kind == ArticleKind.StandardPart);
        Assert.Equal((4m, "ISO 4762-M6x16-8.8"), (screw.Quantity, screw.StandardDesignation));
        Assert.Equal(ArticleKind.Assembly, bom.Rows.Single(r => r.Position == "1").Kind);

        // neue Version: gleicher Artikel je Position, Werkstoff aus dem CAD, Benennung bleibt (im PDM gepflegt)
        await CheckInAsync(client, ws, Order, "SZA v2",
        [
            Part("1", "Lagerbock", null, kind: ArticleKind.Assembly),
            Part("1003", "Welle neu benannt", "C45"),
            Norm("10002", "ISO 4762-M6x16-8.8", 6),
        ]);
        var bom2 = await client.GetBomAsync(id);
        var welle2 = bom2.Rows.Single(r => r.Position == "1003");
        Assert.Equal((welle.ArticleNumber, "Welle", "C45"), (welle2.ArticleNumber, welle2.Name, welle2.Material));
        Assert.Equal(6m, bom2.Rows.Single(r => r.Kind == ArticleKind.StandardPart).Quantity);

        // Status und Index folgen der Szene
        await client.ChangeStateAsync(LifecycleAction.Submit, [id]);
        await client.ChangeStateAsync(LifecycleAction.Release, [id]);
        var article = (await client.SearchArticlesAsync("26001-1003")).Single();
        Assert.Equal((LifecycleState.Released, "001"), (article.State, article.Revision));
        Assert.Equal(id, article.MainDocument?.Id);

        // Normteil in einem anderen Auftrag: derselbe Bibliotheksartikel; eigene Teile dort mit eigener Sachnummer
        var other = await CheckInAsync(client, ws, "26002 - Test", "SZA anderer Auftrag", [Norm("10000", "ISO 4762-M6x16-8.8", 2)]);
        Assert.Equal(screw.ArticleNumber, (await client.GetBomAsync(other)).Rows.Single().ArticleNumber);
    }

    [Fact]
    public async Task Szenenteil_nur_in_HiCAD_Szenen()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var file = ws.Write("26001 - Günster/01_Modelle/Teil.ipt", "ipt");
        var builder = new CheckInBuilder(ws.Root).AddFile(file, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string>())
            .AddScenePart(file, new ScenePart("1", ArticleKind.Part, "x"), 1);
        await Assert.ThrowsAsync<PdmClientException>(() => builder.ExecuteAsync(client));
    }
}
