using Pdm.Client;
using Pdm.Contracts;
using Pdm.Server.Services;

namespace Pdm.Server.Tests;

/// <summary>Freigabe- und Aenderungswesen (Konzept §5.3/§5.4) Ende-zu-Ende.</summary>
public sealed class LifecycleTests
{
    private const string Alice = "WAGNER\\alice";
    private const string Bob = "WAGNER\\bob";

    private static CheckInBuilder Assembly(TestWorkspace ws, string part1 = "PART1 v1", string asm = "ASM v1")
    {
        var a = ws.Write("25031/01_Baugruppe/25031.iam", asm);
        var p1 = ws.Write("25031/02_Bauteile/Blech_1000.ipt", part1);
        var p2 = ws.Write("25031/02_Bauteile/Blech_1001.ipt", "PART2 v1");
        return new CheckInBuilder(ws.Root)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(p1, CadSystem.Inventor, DocumentKind.Part)
            .AddFile(p2, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(a, p1)
            .AddReference(a, p2);
    }

    private static async Task<(Guid Asm, Guid P1, Guid P2)> CheckInAsync(PdmClient client, TestWorkspace ws)
    {
        var r = (await Assembly(ws).ExecuteAsync(client)).Result.Files;
        return (r.Single(f => f.ClientId.EndsWith("25031.iam")).DocumentId,
                r.Single(f => f.ClientId.EndsWith("Blech_1000.ipt")).DocumentId,
                r.Single(f => f.ClientId.EndsWith("Blech_1001.ipt")).DocumentId);
    }

    [Theory]
    [InlineData("-", "001")]
    [InlineData("001", "002")]
    [InlineData("009", "010")]
    [InlineData("099", "100")]
    [InlineData("999", "1000")]
    [InlineData("A", "001")]        // Altbestand mit Buchstaben: numerische Zaehlung beginnt neu
    public void Index_numerisch_wird_korrekt_hochgezaehlt(string current, string expected) =>
        Assert.Equal(expected, LifecycleService.NextRevision(current));

    [Theory]
    [InlineData("-", "A")]
    [InlineData("A", "B")]
    [InlineData("Y", "Z")]
    [InlineData("Z", "AA")]
    [InlineData("AZ", "BA")]
    [InlineData("ZZ", "AAA")]
    public void Index_mit_Buchstaben_wird_korrekt_hochgezaehlt(string current, string expected) =>
        Assert.Equal(expected, LifecycleService.NextRevision(current, RevisionScheme.Alpha));

    [Fact]
    public async Task Index_Schema_ist_konfigurierbar()
    {
        using var server = new PdmTestServer(new Dictionary<string, string> { ["Pdm:Lifecycle:RevisionScheme"] = "Alpha" });
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (_, p1, _) = await CheckInAsync(client, ws);
        await client.ChangeStateAsync(LifecycleAction.Submit, [p1]);

        Assert.Equal("A", (await client.ChangeStateAsync(LifecycleAction.Release, [p1])).Single().Revision);
    }

    [Fact]
    public async Task Baugruppe_mit_Teilen_pruefen_und_freigeben_vergibt_Index_001()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (asm, p1, p2) = await CheckInAsync(client, ws);

        var inReview = await client.ChangeStateAsync(LifecycleAction.Submit, [asm, p1, p2]);
        Assert.All(inReview, d => Assert.Equal(LifecycleState.InReview, d.State));

        var released = await client.ChangeStateAsync(LifecycleAction.Release, [asm, p1, p2], "Erstfreigabe");
        Assert.All(released, d => { Assert.Equal(LifecycleState.Released, d.State); Assert.Equal("001", d.Revision); });

        var detail = await client.GetDocumentAsync(asm);
        Assert.Equal("001", detail.Versions.Single().ReleasedRevision);
        var audit = await client.GetAuditAsync(asm);
        Assert.Contains(audit, a => a.Action == "Release" && a.Details!.Contains("Index 001") && a.Details.Contains("Erstfreigabe"));
    }

