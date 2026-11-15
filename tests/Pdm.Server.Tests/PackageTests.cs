using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Freigabepakete: Vorschlag mit fehlenden Teilen/Zeichnungen, zusammen zur Pruefung, zusammen freigeben oder zurueckweisen.</summary>
public sealed class PackageTests
{
    private const string Alice = "WAGNER\\alice";   // erster Benutzer = Admin
    private const string Bob = "WAGNER\\bob";

    private sealed record Set(Guid Drawing, Guid Asm, Guid Part1, Guid Part2);

    /// <summary>25031.idw -> 25031.iam -> Blech_1000.ipt, Blech_1001.ipt</summary>
    private static async Task<Set> CheckInAsync(PdmClient client, TestWorkspace ws)
    {
        var d = ws.Write("25031/06_Zeichnungen/25031.idw", "IDW");
        var a = ws.Write("25031/01_Baugruppe/25031.iam", "ASM");
        var p1 = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "P1");
        var p2 = ws.Write("25031/02_Bauteile/Blech_1001.ipt", "P2");
        var r = (await new CheckInBuilder(ws.Root)
            .AddFile(d, CadSystem.Inventor, DocumentKind.Drawing)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(p1, CadSystem.Inventor, DocumentKind.Part)
            .AddFile(p2, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(d, a).AddReference(a, p1).AddReference(a, p2)
            .ExecuteAsync(client)).Result.Files;
        Guid Id(string name) => r.Single(f => f.ClientId.EndsWith(name)).DocumentId;
        return new Set(Id("25031.idw"), Id("25031.iam"), Id("Blech_1000.ipt"), Id("Blech_1001.ipt"));
    }

    [Fact]
    public async Task Vorschlag_ergaenzt_Teile_und_Zeichnung()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var s = await CheckInAsync(alice, ws);

        var plan = await alice.GetPackagePlanAsync([s.Asm]);

        Assert.Empty(plan.Problems);
        Assert.Equal(4, plan.Candidates.Count);
        var asm = plan.Candidates[0];
        Assert.True(asm.Requested);
        Assert.Equal(s.Asm, asm.Document.Id);
        Assert.Equal("Teil von 25031.iam", plan.Candidates.Single(c => c.Document.Id == s.Part1).Reason);
        Assert.StartsWith("Zeichnung zu ", plan.Candidates.Single(c => c.Document.Id == s.Drawing).Reason);
        Assert.All(plan.Candidates, c => Assert.Null(c.Problem));

