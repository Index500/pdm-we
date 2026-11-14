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

    private sealed record Entry(string Pos, string Name, string? Material, int Count, ArticleKind Kind, bool Standard);

    private static Entry Part(string pos, string name, string? material, int count = 1, ArticleKind kind = ArticleKind.Part) => new(pos, name, material, count, kind, false);

    private static Entry Norm(string pos, string designation, int count) => new(pos, designation, null, count, ArticleKind.StandardPart, true);

    private static async Task<Guid> CheckInAsync(PdmClient client, TestWorkspace ws, string order, string content, IReadOnlyList<Entry> entries)
    {
        var file = ws.Write($"{order}/06_Zeichnungen/{order[..5]}.SZA", content);
        var builder = new CheckInBuilder(ws.Root).AddFile(file, CadSystem.HiCad, DocumentKind.Scene, new Dictionary<string, string>());
        foreach (var e in entries)
        {
            if (e.Standard) builder.AddLibraryPart(file, new LibraryPart(e.Name, ArticleKind.StandardPart, e.Name, e.Name), e.Count, BomStructure.Normal, e.Pos, e.Count);
            else builder.AddScenePart(file, new ScenePart(e.Pos, e.Kind, e.Name, e.Material, SceneParts.PartNumber(order, e.Pos)), e.Count);
        }
        return (await builder.ExecuteAsync(client)).Result.Files.Single().DocumentId;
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