    [Fact]
    public async Task Baugruppe_ohne_freigegebene_Teile_wird_nicht_freigegeben()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (asm, _, _) = await CheckInAsync(client, ws);
        await client.ChangeStateAsync(LifecycleAction.Submit, [asm]);

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.ChangeStateAsync(LifecycleAction.Release, [asm]));

        Assert.Equal(PdmProblemCodes.ChildrenNotReleased, ex.Problem.Code);
        Assert.Equal(2, ex.Problem.Details!.Count);
        Assert.Equal(LifecycleState.InReview, (await client.GetDocumentAsync(asm)).Summary.State);   // nichts geaendert
    }

    [Fact]
    public async Task Freigegebenes_ist_schreibgeschuetzt_bis_ein_neuer_Index_angelegt_wird()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (asm, p1, p2) = await CheckInAsync(client, ws);
        await client.ChangeStateAsync(LifecycleAction.Submit, [asm, p1, p2]);
        await client.ChangeStateAsync(LifecycleAction.Release, [asm, p1, p2]);

        // Unveraenderter Check-in einer freigegebenen Baugruppe ist erlaubt (keine neue Version)
        Assert.Equal(0, (await Assembly(ws).ExecuteAsync(client)).NewVersions);

        // Aenderung an einem freigegebenen Teil wird abgelehnt, Auschecken ebenso
        var changed = await Assert.ThrowsAsync<PdmClientException>(() => Assembly(ws, part1: "PART1 v2").ExecuteAsync(client));
        Assert.Equal(PdmProblemCodes.NotEditable, changed.Problem.Code);
        Assert.Contains(changed.Problem.Details!, d => d.Contains("Blech_1000.ipt") && d.Contains("Index 001"));
        var lockEx = await Assert.ThrowsAsync<PdmClientException>(() => client.LockAsync(p1));
        Assert.Equal(PdmProblemCodes.NotEditable, lockEx.Problem.Code);

        // Neuer Index: Teil wieder in Arbeit, Aenderung moeglich, Freigabe ergibt Index 002
        await client.ChangeStateAsync(LifecycleAction.Revise, [p1]);
        var v2 = (await Assembly(ws, part1: "PART1 v2").ExecuteAsync(client)).Result.Files.Single(f => f.DocumentId == p1);
        Assert.Equal(2, v2.Version);
        await client.ChangeStateAsync(LifecycleAction.Submit, [p1]);
        var b = (await client.ChangeStateAsync(LifecycleAction.Release, [p1])).Single();
        Assert.Equal("002", b.Revision);

        var versions = (await client.GetDocumentAsync(p1)).Versions;
        Assert.Equal("002", versions.Single(v => v.Version == 2).ReleasedRevision);
        Assert.Equal("001", versions.Single(v => v.Version == 1).ReleasedRevision);   // Index 001 bleibt nachvollziehbar
    }

    [Fact]
    public async Task Baugruppe_die_veraltete_Teilversion_referenziert_wird_nicht_freigegeben()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (asm, p1, p2) = await CheckInAsync(client, ws);
        await client.ChangeStateAsync(LifecycleAction.Submit, [p1, p2]);
        await client.ChangeStateAsync(LifecycleAction.Release, [p1, p2]);
        await client.ChangeStateAsync(LifecycleAction.Revise, [p1]);
        await Assembly(ws, part1: "PART1 v2").ExecuteAsync(client);      // Teil v2, Baugruppe unveraendert (zeigt auf v1)
        await client.ChangeStateAsync(LifecycleAction.Submit, [p1]);
        await client.ChangeStateAsync(LifecycleAction.Release, [p1]);
        await client.ChangeStateAsync(LifecycleAction.Submit, [asm]);

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.ChangeStateAsync(LifecycleAction.Release, [asm]));

        Assert.Equal(PdmProblemCodes.ChildrenNotReleased, ex.Problem.Code);
        Assert.Contains(ex.Problem.Details!, d => d.Contains("Blech_1000.ipt") && d.Contains("Version 1") && d.Contains("Version 2"));
    }

    [Fact]
    public async Task Ungueltiger_Statuswechsel_und_ausgecheckte_Dokumente_werden_abgelehnt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (_, p1, _) = await CheckInAsync(client, ws);

        var direct = await Assert.ThrowsAsync<PdmClientException>(() => client.ChangeStateAsync(LifecycleAction.Release, [p1]));
        Assert.Equal(PdmProblemCodes.InvalidTransition, direct.Problem.Code);   // erst pruefen, dann freigeben

        await client.LockAsync(p1);
        var locked = await Assert.ThrowsAsync<PdmClientException>(() => client.ChangeStateAsync(LifecycleAction.Submit, [p1]));
        Assert.Equal(PdmProblemCodes.Locked, locked.Problem.Code);
    }

    [Fact]
    public async Task Vier_Augen_Prinzip_verlangt_eine_andere_Person()
    {
        using var server = new PdmTestServer(new Dictionary<string, string> { ["Pdm:Lifecycle:FourEyes"] = "true" });
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var bob = server.ClientFor(Bob);
        var (_, p1, _) = await CheckInAsync(alice, ws);
        await alice.ChangeStateAsync(LifecycleAction.Submit, [p1]);

        var own = await Assert.ThrowsAsync<PdmClientException>(() => alice.ChangeStateAsync(LifecycleAction.Release, [p1]));
        Assert.Equal(PdmProblemCodes.FourEyes, own.Problem.Code);

        var released = (await bob.ChangeStateAsync(LifecycleAction.Release, [p1])).Single();
        Assert.Equal("001", released.Revision);
    }
}