        // schon freigegebene Teile kommen nicht dazu
        await alice.ChangeStateAsync(LifecycleAction.Submit, [s.Part2]);
        await alice.ChangeStateAsync(LifecycleAction.Release, [s.Part2]);
        Assert.DoesNotContain((await alice.GetPackagePlanAsync([s.Asm])).Candidates, c => c.Document.Id == s.Part2);
    }

    [Fact]
    public async Task Paket_geht_zusammen_zur_Pruefung_und_wird_zusammen_freigegeben()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var bob = server.ClientFor(Bob);
        var s = await CheckInAsync(alice, ws);
        await bob.GetMeAsync();                                         // Bob gibt es als Pruefer

        // ohne Teile und Zeichnung: abgelehnt, mit Liste
        var incomplete = await Assert.ThrowsAsync<PdmClientException>(() => alice.CreatePackageAsync(new PackageCreateRequest("Gestell", [s.Asm])));
        Assert.Equal(3, incomplete.Problem.Details!.Count);

        var package = await alice.CreatePackageAsync(new PackageCreateRequest("Gestell 25031", [s.Asm, s.Part1, s.Part2, s.Drawing],
            ChangeNote: "Erstausgabe", AssignTo: "wagner\\BOB"));
        Assert.Equal("P000001", package.Number);
        Assert.Equal(PackageStatus.InReview, package.Status);
        Assert.Equal(Bob, package.AssignedTo);
        Assert.Equal(4, package.Documents.Count);
        Assert.All(package.Documents, d => Assert.Equal(LifecycleState.InReview, d.State));
        var task = Assert.Single(await bob.GetTasksAsync());
        Assert.StartsWith("Prüfen: Paket P000001 – Gestell 25031", task.Title);
        Assert.Equal("Erstausgabe", (await alice.GetDocumentAsync(s.Asm)).Versions[0].ChangeNote);

        // im offenen Paket: kein zweites Paket damit
        var plan = await alice.GetPackagePlanAsync([s.Part1]);
        Assert.Contains("P000001", plan.Candidates.Single().Problem);

        var released = await bob.ReleasePackageAsync(package.Id, "passt");
        Assert.Equal(PackageStatus.Released, released.Status);
        Assert.Equal(Bob, released.ClosedBy);
        Assert.All(released.Documents, d => Assert.Equal("001", d.Revision));
        Assert.Empty(await bob.GetTasksAsync());                       // Pruefaufgabe erledigt
        Assert.Empty(await alice.GetPackagesAsync());                  // keine offenen mehr
        Assert.Single(await alice.GetPackagesAsync(includeClosed: true));

        var again = await Assert.ThrowsAsync<PdmClientException>(() => bob.RejectPackageAsync(package.Id));
        Assert.Contains("abgeschlossen", again.Problem.Message);
    }

    [Fact]
    public async Task Zurueckweisen_Zurueckziehen_und_Hindernisse()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var bob = server.ClientFor(Bob);
        var s = await CheckInAsync(alice, ws);
        IReadOnlyList<Guid> all = [s.Asm, s.Part1, s.Part2, s.Drawing];

        var p1 = await alice.CreatePackageAsync(new PackageCreateRequest("erster Versuch", all));
        var rejected = await bob.RejectPackageAsync(p1.Id, "Bohrung fehlt");
        Assert.Equal(PackageStatus.Rejected, rejected.Status);
        Assert.Equal("Bohrung fehlt", rejected.Comment);
        Assert.All(rejected.Documents, d => Assert.Equal(LifecycleState.InWork, d.State));

        // zurueckziehen darf nur, wer angelegt hat (bzw. Admin)
        var p2 = await bob.CreatePackageAsync(new PackageCreateRequest("zweiter Versuch", all));
        var foreign = await server.ClientFor("WAGNER\\carol").WithdrawPackageAsync(p2.Id).ContinueWith(t => t.Exception?.InnerException);
        Assert.IsType<PdmClientException>(foreign);
        Assert.Equal(PackageStatus.Withdrawn, (await bob.WithdrawPackageAsync(p2.Id)).Status);

        // einzeln bearbeitet -> Paket laesst sich nicht mehr als Ganzes freigeben
        var p3 = await alice.CreatePackageAsync(new PackageCreateRequest("dritter Versuch", all));
        await bob.ChangeStateAsync(LifecycleAction.Reject, [s.Part1], "einzeln");
        var broken = await Assert.ThrowsAsync<PdmClientException>(() => bob.ReleasePackageAsync(p3.Id));
        Assert.Contains("nicht mehr alle", broken.Problem.Message);
        Assert.Equal(LifecycleState.InReview, (await alice.GetDocumentAsync(s.Asm)).Summary.State);   // nichts halb freigegeben
        await bob.RejectPackageAsync(p3.Id).ContinueWith(_ => { });

        // Hindernisse: ausgecheckt, veraltete Referenz
        await alice.ChangeStateAsync(LifecycleAction.Reject, [s.Asm, s.Part2, s.Drawing]).ContinueWith(_ => { });
        await bob.LockAsync(s.Part2);
        ws.Write("25031/02_Bauteile/Blech_1000.ipt", "P1 v2");
        await new CheckInBuilder(ws.Root).AddFile(Path.Combine(ws.Root, "25031", "02_Bauteile", "Blech_1000.ipt"), CadSystem.Inventor, DocumentKind.Part).ExecuteAsync(alice);
        var plan = await alice.GetPackagePlanAsync([s.Asm]);
        Assert.Contains(plan.Problems, p => p.Contains("Blech_1001.ipt") && p.Contains("ausgecheckt"));
        Assert.Contains(plan.Problems, p => p.Contains("Blech_1000.ipt Version 1, aktuell ist Version 2"));
        await Assert.ThrowsAsync<PdmClientException>(() => alice.CreatePackageAsync(new PackageCreateRequest("vierter", all)));
    }
}
