using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E5: Umlauf-Vermerk (Ausgaben, ueberholt/erledigt, ueberholte Ausgaben, Zeichnungsliste).</summary>
public sealed class IssueTests
{
    private const string Alice = "WAGNER\\alice";

    /// <summary>Projekt 25031 mit Zeichnung -> Baugruppe.</summary>
    private static async Task<(Guid Project, Guid Drawing, Guid Asm, TestWorkspace Ws)> SetAsync(PdmClient client)
    {
        var project = await client.CreateProjectAsync(new ProjectSaveRequest("25031", "Diagonale Abstützung", "Autohaus Günster"));
        var ws = new TestWorkspace();
        var d = ws.Write("25031 - Günster/06_Zeichnungen/25031.idw", "IDW v1");
        var a = ws.Write("25031 - Günster/06_Zeichnungen/01_Baugruppe/25031.iam", "ASM v1");
        var r = (await new CheckInBuilder(ws.Root)
            .AddFile(d, CadSystem.Inventor, DocumentKind.Drawing, new Dictionary<string, string> { ["BENENNUNG3"] = "Disposition Diagonale" })
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddReference(d, a)
            .ExecuteAsync(client)).Result.Files;
        return (project.Id, r.Single(f => f.ClientId.EndsWith(".idw")).DocumentId, r.Single(f => f.ClientId.EndsWith(".iam")).DocumentId, ws);
    }

    private static async Task ReleaseAsync(PdmClient client, params Guid[] ids)
    {
        await client.ChangeStateAsync(LifecycleAction.Submit, ids);
        await client.ChangeStateAsync(LifecycleAction.Release, ids);
    }

    private static async Task NewIndexAsync(PdmClient client, TestWorkspace ws, Guid drawing, Guid asm, string content)
    {
        await client.ChangeStateAsync(LifecycleAction.Revise, [drawing, asm]);
        var d = ws.Write("25031 - Günster/06_Zeichnungen/25031.idw", content);
        await new CheckInBuilder(ws.Root)
            .AddFile(d, CadSystem.Inventor, DocumentKind.Drawing, new Dictionary<string, string> { ["BENENNUNG3"] = "Disposition Diagonale" })
            .ExecuteAsync(client);
        await ReleaseAsync(client, drawing, asm);
    }

    [Fact]
    public async Task Nach_neuem_Index_hat_die_Fertigung_noch_den_alten_Stand()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var (project, drawing, asm, ws) = await SetAsync(client);
        using var _ = ws;
        await ReleaseAsync(client, drawing, asm);

        var issued = await client.AddIssueAsync(new IssueCreateRequest(drawing, " Fertigung ", IssueChannel.Email, Note: "per Mail an Halle 2"));
        await client.AddIssueAsync(new IssueCreateRequest(drawing, "Kunde", IssueChannel.Download));

        Assert.Equal("001", issued.Revision);
        Assert.Equal("Fertigung", issued.Recipient);
        Assert.False(issued.Superseded);
        var before = await client.GetCirculationAsync(drawing);
        Assert.StartsWith("Im Umlauf: Index 001 (vom ", before.Summary);
        Assert.EndsWith("bei Fertigung, Kunde", before.Summary.Split(" · ")[0].Replace("Kunde, Fertigung", "Fertigung, Kunde"));
        Assert.Empty(await client.GetOutstandingIssuesAsync());

        await NewIndexAsync(client, ws, drawing, asm, "IDW v2");

        var after = await client.GetCirculationAsync(drawing);
        Assert.All(after.Issues, i => { Assert.True(i.Superseded); Assert.Equal("002", i.CurrentRevision); });
        Assert.Contains("Überholt: Fertigung hat noch Index 001 (aktuell 002)", after.Summary);
        var outstanding = await client.GetOutstandingIssuesAsync(project);
        Assert.Equal(["Fertigung", "Kunde"], outstanding.Select(i => i.Recipient).Order());

