using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E12: Rollen (erster Benutzer wird Admin, neue sind Konstrukteur), Rechte, Aufgaben im Freigabeablauf.</summary>
public sealed class RoleTaskTests
{
    private const string Admin = "WAGNER\\mwagn";
    private const string Designer = "WAGNER\\konstrukteur";
    private const string Reviewer = "WAGNER\\pruefer";

    /// <summary>Wie im Betrieb: neue Benutzer sind nur Konstrukteur.</summary>
    private static PdmTestServer Server() => new(new Dictionary<string, string> { ["Pdm:Roles:NewUserRoles"] = "Designer", ["Pdm:Derivatives:OnRelease"] = "false" });

    private static async Task<(PdmClient Admin, PdmClient Designer, PdmClient Reviewer)> UsersAsync(PdmTestServer server)
    {
        var admin = server.ClientFor(Admin);
        Assert.Equal(PdmRole.Admin | PdmRole.Designer | PdmRole.Reviewer, (await admin.GetMeAsync()).Roles);     // erster Benutzer
        var designer = server.ClientFor(Designer);
        Assert.Equal(PdmRole.Designer, (await designer.GetMeAsync()).Roles);
        var reviewer = server.ClientFor(Reviewer);
        await reviewer.GetMeAsync();
        await admin.SaveUserAsync(new UserSaveRequest(Reviewer, "Petra Prüfer", PdmRole.Reviewer | PdmRole.Designer));
        return (admin, designer, reviewer);
    }

    private static async Task<(Guid Drawing, Guid Asm)> CheckInAsync(PdmClient client, TestWorkspace ws)
    {
        var d = ws.Write("25031/06_Zeichnungen/25031.idw", "IDW v1");
        var a = ws.Write("25031/01_Baugruppe/25031.iam", "ASM v1");
        var r = (await new CheckInBuilder(ws.Root)
            .AddFile(d, CadSystem.Inventor, DocumentKind.Drawing)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddReference(d, a)
            .ExecuteAsync(client)).Result.Files;
        return (r.Single(f => f.ClientId.EndsWith(".idw")).DocumentId, r.Single(f => f.ClientId.EndsWith(".iam")).DocumentId);
    }

    [Fact]
    public async Task Zur_Pruefung_erzeugt_eine_Aufgabe_beim_Pruefer_und_ohne_Pruefer_rolle_keine_Freigabe()
    {
        using var server = Server();
        using var ws = new TestWorkspace();
        var (_, designer, reviewer) = await UsersAsync(server);
        var (drawing, asm) = await CheckInAsync(designer, ws);

        await designer.ChangeStateAsync(LifecycleAction.Submit, [drawing, asm], "Bitte bis Freitag");

        Assert.Equal(1, await reviewer.GetTaskCountAsync());
        var task = Assert.Single(await reviewer.GetTasksAsync());
        Assert.Equal(WorkTaskKind.Review, task.Kind);
        Assert.Equal("Prüfen: 25031.idw (+1)", task.Title);
        Assert.Equal("Bitte bis Freitag", task.Comment);
        Assert.Equal(PdmRole.Reviewer, task.AssignedRole);
        Assert.Equal(["25031.iam", "25031.idw"], task.Documents.Select(d => d.FileName).Order());
        Assert.Empty(await designer.GetTasksAsync());                                  // Konstrukteur ist kein Pruefer

        var denied = await Assert.ThrowsAsync<PdmClientException>(() => designer.ChangeStateAsync(LifecycleAction.Release, [drawing, asm]));
        Assert.Equal(PdmProblemCodes.Forbidden, denied.Problem.Code);
        Assert.Contains("Prüfer", denied.Problem.Message);

        await reviewer.ChangeStateAsync(LifecycleAction.Release, [drawing, asm]);
        Assert.Equal(0, await reviewer.GetTaskCountAsync());
        var done = Assert.Single(await reviewer.GetTasksAsync(includeDone: true));
        Assert.Equal(WorkTaskStatus.Done, done.Status);
        Assert.Equal("freigegeben", done.Result);
        Assert.Equal(Reviewer, done.DoneBy);
    }

