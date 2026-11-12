using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E10: Ziele und Quellen, freie Verknuepfungen (Datenblatt an Artikel), Ableitung unter den Zielen der Zeichnung.</summary>
public sealed class RelationTests
{
    private const string Alice = "WAGNER\\alice";

    /// <summary>25031.idw -> 25031.iam -> Blech_1000.ipt, dazu ein Datenblatt-PDF im Auftrag.</summary>
    private static async Task<(Guid Drawing, Guid Asm, Guid Part, Guid Pdf)> SetAsync(PdmClient client, TestWorkspace ws)
    {
        var d = ws.Write("25031/06_Zeichnungen/25031.idw", "IDW v1");
        var a = ws.Write("25031/01_Baugruppe/25031.iam", "ASM v1");
        var p = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "PART v1");
        var pdf = ws.Write("25031/05_Informationen/Datenblatt S235.pdf", "%PDF datasheet");
        var r = (await new CheckInBuilder(ws.Root)
            .AddFile(d, CadSystem.Inventor, DocumentKind.Drawing)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(p, CadSystem.Inventor, DocumentKind.Part)
            .AddFile(pdf, CadSystem.None, DocumentKind.Other)
            .AddReference(d, a).AddReference(a, p)
            .AddStructure(a, p, 2)
            .ExecuteAsync(client)).Result.Files;
        Guid Id(string end) => r.Single(f => f.ClientId.EndsWith(end)).DocumentId;
        return (Id(".idw"), Id(".iam"), Id(".ipt"), Id(".pdf"));
    }

    [Fact]
    public async Task Datenblatt_wird_frei_an_einen_Artikel_gehaengt_und_wieder_geloest()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (_, asm, part, pdf) = await SetAsync(client, ws);
        var article = (await client.GetDocumentAsync(part)).Summary.ArticleId!.Value;

        var created = await client.AddRelationAsync(new RelationCreateRequest(null, article, pdf, RelationType.Datasheet, "Werkstoff S235"));

        Assert.True(created.Manual);
        var relations = await client.GetArticleRelationsAsync(article);
        Assert.Equal("Blech_1000.ipt", Assert.Single(relations.Targets, t => t.Type == RelationType.Construction).Document!.FileName);
        var sheet = Assert.Single(relations.Targets, t => t.Type == RelationType.Datasheet);
        Assert.Equal("Datenblatt S235.pdf", sheet.Document!.FileName);
        Assert.Equal("Werkstoff S235", sheet.Note);
        var usage = Assert.Single(relations.Sources);                         // Struktur: steckt in der Baugruppe
        Assert.Equal(RelationType.Structure, usage.Type);
        Assert.Equal(asm, usage.Document!.Id);
        Assert.Equal("Menge 2", usage.Hint);

        var pdfSources = (await client.GetRelationsAsync(pdf)).Sources;
        Assert.Equal(article, Assert.Single(pdfSources).Article!.Id);         // das PDF weiss, an welchem Artikel es haengt

        await client.RemoveRelationAsync(created.Id!.Value);
        Assert.DoesNotContain((await client.GetArticleRelationsAsync(article)).Targets, t => t.Manual);
        var audit = await client.GetAuditAsync(pdf);
        Assert.Contains(audit, e => e.Action == "RelationAdded");
        Assert.Contains(audit, e => e.Action == "RelationRemoved");
    }

    [Fact]
    public async Task Ableitung_erscheint_unter_den_Zielen_der_Zeichnung()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, asm, _, _) = await SetAsync(client, ws);
        await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Pdf]);
        var work = (await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Pdf]))!;
        var bytes = "%PDF drawing"u8.ToArray();
        var hash = FileHash.Sha256(bytes);
        await client.UploadBlobAsync(hash, bytes);
        await client.CompleteJobAsync(work.JobId, new JobResult(hash, bytes.Length, work.TargetFileName, "Inventor Test"));

        var relations = await client.GetRelationsAsync(drawing);

        var derivative = Assert.Single(relations.Targets, t => t.Type == RelationType.Derivative);
        Assert.Equal(DerivativeFormat.Pdf, derivative.Derivative!.Format);
        Assert.Equal("Version 1 (Entwurf)", derivative.Hint);
        var model = Assert.Single(relations.Targets, t => t.Type == RelationType.Drawing);
        Assert.Equal(asm, model.Document!.Id);
        Assert.Equal("Version 1", model.Hint);

        var asmRelations = await client.GetRelationsAsync(asm);
        Assert.Equal(drawing, Assert.Single(asmRelations.Sources, s => s.Type == RelationType.Drawing).Document!.Id);
        Assert.Equal(RelationType.Reference, Assert.Single(asmRelations.Targets).Type);       // Blech
        Assert.Equal("Hauptdokument des Artikels", Assert.Single(asmRelations.Sources, s => s.Type == RelationType.Construction).Hint);
    }

    [Fact]
    public async Task Neuere_Version_wird_als_Hinweis_gezeigt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, asm, _, _) = await SetAsync(client, ws);
        var a = ws.Write("25031/01_Baugruppe/25031.iam", "ASM v2");
        await new CheckInBuilder(ws.Root).AddFile(a, CadSystem.Inventor, DocumentKind.Assembly).ExecuteAsync(client);

        Assert.Equal("Version 1, neuere Version 2 vorhanden", Assert.Single((await client.GetRelationsAsync(drawing)).Targets).Hint);
        Assert.Equal("verwendet Version 1, veraltet (aktuell 2)",
            Assert.Single((await client.GetRelationsAsync(asm)).Sources, s => s.Type == RelationType.Drawing).Hint);
    }

    [Fact]
    public async Task Beziehungen_aus_den_Daten_und_Doppelte_werden_abgelehnt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, _, part, pdf) = await SetAsync(client, ws);

        var fromData = await Assert.ThrowsAsync<PdmClientException>(() =>
            client.AddRelationAsync(new RelationCreateRequest(drawing, null, part, RelationType.Reference)));
        var twoSources = await Assert.ThrowsAsync<PdmClientException>(() =>
            client.AddRelationAsync(new RelationCreateRequest(drawing, Guid.NewGuid(), pdf, RelationType.Datasheet)));
        var self = await Assert.ThrowsAsync<PdmClientException>(() =>
            client.AddRelationAsync(new RelationCreateRequest(pdf, null, pdf, RelationType.Other)));
        await client.AddRelationAsync(new RelationCreateRequest(drawing, null, pdf, RelationType.TestReport));
        var duplicate = await Assert.ThrowsAsync<PdmClientException>(() =>
            client.AddRelationAsync(new RelationCreateRequest(drawing, null, pdf, RelationType.TestReport)));

        Assert.Equal(PdmProblemCodes.InvalidRequest, fromData.Problem.Code);
        Assert.Equal(PdmProblemCodes.InvalidRequest, twoSources.Problem.Code);
        Assert.Equal(PdmProblemCodes.InvalidRequest, self.Problem.Code);
        Assert.Equal(PdmProblemCodes.Duplicate, duplicate.Problem.Code);
        Assert.Contains((await client.GetRelationsAsync(drawing)).Targets, t => t is { Type: RelationType.TestReport, Manual: true });
    }
}