        // Fertigung bekommt den neuen Stand: erledigt, nur noch der Kunde ist offen
        await client.AddIssueAsync(new IssueCreateRequest(drawing, "fertigung", IssueChannel.Print));
        Assert.Equal("Kunde", Assert.Single(await client.GetOutstandingIssuesAsync()).Recipient);
        var now = await client.GetCirculationAsync(drawing);
        Assert.Contains("Im Umlauf: Index 002", now.Summary);
        Assert.Contains("Überholt: Kunde hat noch Index 001", now.Summary);
        Assert.DoesNotContain("Fertigung hat noch", now.Summary);
    }

    [Fact]
    public async Task Neuer_Index_ohne_geaenderte_Datei_macht_die_Ausgabe_ebenfalls_ueberholt()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var (_, drawing, asm, ws) = await SetAsync(client);
        using var _ = ws;
        await ReleaseAsync(client, drawing, asm);
        await client.AddIssueAsync(new IssueCreateRequest(drawing, "Fertigung", IssueChannel.Email));

        await client.ChangeStateAsync(LifecycleAction.Revise, [drawing, asm]);
        await ReleaseAsync(client, drawing, asm);                         // Index 002 auf derselben Version

        Assert.Contains("Überholt: Fertigung hat noch Index 001 (aktuell 002)", (await client.GetCirculationAsync(drawing)).Summary);
        await client.AddIssueAsync(new IssueCreateRequest(drawing, "Fertigung", IssueChannel.Email));
        Assert.Empty(await client.GetOutstandingIssuesAsync());
    }

    [Fact]
    public async Task Ausgegebener_Entwurf_ist_mit_der_naechsten_Version_ueberholt()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var (_, drawing, _, ws) = await SetAsync(client);
        using var _ = ws;

        var draft = await client.AddIssueAsync(new IssueCreateRequest(drawing, "Kunde", IssueChannel.Email, Note: "zur Abstimmung"));
        Assert.False(draft.Released);
        Assert.Equal("Im Umlauf: Entwurf (Version 1)", (await client.GetCirculationAsync(drawing)).Summary.Split(" (vom")[0]);

        var d = ws.Write("25031 - Günster/06_Zeichnungen/25031.idw", "IDW v2");
        await new CheckInBuilder(ws.Root).AddFile(d, CadSystem.Inventor, DocumentKind.Drawing).ExecuteAsync(client);

        Assert.Contains("Kunde hat noch den Entwurf der Version 1", (await client.GetCirculationAsync(drawing)).Summary);
    }

    [Fact]
    public async Task Ausgabe_einer_Ableitung_merkt_sich_Format_und_Stand()
    {
        using var server = new PdmTestServer(new Dictionary<string, string> { ["Pdm:Derivatives:OnRelease"] = "false" });
        var client = server.ClientFor(Alice);
        var (_, drawing, asm, ws) = await SetAsync(client);
        using var _ = ws;
        await ReleaseAsync(client, drawing, asm);
        await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Pdf]);
        var work = (await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Pdf]))!;
        var bytes = "%PDF"u8.ToArray();
        var hash = FileHash.Sha256(bytes);
        await client.UploadBlobAsync(hash, bytes);
        await client.CompleteJobAsync(work.JobId, new JobResult(hash, bytes.Length, work.TargetFileName, "Inventor Test"));
        var pdf = Assert.Single(await client.GetDerivativesAsync(drawing));

        var issue = await client.AddIssueAsync(new IssueCreateRequest(drawing, "Lieferant Laser", IssueChannel.Email, pdf.Id));

        Assert.Equal(DerivativeFormat.Pdf, issue.Format);
        Assert.Equal("25031_rev.001.pdf", issue.IssuedFile);
        Assert.Contains("Im Umlauf: Index 001 (PDF vom", (await client.GetCirculationAsync(drawing)).Summary);
        var recipients = await client.GetRecipientsAsync();
        Assert.Equal(["Fertigung", "Kunde", "Lieferant", "Prüfer", "Intern", "Lieferant Laser"], recipients);
        Assert.Contains(await client.GetAuditAsync(drawing), e => e.Action == "Issued" && e.Details!.Contains("an Lieferant Laser (E-Mail)"));
    }

    [Fact]
    public async Task Zeichnungsliste_zeigt_Index_Pausdatum_und_ersetzten_Index()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var (project, drawing, asm, ws) = await SetAsync(client);
        using var _ = ws;
        await ReleaseAsync(client, drawing, asm);
        await client.AddIssueAsync(new IssueCreateRequest(drawing, "Fertigung", IssueChannel.Email));
        await NewIndexAsync(client, ws, drawing, asm, "IDW v2");

        var list = await client.GetDrawingListAsync(project);

        Assert.Equal("25031", list.Project.Number);
        Assert.Equal("Autohaus Günster", list.Project.Customer);
        var row = Assert.Single(list.Rows);
        Assert.Equal("25031", row.DrawingNumber);
        Assert.Equal("Disposition Diagonale", row.Title);
        Assert.Equal("002", row.Revision);
        Assert.NotNull(row.ReleasedAtUtc);
        Assert.Equal("alice", row.ReleasedBy);
        Assert.Null(row.LastIssuedAtUtc);                                   // Index 002 ist noch nicht ausgegeben
        Assert.Equal("001", row.PreviousRevision);
        Assert.NotNull(row.PreviousReleasedAtUtc);
        Assert.Equal("Fertigung hat noch Index 001", row.Remarks);
    }

    [Fact]
    public async Task Ungueltige_Ausgaben_werden_abgelehnt()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var (_, drawing, _, ws) = await SetAsync(client);
        using var _ = ws;

        var empty = await Assert.ThrowsAsync<PdmClientException>(() => client.AddIssueAsync(new IssueCreateRequest(drawing, "  ", IssueChannel.Manual)));
        var future = await Assert.ThrowsAsync<PdmClientException>(() =>
            client.AddIssueAsync(new IssueCreateRequest(drawing, "Kunde", IssueChannel.Manual, IssuedAtUtc: DateTime.UtcNow.AddDays(2))));
        var noVersion = await Assert.ThrowsAsync<PdmClientException>(() =>
            client.AddIssueAsync(new IssueCreateRequest(drawing, "Kunde", IssueChannel.Manual, Version: 9)));

        Assert.Equal(PdmProblemCodes.InvalidRequest, empty.Problem.Code);
        Assert.Equal(PdmProblemCodes.InvalidRequest, future.Problem.Code);
        Assert.Equal(PdmProblemCodes.NotFound, noVersion.Problem.Code);
        Assert.Equal("Noch nicht ausgegeben.", (await client.GetCirculationAsync(drawing)).Summary);
    }
}