    [Fact]
    public async Task Zurueckweisen_gibt_dem_Konstrukteur_eine_Aufgabe_die_mit_erneuter_Pruefung_erledigt_ist()
    {
        using var server = Server();
        using var ws = new TestWorkspace();
        var (_, designer, reviewer) = await UsersAsync(server);
        var (drawing, asm) = await CheckInAsync(designer, ws);
        await designer.ChangeStateAsync(LifecycleAction.Submit, [drawing, asm], assignTo: Reviewer.ToUpperInvariant());

        var review = Assert.Single(await reviewer.GetTasksAsync());
        Assert.Equal(Reviewer, review.AssignedTo);                                     // Schreibweise aus der Benutzerliste
        Assert.Null(review.AssignedRole);

        await reviewer.ChangeStateAsync(LifecycleAction.Reject, [drawing, asm], "Bemaßung Blech fehlt");

        Assert.Empty(await reviewer.GetTasksAsync());
        var rework = Assert.Single(await designer.GetTasksAsync());
        Assert.Equal(WorkTaskKind.Rework, rework.Kind);
        Assert.Equal("Zurückgewiesen von pruefer: Bemaßung Blech fehlt", rework.Comment);

        await designer.ChangeStateAsync(LifecycleAction.Submit, [drawing, asm]);
        Assert.Empty(await designer.GetTasksAsync());
        Assert.Single(await reviewer.GetTasksAsync());
    }

    [Fact]
    public async Task Rechte_je_Rolle_und_Benutzerverwaltung_nur_fuer_Admin()
    {
        using var server = Server();
        using var ws = new TestWorkspace();
        var (admin, designer, reviewer) = await UsersAsync(server);
        var guest = server.ClientFor("WAGNER\\gast");
        await admin.SaveUserAsync(new UserSaveRequest("WAGNER\\gast", "Gast", PdmRole.None));

        var noCheckIn = await Assert.ThrowsAsync<PdmClientException>(() => CheckInAsync(guest, ws));
        Assert.Equal(PdmProblemCodes.Forbidden, noCheckIn.Problem.Code);

        var noAdmin = await Assert.ThrowsAsync<PdmClientException>(() => designer.SaveUserAsync(new UserSaveRequest(Designer, null, PdmRole.Admin)));
        Assert.Equal(PdmProblemCodes.Forbidden, noAdmin.Problem.Code);

        // Der letzte Admin kann sich nicht selbst entmachten
        var last = await Assert.ThrowsAsync<PdmClientException>(() => admin.SaveUserAsync(new UserSaveRequest(Admin, null, PdmRole.Designer)));
        Assert.Contains("mindestens einen aktiven Admin", last.Problem.Message);

        // Gesperrte Benutzer duerfen nichts mehr aendern
        await admin.SaveUserAsync(new UserSaveRequest(Reviewer, null, PdmRole.Reviewer, Active: false));
        var (drawing, asm) = await CheckInAsync(admin, ws);
        Assert.Equal(2, (await guest.SearchAsync()).Count);                           // lesen darf jeder, auch ohne Rolle
        await admin.ChangeStateAsync(LifecycleAction.Submit, [drawing, asm]);
        var blocked = await Assert.ThrowsAsync<PdmClientException>(() => reviewer.ChangeStateAsync(LifecycleAction.Release, [drawing, asm]));
        Assert.Contains("gesperrt", blocked.Problem.Message);

        var users = await admin.GetUsersAsync();
        Assert.Equal(4, users.Count);
        Assert.Contains(await admin.GetAuditAsync(), e => e.Action == "UserChanged" && e.Details!.Contains("WAGNER\\gast"));
    }

    [Fact]
    public async Task Zuweisung_nur_an_aktive_Pruefer_und_Aufgabe_von_Hand_erledigen()
    {
        using var server = Server();
        using var ws = new TestWorkspace();
        var (_, designer, reviewer) = await UsersAsync(server);
        var (drawing, asm) = await CheckInAsync(designer, ws);

        var wrong = await Assert.ThrowsAsync<PdmClientException>(() => designer.ChangeStateAsync(LifecycleAction.Submit, [drawing, asm], assignTo: Designer));
        Assert.Contains("kein aktiver Prüfer", wrong.Problem.Message);

        await designer.ChangeStateAsync(LifecycleAction.Submit, [drawing, asm]);
        var task = Assert.Single(await reviewer.GetTasksAsync());
        var other = server.ClientFor("WAGNER\\andere");
        var notMine = await Assert.ThrowsAsync<PdmClientException>(() => other.CompleteTaskAsync(task.Id));
        Assert.Equal(PdmProblemCodes.Forbidden, notMine.Problem.Code);

        var closed = await reviewer.CompleteTaskAsync(task.Id, "mündlich geklärt");
        Assert.Equal("von Hand erledigt: mündlich geklärt", closed.Result);
        Assert.Equal(0, await reviewer.GetTaskCountAsync());
    }
}
