using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Papierkorb: versehentlich eingecheckte, nie freigegebene Dokumente loeschen, wiederherstellen, endgueltig entfernen.</summary>
public sealed class TrashTests
{
    private const string Alice = "WAGNER\\alice";   // erster Benutzer = Admin
    private const string Bob = "WAGNER\\bob";

    private static CheckInBuilder Assembly(TestWorkspace ws, string part1 = "PART1 v1")
    {
        var a = ws.Write("25031/01_Baugruppe/25031.iam", "ASM v1");
        var p1 = ws.Write("25031/02_Bauteile/Blech_1000.ipt", part1);
        var p2 = ws.Write("25031/02_Bauteile/Blech_1001.ipt", "PART2 v1");
        return new CheckInBuilder(ws.Root)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(p1, CadSystem.Inventor, DocumentKind.Part)
            .AddFile(p2, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(a, p1).AddReference(a, p2)
            .AddStructure(a, p1, 1, itemNumber: "1", quantity: 1)
            .AddStructure(a, p2, 1, itemNumber: "2", quantity: 1);
    }

    private static async Task<(Guid Asm, Guid P1, Guid P2)> CheckInAsync(PdmClient client, TestWorkspace ws, string part1 = "PART1 v1")
    {
        var r = (await Assembly(ws, part1).ExecuteAsync(client)).Result.Files;
        return (r.Single(f => f.ClientId.EndsWith("25031.iam")).DocumentId,
                r.Single(f => f.ClientId.EndsWith("Blech_1000.ipt")).DocumentId,
                r.Single(f => f.ClientId.EndsWith("Blech_1001.ipt")).DocumentId);
    }

    [Fact]
    public async Task Falsch_eingecheckte_Datei_landet_im_Papierkorb_und_kann_neu_eingecheckt_werden()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var file = ws.Write("25031/25031.ipj", "Projektdatei");
        var id = (await new CheckInBuilder(ws.Root).AddFile(file, CadSystem.Inventor, DocumentKind.Other).ExecuteAsync(client))
            .Result.Files.Single().DocumentId;

        Assert.Equal(1, await client.DeleteDocumentsAsync([id]));

        Assert.Empty(await client.SearchAsync("25031.ipj"));
        var trash = Assert.Single(await client.GetTrashAsync());
        Assert.Equal(id, trash.Id);
        Assert.Equal("25031.ipj", trash.FileName);
        Assert.Equal(Alice, trash.DeletedBy);

        // dieselbe Datei kann wieder eingecheckt werden - als neues Dokument
        var again = (await new CheckInBuilder(ws.Root).AddFile(file, CadSystem.Inventor, DocumentKind.Other).ExecuteAsync(client))
            .Result.Files.Single();
        Assert.True(again.Created);
        Assert.NotEqual(id, again.DocumentId);

        // ... dann geht Wiederherstellen nicht mehr, weil sie sonst doppelt waere
        var dup = await Assert.ThrowsAsync<PdmClientException>(() => client.RestoreFromTrashAsync([id]));
        Assert.Equal(PdmProblemCodes.Duplicate, dup.Problem.Code);
    }

    [Fact]
    public async Task Verwendetes_Teil_nur_zusammen_mit_der_Baugruppe_loeschen_und_wiederherstellen()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (asm, p1, p2) = await CheckInAsync(client, ws);
        Assert.Equal(3, (await client.SearchArticlesAsync()).Count);

        var inUse = await Assert.ThrowsAsync<PdmClientException>(() => client.DeleteDocumentsAsync([p1]));
        Assert.Equal(PdmProblemCodes.InUse, inUse.Problem.Code);
        Assert.Contains(inUse.Problem.Details!, d => d.Contains("25031.iam"));

        Assert.Equal(3, await client.DeleteDocumentsAsync([asm, p1, p2]));
        Assert.Empty(await client.SearchAsync("25031"));
        Assert.Empty(await client.SearchArticlesAsync());                 // Artikel gehen mit in den Papierkorb
        Assert.Equal(3, (await client.GetTrashAsync()).Count);

