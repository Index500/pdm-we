using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Feinere Rechte: Projektteam (nur das Team aendert), abgeschlossene Projekte schreibgeschuetzt, Lesen und Pruefen frei.</summary>
public sealed class ProjectTeamTests
{
    private const string Alice = "WAGNER\\alice";   // erster Benutzer = Admin
    private const string Bob = "WAGNER\\bob";
    private const string Carol = "WAGNER\\carol";

    private static async Task<Guid> CheckInAsync(PdmClient client, TestWorkspace ws, string path, string content) =>
        (await new CheckInBuilder(ws.Root).AddFile(ws.Write(path, content), CadSystem.Inventor, DocumentKind.Part).ExecuteAsync(client)).Result.Files.Single().DocumentId;

    [Fact]
    public async Task Nur_das_Team_aendert_lesen_und_freigeben_bleibt_frei()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var bob = server.ClientFor(Bob);
        var carol = server.ClientFor(Carol);
        await alice.GetMeAsync();                                                                      // zuerst: wird Admin
        await bob.GetMeAsync();
        await carol.GetMeAsync();

        var project = await alice.CreateProjectAsync(new ProjectSaveRequest("25031", "Werkstatt", "Autohaus", Team: ["wagner\\BOB"]));
        Assert.Equal(["wagner\\BOB"], project.Team);

        var part = await CheckInAsync(bob, ws, "25031 - Werkstatt/Blech.ipt", "v1");                 // Team: darf

        var denied = await Assert.ThrowsAsync<PdmClientException>(() => CheckInAsync(carol, ws, "25031 - Werkstatt/Winkel.ipt", "w1"));
        Assert.Equal(PdmProblemCodes.Forbidden, denied.Problem.Code);
        Assert.Contains(denied.Problem.Details!, d => d.Contains("25031") && d.Contains("nur das Team (BOB)") && d.Contains("Winkel.ipt"));
        await Assert.ThrowsAsync<PdmClientException>(() => carol.LockAsync(part));
        await Assert.ThrowsAsync<PdmClientException>(() => carol.SetFieldsAsync(part, new Dictionary<string, string?> { ["benennung"] = "x" }));
        await Assert.ThrowsAsync<PdmClientException>(() => carol.RenameAsync(new RenameRequest(part, "25031 - Werkstatt", "Neu.ipt", DryRun: true)));
        await Assert.ThrowsAsync<PdmClientException>(() => carol.DeleteDocumentsAsync([part]));
        await Assert.ThrowsAsync<PdmClientException>(() => carol.ChangeStateAsync(LifecycleAction.Submit, [part]));

        Assert.Single(await carol.SearchAsync("Blech"));                                              // lesen darf jeder
        await bob.ChangeStateAsync(LifecycleAction.Submit, [part]);
        var released = Assert.Single(await carol.ChangeStateAsync(LifecycleAction.Release, [part]));  // Pruefer ausserhalb des Teams
        Assert.Equal("001", released.Revision);

        // Admin darf immer; ein unveraendert mitgeschicktes Teil aus dem Team-Projekt hindert Carol im eigenen Projekt nicht
        await alice.ChangeStateAsync(LifecycleAction.Revise, [part]);
        var asm = ws.Write("26012 - Neubau/26012.iam", "asm");
        var result = await new CheckInBuilder(ws.Root)
            .AddFile(asm, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(Path.Combine(ws.Root, "25031 - Werkstatt", "Blech.ipt"), CadSystem.Inventor, DocumentKind.Part)
            .AddReference(asm, Path.Combine(ws.Root, "25031 - Werkstatt", "Blech.ipt"))
            .ExecuteAsync(carol);
        Assert.False(result.Result.Files.Single(f => f.DocumentId == part).NewVersion);
    }

    [Fact]
    public async Task Team_pflegt_der_Admin_abgeschlossene_Projekte_sind_schreibgeschuetzt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var bob = server.ClientFor(Bob);
        await alice.GetMeAsync();                                                                      // zuerst: wird Admin
        await bob.GetMeAsync();

        var project = await bob.CreateProjectAsync(new ProjectSaveRequest("25031", "Werkstatt"));      // ohne Team: wie bisher
        Assert.Empty(project.Team!);
        var forbidden = await Assert.ThrowsAsync<PdmClientException>(() =>
            bob.UpdateProjectAsync(project.Id, new ProjectSaveRequest("25031", "Werkstatt", Team: [Bob])));
        Assert.Contains("Admin", forbidden.Problem.Message);
        await Assert.ThrowsAsync<PdmClientException>(() => bob.CreateProjectAsync(new ProjectSaveRequest("25032", "X", Team: [Bob])));

        var part = await CheckInAsync(bob, ws, "25031 - Werkstatt/Blech.ipt", "v1");
        var renamed = await bob.UpdateProjectAsync(project.Id, new ProjectSaveRequest("25031", "Werkstatt Halle 2"));   // Team null = unveraendert
        Assert.Equal("Werkstatt Halle 2", renamed.Name);

        await alice.UpdateProjectAsync(project.Id, new ProjectSaveRequest("25031", "Werkstatt Halle 2", Status: ProjectStatus.Closed));
        var closed = await Assert.ThrowsAsync<PdmClientException>(() => CheckInAsync(bob, ws, "25031 - Werkstatt/Blech.ipt", "v2"));
        Assert.Contains(closed.Problem.Details!, d => d.Contains("abgeschlossen"));
        await Assert.ThrowsAsync<PdmClientException>(() => bob.LockAsync(part));
        await Assert.ThrowsAsync<PdmClientException>(() =>
            bob.UpdateProjectAsync(project.Id, new ProjectSaveRequest("25031", "Werkstatt Halle 2", Status: ProjectStatus.Open)));

        // Admin oeffnet wieder und gibt das Team frei (leere Liste = alle)
        await alice.UpdateProjectAsync(project.Id, new ProjectSaveRequest("25031", "Werkstatt Halle 2", Status: ProjectStatus.Open, Team: [Alice]));
        await Assert.ThrowsAsync<PdmClientException>(() => bob.LockAsync(part));
        var open = await alice.UpdateProjectAsync(project.Id, new ProjectSaveRequest("25031", "Werkstatt Halle 2", Team: []));
        Assert.Empty(open.Team!);
        Assert.Equal(Bob, (await bob.LockAsync(part)).LockedBy);
        Assert.Contains(await alice.GetAuditAsync(), a => a.Action == "ProjectUpdate" && a.Details!.Contains("Team: alle"));
    }
}
