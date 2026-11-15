using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Erweiterte Suche: Index, Kunde, Bearbeiter, CAD-System, Aenderungsdatum, Feldbedingungen, gespeichert in Ansichten.</summary>
public sealed class SearchTests
{
    private const string Alice = "WAGNER\\alice";
    private const string Bob = "WAGNER\\bob";

    private sealed record Data(Guid Blech, Guid Winkel, Guid Asm, Guid Szene);

    private static async Task<Data> SetUpAsync(PdmClient alice, PdmClient bob, TestWorkspace ws)
    {
        await alice.CreateProjectAsync(new ProjectSaveRequest("25031", "Werkstatt", "Autohaus Günster"));
        await alice.CreateProjectAsync(new ProjectSaveRequest("26012", "Neubau", "Bäckerei Krume"));
        var blech = ws.Write("25031 - Werkstatt/02_Bauteile/Blech.ipt", "B");
        var winkel = ws.Write("25031 - Werkstatt/02_Bauteile/Winkel.ipt", "W");
        var asm = ws.Write("26012 - Neubau/01_Baugruppe/26012.iam", "A");
        var szene = ws.Write("26012 - Neubau/26012_01.sza", "S");
        var r1 = (await new CheckInBuilder(ws.Root)
            .AddFile(blech, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string>
                { [PdmPropertyNames.SubType] = "SheetMetal", ["WERKSTOFF"] = "S235JR", ["Part Number"] = "BL-100" })
            .AddFile(winkel, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "WI-200" })
            .ExecuteAsync(alice)).Result.Files;
        var r2 = (await new CheckInBuilder(ws.Root)
            .AddFile(asm, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(szene, CadSystem.HiCad, DocumentKind.Scene)
            .ExecuteAsync(bob)).Result.Files;
        Guid Id(IReadOnlyList<CheckInResultFile> r, string name) => r.Single(f => f.ClientId.EndsWith(name)).DocumentId;
        return new Data(Id(r1, "Blech.ipt"), Id(r1, "Winkel.ipt"), Id(r2, "26012.iam"), Id(r2, "26012_01.sza"));
    }

    private static async Task<HashSet<Guid>> Find(PdmClient client, SearchCriteria criteria, string? query = null) =>
        (await client.SearchAsync(new DocumentFilter(query, Advanced: criteria))).Select(d => d.Id).ToHashSet();

    [Fact]
    public async Task Suche_nach_Kunde_Bearbeiter_CAD_System_und_Index()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var bob = server.ClientFor(Bob);
        var d = await SetUpAsync(alice, bob, ws);

        Assert.Equal([d.Blech, d.Winkel], await Find(alice, new SearchCriteria(Customer: "günster")));
        Assert.Equal([d.Asm, d.Szene], await Find(alice, new SearchCriteria(User: "BOB")));
        Assert.Equal([d.Szene], await Find(alice, new SearchCriteria(CadSystem: CadSystem.HiCad)));
        Assert.Equal([d.Asm], await Find(alice, new SearchCriteria(User: "bob", CadSystem: CadSystem.Inventor)));

        await alice.ChangeStateAsync(LifecycleAction.Submit, [d.Winkel]);
        await alice.ChangeStateAsync(LifecycleAction.Release, [d.Winkel]);
        Assert.Equal([d.Winkel], await Find(alice, new SearchCriteria(Revision: "001")));
        Assert.Equal([d.Winkel], await Find(alice, new SearchCriteria(User: "alice", Revision: "001")));   // freigegeben von