        // Baugruppe allein zurueckholen geht nicht - ihre Teile fehlen noch
        var missing = await Assert.ThrowsAsync<PdmClientException>(() => client.RestoreFromTrashAsync([asm]));
        Assert.Equal(PdmProblemCodes.InUse, missing.Problem.Code);

        // Teile allein schon (sie brauchen nichts)
        Assert.Equal(2, await client.RestoreFromTrashAsync([p1, p2]));
        Assert.Equal(1, await client.RestoreFromTrashAsync([asm]));
        Assert.Empty(await client.GetTrashAsync());
        Assert.Equal(3, (await client.SearchAsync("25031")).Count);
        Assert.Equal(3, (await client.SearchArticlesAsync()).Count);
        Assert.Equal(2, (await client.GetStructureAsync(asm)).Count);

        // und danach normal weiterarbeiten: neue Version einchecken
        await Assembly(ws, part1: "PART1 v2").ExecuteAsync(client);
        Assert.Equal(2, (await client.GetDocumentAsync(p1)).Summary.LatestVersion);
    }

    [Fact]
    public async Task Freigegebenes_bleibt_und_wird_ueber_ungueltig_abgeloest()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (asm, p1, p2) = await CheckInAsync(client, ws);
        await client.ChangeStateAsync(LifecycleAction.Submit, [asm, p1, p2]);
        await client.ChangeStateAsync(LifecycleAction.Release, [asm, p1, p2]);

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.DeleteDocumentsAsync([asm, p1, p2]));
        Assert.Equal(PdmProblemCodes.InvalidTransition, ex.Problem.Code);
        Assert.Equal(3, ex.Problem.Details!.Count);

        // auch nach "Neuer Index" nicht - die Vorversion war freigegeben
        await client.ChangeStateAsync(LifecycleAction.Revise, [p2]);
        await Assert.ThrowsAsync<PdmClientException>(() => client.DeleteDocumentsAsync([p2]));
        Assert.Empty(await client.GetTrashAsync());
    }

    [Fact]
    public async Task Von_anderen_ausgecheckt_kann_nicht_geloescht_werden()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var bob = server.ClientFor(Bob);
        var (asm, p1, p2) = await CheckInAsync(alice, ws);
        await bob.LockAsync(asm);

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => alice.DeleteDocumentsAsync([asm, p1, p2]));
        Assert.Equal(PdmProblemCodes.Locked, ex.Problem.Code);

        // eigene Sperre ist kein Hindernis
        Assert.Equal(3, await bob.DeleteDocumentsAsync([asm, p1, p2]));
    }

    [Fact]
    public async Task Endgueltig_loeschen_nur_als_Admin_und_nur_aus_dem_Papierkorb()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var bob = server.ClientFor(Bob);
        var (asm, p1, p2) = await CheckInAsync(alice, ws);
        await bob.GetMeAsync();                                              // Bob anlegen: Konstrukteur, kein Admin

        var notTrashed = await Assert.ThrowsAsync<PdmClientException>(() => alice.PurgeTrashAsync([asm]));
        Assert.Equal(PdmProblemCodes.NotFound, notTrashed.Problem.Code);

        await bob.DeleteDocumentsAsync([asm, p1, p2]);
        var denied = await Assert.ThrowsAsync<PdmClientException>(() => bob.PurgeTrashAsync([asm, p1, p2]));
        Assert.Equal(PdmProblemCodes.Forbidden, denied.Problem.Code);

        // Teil allein geht nicht - die Baugruppe im Papierkorb verweist noch darauf
        var inUse = await Assert.ThrowsAsync<PdmClientException>(() => alice.PurgeTrashAsync([p1]));
        Assert.Equal(PdmProblemCodes.InUse, inUse.Problem.Code);

        Assert.Equal(3, await alice.PurgeTrashAsync([asm, p1, p2]));
        Assert.Empty(await alice.GetTrashAsync());
        await Assert.ThrowsAsync<PdmClientException>(() => alice.RestoreFromTrashAsync([asm]));

        // derselbe Stand kann danach frisch eingecheckt werden
        var again = await CheckInAsync(alice, ws);
        Assert.Equal(3, (await alice.SearchAsync("25031")).Count);
        Assert.Equal(2, (await alice.GetStructureAsync(again.Asm)).Count);
    }
}
