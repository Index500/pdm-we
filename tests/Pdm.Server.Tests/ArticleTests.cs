using Microsoft.Extensions.DependencyInjection;
using Pdm.Client;
using Pdm.Contracts;
using Pdm.Server.Data;
using Pdm.Server.Services;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E8: Artikelstamm (eigene Nummer, automatisch beim Einchecken, folgt dem Hauptdokument).</summary>
public sealed class ArticleTests
{
    private const string Alice = "WAGNER\\alice";

    private static CheckInBuilder Set(TestWorkspace ws, string partNumber = "Blech_1000", string asm = "ASM v1")
    {
        var d = ws.Write("25031/06_Zeichnungen/25031.idw", "IDW v1");
        var a = ws.Write("25031/01_Baugruppe/25031.iam", asm);
        var p = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "PART " + partNumber);
        return new CheckInBuilder(ws.Root)
            .AddFile(d, CadSystem.Inventor, DocumentKind.Drawing)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly, new Dictionary<string, string> { ["Part Number"] = "25031", ["BENENNUNG3"] = "Diagonale Abstützung" })
            .AddFile(p, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = partNumber, ["Description"] = "Blech 300x350x6" })
            .AddReference(d, a)
            .AddReference(a, p);
    }

    [Fact]
    public async Task Einchecken_legt_je_Modell_einen_Artikel_an()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);

        await Set(ws).ExecuteAsync(client);

        var articles = await client.SearchArticlesAsync();
        Assert.Equal(2, articles.Count);                                   // Baugruppe und Blech, keine Zeichnung
        var asm = articles.Single(a => a.Kind == ArticleKind.Assembly);
        var part = articles.Single(a => a.Kind == ArticleKind.Part);
        Assert.Matches("^A\\d{6}$", asm.Number);
        Assert.Equal("Diagonale Abstützung", asm.Name);
        Assert.Equal("Blech 300x350x6", part.Name);
        Assert.Equal("Blech_1000", part.PartNumber);
        Assert.Equal("Blech_1000.ipt", part.MainDocument!.FileName);
        Assert.Equal(part.Number, part.MainDocument.ArticleNumber);

        var docs = await client.SearchAsync("25031");
        Assert.Null(docs.Single(d => d.Kind == DocumentKind.Drawing).ArticleNumber);
        Assert.Equal(asm.Number, docs.Single(d => d.Kind == DocumentKind.Assembly).ArticleNumber);
        Assert.Single(await client.SearchAsync(part.Number));              // Suche findet auch die Artikelnummer
    }

    [Fact]
    public async Task Artikel_zeigt_Dokumente_und_Zeichnung_des_Hauptdokuments()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await Set(ws).ExecuteAsync(client);
        var asm = (await client.SearchArticlesAsync("Diagonale")).Single();

        var detail = await client.GetArticleAsync(asm.Id);

        Assert.Equal("25031.iam", Assert.Single(detail.Documents).FileName);
        Assert.Equal("25031.idw", Assert.Single(detail.Drawings).FileName);
    }

    [Fact]
    public async Task Neue_Version_uebernimmt_Sachnummer_aber_nicht_die_gepflegte_Benennung()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await Set(ws).ExecuteAsync(client);
        var part = (await client.SearchArticlesAsync("Blech")).Single();
        await client.UpdateArticleAsync(part.Id, new ArticleSaveRequest("Halteblech", ArticleKind.Part));

        await Set(ws, partNumber: "BL-1000").ExecuteAsync(client);

        var after = (await client.SearchArticlesAsync("Halteblech")).Single();
        Assert.Equal(part.Number, after.Number);                           // derselbe Artikel, keine neue Nummer
        Assert.Equal("BL-1000", after.PartNumber);
        Assert.Equal("Halteblech", after.Name);
        Assert.Equal(2, (await client.SearchArticlesAsync()).Count);
    }

    [Fact]
    public async Task Status_und_Index_folgen_dem_Hauptdokument()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var ids = (await Set(ws).ExecuteAsync(client)).Result.Files.Select(f => f.DocumentId).ToList();

        await client.ChangeStateAsync(LifecycleAction.Submit, ids);
        await client.ChangeStateAsync(LifecycleAction.Release, ids);

        var articles = await client.SearchArticlesAsync();
        Assert.All(articles, a => { Assert.Equal(LifecycleState.Released, a.State); Assert.Equal("001", a.Revision); });
        var locked = await Assert.ThrowsAsync<PdmClientException>(() =>
            client.UpdateArticleAsync(articles[0].Id, new ArticleSaveRequest("Neu", ArticleKind.Part)));
        Assert.Equal(PdmProblemCodes.NotEditable, locked.Problem.Code);

        await client.ChangeStateAsync(LifecycleAction.Revise, [articles[0].MainDocument!.Id]);
        Assert.Equal(LifecycleState.InWork, (await client.GetArticleAsync(articles[0].Id)).Article.State);
    }

    [Fact]
    public async Task Bestand_ohne_Artikel_wird_beim_Start_nachgezogen()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await Set(ws).ExecuteAsync(client);

        // Zustand wie vor E8: Artikel entfernen
        using (var scope = server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PdmDbContext>();
            foreach (var d in db.Documents) d.ArticleId = null;
            db.Articles.RemoveRange(db.Articles);
            await db.SaveChangesAsync();
            Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<ArticleService>().BackfillAsync(CancellationToken.None));
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<ArticleService>().BackfillAsync(CancellationToken.None));
        }

        var articles = await client.SearchArticlesAsync();
        Assert.Equal(2, articles.Count);
        Assert.Contains(articles, a => a.PartNumber == "Blech_1000");
    }

    /// <summary>0.60.0: Bauteilnummern EN-10001 … kommen aus einem eigenen Nummernkreis und gehoeren zu genau einem Artikel.</summary>
    [Fact]
    public async Task Bauteilnummer_aus_dem_EN_Kreis_gibt_es_nur_einmal()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);

        Assert.Equal("EN-10001", await client.NextNumberAsync(PartNumbers.Key));
        Assert.Equal("EN-10002", await client.NextNumberAsync(PartNumbers.Key));

        var part = ws.Write("25031/02_Bauteile/EN-10001.ipt", "PART v1");
        await new CheckInBuilder(ws.Root)
            .AddFile(part, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "EN-10001", ["Description"] = "Konsole links" })
            .ExecuteAsync(client);
        Assert.Equal("EN-10001", (await client.SearchArticlesAsync("Konsole")).Single().PartNumber);

        // dieselbe Nummer in einer zweiten Datei (von Hand kopiert): abgelehnt, sonst gaebe es sie zweimal
        var copy = ws.Write("25031/02_Bauteile/EN-10001_Kopie.ipt", "PART kopiert");
        var ex = await Assert.ThrowsAsync<PdmClientException>(() => new CheckInBuilder(ws.Root)
            .AddFile(copy, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "EN-10001" })
            .ExecuteAsync(client));
        Assert.Contains("EN-10001", ex.Problem.Message);
        Assert.Single(await client.SearchArticlesAsync());

        // eine neue Version derselben Datei behaelt ihre Nummer
        ws.Write("25031/02_Bauteile/EN-10001.ipt", "PART v2");
        await new CheckInBuilder(ws.Root)
            .AddFile(part, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "EN-10001", ["Description"] = "Konsole links" })
            .ExecuteAsync(client);
        Assert.Equal("EN-10001", (await client.SearchArticlesAsync("Konsole")).Single().PartNumber);
    }

    /// <summary>
    /// 0.63.0: Steckt ein Bauteil mit EN-Nummer in einer Baugruppe aus einem anderen Arbeitsbereich, meldet der Check-in
    /// es als Bibliotheksteil - seine Datei wird dort ja nicht mitgeschickt. Ein Bibliotheksteil ist es trotzdem nicht:
    /// Die Position haengt am Artikel, dem die Nummer gehoert, und das Bauteil selbst bleibt einscheckbar.
    /// </summary>
    [Fact]
    public async Task Bauteil_aus_einem_anderen_Arbeitsbereich_bleibt_bei_seinem_Artikel()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);

        var part = ws.Write("25031/02_Bauteile/EN-10001.ipt", "PART v1");
        await new CheckInBuilder(ws.Root)
            .AddFile(part, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "EN-10001", ["Description"] = "Knotenblech" })
            .ExecuteAsync(client);
        var own = (await client.SearchArticlesAsync("Knotenblech")).Single();

        var asm = ws.Write("25032/01_Baugruppe/Kran.iam", "ASM v1");
        var result = (await new CheckInBuilder(ws.Root)
            .AddFile(asm, CadSystem.Inventor, DocumentKind.Assembly, new Dictionary<string, string> { ["Part Number"] = "25032" })
            .AddLibraryPart(asm, new LibraryPart("EN-10001", ArticleKind.Other, "Knotenblech", null, "EN-10001"), 1, itemNumber: "9", quantity: 1)
            .ExecuteAsync(client)).Result;

        var tree = await client.GetStructureAsync(result.Files.Single(f => f.ClientId == asm).DocumentId);
        Assert.Equal(own.Number, tree.Single().Article!.Number);           // kein Platzhalter mit derselben Nummer
        Assert.Equal(2, (await client.SearchArticlesAsync()).Count);       // nur Bauteil und Baugruppe

        ws.Write("25031/02_Bauteile/EN-10001.ipt", "PART v2");
        await new CheckInBuilder(ws.Root)
            .AddFile(part, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "EN-10001", ["Description"] = "Knotenblech" })
            .ExecuteAsync(client);
        Assert.Equal("EN-10001", (await client.SearchArticlesAsync("Knotenblech")).Single().PartNumber);
    }

    /// <summary>
    /// 0.64.0: Die Benennung gibt es nur einmal. Dokumentfeld und Artikel sind zwei Ansichten desselben Werts und ziehen
    /// einander nach - vorher fror die Benennung am Artikel beim Anlegen ein und lief auseinander.
    /// </summary>
    [Fact]
    public async Task Benennung_am_Feld_und_am_Artikel_bleiben_gleich()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await Set(ws).ExecuteAsync(client);
        var article = (await client.SearchArticlesAsync("Blech")).Single();
        var doc = article.MainDocument!;
        Assert.Equal("Blech 300x350x6", article.Name);

        // Feld geaendert: der Artikel folgt
        await client.SetFieldsAsync(doc.Id, new Dictionary<string, string?> { ["benennung"] = "Blech 300x350x8" });
        Assert.Equal("Blech 300x350x8", (await client.GetArticleAsync(article.Id)).Article.Name);

        // Artikel geaendert: das Feld folgt
        await client.UpdateArticleAsync(article.Id, new ArticleSaveRequest("Konsole rechts", ArticleKind.Part));
        var fields = await client.GetFieldsAsync(doc.Id);
        Assert.Equal("Konsole rechts", fields.Single(f => f.Key == "benennung").Value);

        // die Zeichnung des Projekts hat keinen Artikel - ihr Feld bleibt ihr eigenes
        var drawing = (await client.SearchAsync("25031.idw")).Single(d => d.FileName == "25031.idw");
        await client.SetFieldsAsync(drawing.Id, new Dictionary<string, string?> { ["benennung"] = "Übersicht" });
        Assert.Equal("Konsole rechts", (await client.GetArticleAsync(article.Id)).Article.Name);
    }

    /// <summary>
    /// 0.63.0: Bestand aus der Zeit davor - ein Bibliotheksartikel hat eine EN-Nummer an sich gezogen. Der naechste
    /// Check-in des Bauteils haengt seine Positionen um und raeumt ihn weg, statt das Einchecken abzulehnen.
    /// </summary>
    [Fact]
    public async Task Platzhalter_mit_fremder_Bauteilnummer_wird_beim_Einchecken_aufgeraeumt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);

        var part = ws.Write("25031/02_Bauteile/EN-10001.ipt", "PART v1");
        var asm = ws.Write("25032/01_Baugruppe/Kran.iam", "ASM v1");
        await new CheckInBuilder(ws.Root)
            .AddFile(part, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "EN-10001", ["Description"] = "Knotenblech" })
            .ExecuteAsync(client);
        var asmId = (await new CheckInBuilder(ws.Root)
            .AddFile(asm, CadSystem.Inventor, DocumentKind.Assembly, new Dictionary<string, string> { ["Part Number"] = "25032" })
            .ExecuteAsync(client)).Result.Files.Single().DocumentId;

        Guid strayId;
        using (var scope = server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PdmDbContext>();
            var stray = new Article
            {
                Id = Guid.NewGuid(), Number = "A009999", Kind = ArticleKind.Other, Name = "Knotenblech",
                PartNumber = "EN-10001", LibraryKey = "EN-10001", State = LifecycleState.Released, Revision = "-",
                CreatedAtUtc = DateTime.UtcNow, CreatedBy = Alice,
            };
            db.Articles.Add(stray);
            var version = db.DocumentVersions.Where(v => v.DocumentId == asmId).OrderByDescending(v => v.VersionNumber).First();
            db.StructureItems.Add(new StructureItem
            {
                Id = Guid.NewGuid(), ParentVersionId = version.Id, Sort = 0, ChildArticleId = stray.Id,
                Occurrences = 1, BomStructure = BomStructure.Purchased, ItemNumber = "9", Quantity = 1,
            });
            await db.SaveChangesAsync();
            strayId = stray.Id;
        }
        Assert.Equal(3, (await client.SearchArticlesAsync()).Count);

        ws.Write("25031/02_Bauteile/EN-10001.ipt", "PART v2");
        await new CheckInBuilder(ws.Root)
            .AddFile(part, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "EN-10001", ["Description"] = "Knotenblech" })
            .ExecuteAsync(client);

        var articles = await client.SearchArticlesAsync();
        Assert.Equal(2, articles.Count);
        Assert.DoesNotContain(articles, a => a.Id == strayId);
        var own = articles.Single(a => a.PartNumber == "EN-10001");
        Assert.Equal(own.Number, (await client.GetStructureAsync(asmId)).Single().Article!.Number);
    }

    /// <summary>
    /// 0.69.0: Dieselbe Datei mit EN-Nummer liegt an zwei Stellen auf der Platte (Kopie in einem anderen
    /// Auftragsordner). Der Check-in macht daraus kein zweites Dokument, sondern verweist auf das bekannte - sonst
    /// gäbe es die Bauteilnummer zweimal, und der ganze Check-in würde abgelehnt.
    /// </summary>
    [Fact]
    public async Task Dieselbe_EN_Datei_an_zweiter_Stelle_wird_nicht_zum_zweiten_Dokument()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);

        var original = ws.Write("25031/02_Bauteile/EN-10001.ipt", "PART v1");
        await new CheckInBuilder(ws.Root)
            .AddFile(original, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "EN-10001", ["Description"] = "Knotenblech" })
            .ExecuteAsync(client);
        var known = (await client.SearchAsync("EN-10001.ipt")).Single();

        // Kopie derselben Datei in einem anderen Auftragsordner, dazu eine Baugruppe, die sie verwendet
        var copy = ws.Write("25032/EN-10001.ipt", "PART v1");
        var asm = ws.Write("25032/Kran.iam", "ASM v1");
        var result = (await new CheckInBuilder(ws.Root)
            .AddFile(asm, CadSystem.Inventor, DocumentKind.Assembly, new Dictionary<string, string> { ["Part Number"] = "25032" })
            .AddFile(copy, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "EN-10001" })
            .AddReference(asm, copy)
            .ExecuteAsync(client)).Result;

        // kein zweites Dokument, kein zweiter Artikel - und die Baugruppe verweist auf das bekannte Dokument
        Assert.Equal(known.Id, result.Files.Single(f => f.ClientId == copy).DocumentId);
        Assert.False(result.Files.Single(f => f.ClientId == copy).Created);
        Assert.Single(await client.SearchAsync("EN-10001.ipt"));
        Assert.Equal(2, (await client.SearchArticlesAsync()).Count);              // Bauteil und Baugruppe
        Assert.Contains(result.Notes!, n => n.Contains("EN-10001.ipt") && n.Contains(known.Number));
    }

    /// <summary>Auch von Hand laesst sich eine vergebene Bauteilnummer nicht ein zweites Mal eintragen.</summary>
    [Fact]
    public async Task Bauteilnummer_von_Hand_nicht_doppelt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);

        var first = ws.Write("25031/02_Bauteile/EN-10001.ipt", "PART v1");
        var second = ws.Write("25031/02_Bauteile/EN-10002.ipt", "PART2 v1");
        await new CheckInBuilder(ws.Root)
            .AddFile(first, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "EN-10001" })
            .AddFile(second, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "EN-10002" })
            .ExecuteAsync(client);
        var doc = (await client.SearchAsync("EN-10002")).Single(d => d.FileName == "EN-10002.ipt");

        var ex = await Assert.ThrowsAsync<PdmClientException>(
            () => client.SetFieldsAsync(doc.Id, new Dictionary<string, string?> { ["sachnummer"] = "EN-10001" }));

        Assert.Equal(PdmProblemCodes.InvalidRequest, ex.Problem.Code);
        Assert.Contains(ex.Problem.Details!, d => d.Contains("EN-10001"));

        // die eigene Nummer bleibt erlaubt
        await client.SetFieldsAsync(doc.Id, new Dictionary<string, string?> { ["sachnummer"] = "EN-10002" });
    }

    [Fact]
    public async Task Leere_Benennung_wird_abgelehnt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await Set(ws).ExecuteAsync(client);
        var part = (await client.SearchArticlesAsync("Blech")).Single();

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.UpdateArticleAsync(part.Id, new ArticleSaveRequest(" ", ArticleKind.Part)));

        Assert.Equal(PdmProblemCodes.InvalidRequest, ex.Problem.Code);
    }
}