        // Bob checkt Alices Blech aus -> Bearbeiter Bob findet es auch
        await bob.LockAsync(d.Blech);
        Assert.Contains(d.Blech, await Find(alice, new SearchCriteria(User: "bob")));
    }

    [Fact]
    public async Task Feldbedingungen_auf_PDM_Werte_und_Dateiwerte()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var d = await SetUpAsync(alice, server.ClientFor(Bob), ws);
        await alice.SetFieldsAsync(d.Winkel, new Dictionary<string, string?> { ["benennung"] = "Winkel links 90°" });

        // von Hand im PDM gepflegt
        Assert.Equal([d.Winkel], await Find(alice, new SearchCriteria(Conditions: [new FieldCondition("benennung", FieldOp.Contains, "LINKS")])));
        // aus der Datei (Sachnummer = Part Number) und Klassenfeld (Blechteil: Material)
        Assert.Equal([d.Blech], await Find(alice, new SearchCriteria(Conditions: [new FieldCondition("sachnummer", FieldOp.StartsWith, "bl-")])));
        Assert.Equal([d.Blech], await Find(alice, new SearchCriteria(Conditions: [new FieldCondition("blech.material", FieldOp.Equals, "s235jr")])));
        // aus dem Projekt, kombiniert mit Suchtext
        Assert.Equal([d.Asm], await Find(alice, new SearchCriteria(Conditions: [new FieldCondition("kunde", FieldOp.Contains, "Krume")]), "iam"));
        // leer / nicht leer
        Assert.DoesNotContain(d.Winkel, await Find(alice, new SearchCriteria(Conditions: [new FieldCondition("benennung", FieldOp.Empty)])));
        Assert.Equal([d.Winkel], await Find(alice, new SearchCriteria(Conditions: [new FieldCondition("benennung", FieldOp.NotEmpty)])));
        // mehrere Bedingungen = alle muessen passen
        Assert.Empty(await Find(alice, new SearchCriteria(Conditions:
            [new FieldCondition("sachnummer", FieldOp.StartsWith, "BL"), new FieldCondition("benennung", FieldOp.NotEmpty)])));

        var unknown = await Assert.ThrowsAsync<PdmClientException>(() =>
            alice.SearchAsync(new DocumentFilter(Advanced: new SearchCriteria(Conditions: [new FieldCondition("gibtsnicht", FieldOp.NotEmpty)]))));
        Assert.Contains("gibtsnicht", unknown.Problem.Message);

        var values = await alice.GetFieldValuesAsync([d.Blech, d.Winkel]);
        Assert.Equal("BL-100", values.Single(v => v.DocumentId == d.Blech).Values["sachnummer"]);
        Assert.Equal("Autohaus Günster", values.Single(v => v.DocumentId == d.Winkel).Values["kunde"]);
    }

    [Fact]
    public async Task Aenderungsdatum_und_Ansicht_mit_erweiterten_Kriterien()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var d = await SetUpAsync(alice, server.ClientFor(Bob), ws);

        var now = DateTime.UtcNow;
        Assert.Equal(4, (await Find(alice, new SearchCriteria(ChangedFrom: now.AddHours(-1)))).Count);
        Assert.Empty(await Find(alice, new SearchCriteria(ChangedTo: now.AddHours(-1))));
        Assert.Equal(4, (await Find(alice, new SearchCriteria(ChangedWithinDays: 7))).Count);

        var criteria = new SearchCriteria(Customer: "Günster", ChangedWithinDays: 30, Conditions: [new FieldCondition("sachnummer", FieldOp.StartsWith, "WI")]);
        var saved = await alice.SaveViewAsync(new ViewSaveRequest(null, "Winkel Günster", false, null, null, DocumentKind.Part, null, null, false, null, criteria));
        var view = (await alice.GetViewsAsync()).Single(v => v.Id == saved.Id);
        Assert.NotNull(view.Advanced);
        Assert.Equal("Günster", view.Advanced!.Customer);
        Assert.Equal(30, view.Advanced.ChangedWithinDays);
        Assert.Equal(FieldOp.StartsWith, Assert.Single(view.Advanced.Conditions!).Op);
        Assert.Equal([d.Winkel], await Find(alice, view.Advanced));

        // leere Kriterien werden nicht gespeichert
        var plain = await alice.SaveViewAsync(new ViewSaveRequest(null, "ohne", false, "x", null, null, null, null, false, null, new SearchCriteria()));
        Assert.Null(plain.Advanced);
    }
}
