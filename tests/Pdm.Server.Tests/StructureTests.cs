using Pdm.Client;
using Pdm.Contracts;
using Pdm.Server.Services;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E9: Struktur aus dem CAD, Normteile als Bibliotheksartikel (Entscheidung 10), Stuecklisten, Verwendung.</summary>
public sealed class StructureTests
{
    private const string Alice = "WAGNER\\alice";

    private static readonly LibraryPart Screw = new("DIN EN 14399-4 - M12 x 45", ArticleKind.StandardPart, "Sechskantschraube",
        "DIN EN 14399-4 - M12 x 45", "DIN EN 14399-4 - M12 x 45");

    /// <summary>Baugruppe 25031 mit zwei Blechen (Pos. 1 und 2) und vier Schrauben aus dem Content Center (Pos. 3).</summary>
    private static (CheckInBuilder Builder, string Asm) Set(TestWorkspace ws, string order = "25031", string asmContent = "ASM v1")
    {
        var a = ws.Write($"{order}/01_Baugruppe/{order}.iam", asmContent);
        var p1 = ws.Write($"{order}/02_Bauteile/Blech_1000.ipt", "P1 " + order);
        var p2 = ws.Write($"{order}/02_Bauteile/Blech_1001.ipt", "P2 " + order);
        var b = new CheckInBuilder(ws.Root)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly, new Dictionary<string, string> { ["Part Number"] = order })
            .AddFile(p1, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Description"] = "Blech 300x350x6" })
            .AddFile(p2, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Description"] = "Blech 80x120x15" })
            .AddReference(a, p1).AddReference(a, p2)
            .AddStructure(a, p1, 1, itemNumber: "1", quantity: 1)
            .AddStructure(a, p2, 2, itemNumber: "2", quantity: 2)
            .AddLibraryPart(a, Screw, 4, itemNumber: "3", quantity: 4);
        return (b, a);
    }

    [Fact]
    public async Task Struktur_kommt_aus_dem_Check_in_und_Normteil_wird_Bibliotheksartikel()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (builder, asm) = Set(ws);
        var result = (await builder.ExecuteAsync(client)).Result;
        var asmId = result.Files.Single(f => f.ClientId == asm).DocumentId;

        var tree = await client.GetStructureAsync(asmId);

        Assert.Equal(3, tree.Count);
        Assert.Equal(["Blech_1000.ipt", "Blech_1001.ipt", null], tree.Select(n => n.Document?.FileName));
        Assert.Equal(2, tree[1].Quantity);
        var screw = tree[2];
        Assert.Null(screw.Document);
        Assert.Equal(ArticleKind.StandardPart, screw.Article!.Kind);
        Assert.Equal("Sechskantschraube", screw.Article.Name);
        Assert.Equal("DIN EN 14399-4 - M12 x 45", screw.Article.StandardDesignation);
        Assert.Equal(LifecycleState.Released, screw.Article.State);       // Normteile sind direkt freigegeben
        Assert.Equal(4, screw.Quantity);
        Assert.Equal(BomStructure.Purchased, screw.BomStructure);
        Assert.Matches("^A\\d{6}$", tree[0].Article!.Number);               // Blech hat seinen Artikel aus E8

        var bom = await client.GetBomAsync(asmId);
        Assert.Equal(["1", "2", "3"], bom.Rows.Select(r => r.Position));
        Assert.Equal([1m, 2m, 4m], bom.Rows.Select(r => r.Quantity));
        Assert.Equal(screw.Article.Number, bom.Rows[2].ArticleNumber);
        Assert.Null(bom.Rows[2].DocumentNumber);
    }

    [Fact]
    public async Task Normteil_wird_ueber_Auftraege_wiederverwendet_und_zeigt_seine_Verwendung()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await Set(ws, "25031").Builder.ExecuteAsync(client);
        await Set(ws, "25032").Builder.ExecuteAsync(client);

        var screws = await client.SearchArticlesAsync("M12 x 45");          // Suche findet auch die Normbezeichnung
        var screw = Assert.Single(screws);
        Assert.Null(screw.MainDocument);

        var detail = await client.GetArticleAsync(screw.Id);
        Assert.Equal(["25031.iam", "25032.iam"], detail.Usage!.Select(u => u.Assembly.FileName));
        Assert.All(detail.Usage!, u => { Assert.Equal(4, u.Quantity); Assert.Equal("3", u.ItemNumber); });

        var blech = (await client.SearchArticlesAsync("300x350")).First();
        var blechUsage = (await client.GetArticleAsync(blech.Id)).Usage!;
        Assert.Equal(1, Assert.Single(blechUsage).Quantity);
    }

    [Fact]
    public async Task Normteil_im_Auftragsordner_nutzt_denselben_Bibliotheksartikel()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await Set(ws).Builder.ExecuteAsync(client);

        // Kopie aus dem Content Center im Auftrag (03_Normteile), Stuecklistenstruktur "Kaufteil"
        var a = ws.Write("25033/01_Baugruppe/25033.iam", "ASM 25033");
        var n = ws.Write("25033/03_Normteile/DIN EN 14399-4 - M12 x 45.ipt", "SCREW COPY");
        var b = new CheckInBuilder(ws.Root)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(n, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string>
            {
                ["Part Number"] = "DIN EN 14399-4 -  M12 x 45", ["Description"] = "Sechskantschraube",
                [PdmPropertyNames.BomStructure] = "Purchased", [PdmPropertyNames.ContentFamily] = "DIN EN 14399-4",
            })
            .AddReference(a, n)
            .AddStructure(a, n, 8, BomStructure.Purchased);
        await b.ExecuteAsync(client);

        var screw = Assert.Single(await client.SearchArticlesAsync("Sechskantschraube"));
        var detail = await client.GetArticleAsync(screw.Id);
        Assert.Equal("DIN EN 14399-4 - M12 x 45.ipt", Assert.Single(detail.Documents).FileName);
        Assert.Equal(["25031.iam", "25033.iam"], detail.Usage!.Select(u => u.Assembly.FileName));
        Assert.Equal(5, (await client.SearchArticlesAsync()).Count);                // 2 Baugruppen, 2 Bleche, 1 Schraube - keine eigene Nummer für die Kopie
    }

    [Fact]
    public async Task Teileliste_multipliziert_Mengen_und_loest_Phantom_und_Referenz_auf()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var top = ws.Write("25040/01_Baugruppe/Top.iam", "TOP");
        var sub = ws.Write("25040/01_Baugruppe/Konsole.iam", "SUB");
        var phantom = ws.Write("25040/03_Normteile/HV-M12 Garnitur.iam", "PHANTOM");
        var rohr = ws.Write("25040/02_Bauteile/Rohr.ipt", "ROHR");
        var hilfe = ws.Write("25040/02_Bauteile/Hilfskörper.ipt", "REF");
        var b = new CheckInBuilder(ws.Root)
            .AddFile(top, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(sub, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(phantom, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(rohr, CadSystem.Inventor, DocumentKind.Part)
            .AddFile(hilfe, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(top, sub).AddReference(top, phantom).AddReference(top, hilfe).AddReference(sub, rohr)
            .AddStructure(top, sub, 2)
            .AddStructure(top, phantom, 3, BomStructure.Phantom)
            .AddStructure(top, hilfe, 1, BomStructure.Reference)
            .AddStructure(sub, rohr, 2, totalQuantity: "234.000 mm")
            .AddLibraryPart(phantom, Screw, 1)
            .AddLibraryPart(sub, Screw, 2);
        var topId = (await b.ExecuteAsync(client)).Result.Files.Single(f => f.ClientId == top).DocumentId;

        var structured = await client.GetBomAsync(topId);                   // ohne CAD-Stueckliste: aus den Vorkommen
        Assert.Equal(["Konsole", "Sechskantschraube"], structured.Rows.Select(r => r.Name));
        Assert.Equal([2m, 3m], structured.Rows.Select(r => r.Quantity));     // Schraube aus der Phantom-Garnitur hochgezogen

        var parts = await client.GetBomAsync(topId, BomMode.PartsOnly);
        var byName = parts.Rows.ToDictionary(r => r.Name);
        Assert.Equal(2, byName.Count);                                       // keine Baugruppen, kein Referenzteil
        Assert.Equal(4, byName["Rohr"].Quantity);                            // 2 Konsolen x 2 Rohre
        Assert.Equal("468 mm", byName["Rohr"].TotalQuantity);               // 2 Rohre je 117 mm laut CAD, 4 Rohre = 468 mm
        Assert.Equal(7, byName["Sechskantschraube"].Quantity);               // 2 x 2 in den Konsolen + 3 x 1 in den Garnituren

        var tree = await client.GetStructureAsync(topId);
        Assert.Equal("Rohr.ipt", Assert.Single(tree[0].Children, c => c.Document is not null).Document!.FileName);
        Assert.False(tree.Single(n => n.BomStructure == BomStructure.Reference).BomRelevant);
    }

    [Fact]
    public async Task Unveraenderte_Baugruppe_bekommt_die_Struktur_nachgereicht()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var a = ws.Write("25031/01_Baugruppe/25031.iam", "ASM");
        var p = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "P");
        var before = await new CheckInBuilder(ws.Root)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly).AddFile(p, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(a, p).ExecuteAsync(client);
        var asmId = before.Result.Files.Single(f => f.ClientId == a).DocumentId;
        Assert.Empty(await client.GetStructureAsync(asmId));

        var after = await new CheckInBuilder(ws.Root)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly).AddFile(p, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(a, p).AddStructure(a, p, 3).ExecuteAsync(client);

        Assert.Equal(0, after.NewVersions);
        Assert.Equal(3, Assert.Single(await client.GetStructureAsync(asmId)).Quantity);
    }

    [Fact]
    public async Task Strukturposition_mit_fremder_Datei_wird_abgelehnt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var a = ws.Write("25031/01_Baugruppe/25031.iam", "ASM");
        var request = new CheckInBuilder(ws.Root).AddFile(a, CadSystem.Inventor, DocumentKind.Assembly).BuildRequest();
        var file = request.Files[0] with { Structure = [new StructureEntry("C:\\fehlt.ipt", null, 1)] };

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.CheckInAsync(request with { Files = [file] }));

        Assert.Equal(PdmProblemCodes.InvalidRequest, ex.Problem.Code);
    }

    [Theory]
    [InlineData("234.000 mm", 2, 4, "468 mm")]
    [InlineData("234.000 mm", 1, 1, "234 mm")]
    [InlineData("1,5 m", 1, 3, "4.5 m")]
    [InlineData("2", 2, 2, "2")]
    [InlineData("2", 2, 4, null)]
    public void Gesamtmenge_wird_umgerechnet(string total, int occurrences, int quantity, string? expected) =>
        Assert.Equal(expected, StructureService.Scale(total, occurrences, quantity));

    [Fact]
    public void Positionsnummern_werden_natuerlich_sortiert() =>
        Assert.Equal(["1", "2", "10", "10.2"], new[] { "10.2", "10", "2", "1" }.OrderBy(StructureService.NaturalKey, StringComparer.Ordinal));
}
