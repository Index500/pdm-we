using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E3: Zeichnungen mit Modellbezug, Freigaberegel Modell + Zeichnung, Blaetter als Unterobjekte.</summary>
public sealed class DrawingTests
{
    private const string Alice = "WAGNER\\alice";

    private static readonly SheetInfo[] TwoSheets =
    [
        new(1, "Blatt:1", new Dictionary<string, string> { ["Format"] = "A3", ["Massstab"] = "1:10" }),
        new(2, "Blatt:2", new Dictionary<string, string> { ["Format"] = "A4" }),
    ];

    /// <summary>25031.idw -> 25031.iam -> Blech_1000.ipt (wie im echten Auftrag).</summary>
    private static CheckInBuilder Set(TestWorkspace ws, string asm = "ASM v1", string idw = "IDW v1", IReadOnlyList<SheetInfo>? sheets = null)
    {
        var d = ws.Write("25031/06_Zeichnungen/25031.idw", idw);
        var a = ws.Write("25031/01_Baugruppe/25031.iam", asm);
        var p = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "PART v1");
        return new CheckInBuilder(ws.Root)
            .AddFile(d, CadSystem.Inventor, DocumentKind.Drawing, sheets: sheets ?? TwoSheets)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(p, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(d, a)
            .AddReference(a, p);
    }

    private static async Task<(Guid Drawing, Guid Asm, Guid Part)> CheckInAsync(PdmClient client, CheckInBuilder builder)
    {
        var r = (await builder.ExecuteAsync(client)).Result.Files;
        return (r.Single(f => f.ClientId.EndsWith(".idw")).DocumentId,
                r.Single(f => f.ClientId.EndsWith(".iam")).DocumentId,
                r.Single(f => f.ClientId.EndsWith(".ipt")).DocumentId);
    }

    [Fact]
    public async Task Modell_kennt_seine_Zeichnung_und_die_Zeichnung_ihr_Modell()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, asm, part) = await CheckInAsync(client, Set(ws));

        var ofAsm = Assert.Single(await client.GetDrawingsAsync(asm));
        Assert.Equal(drawing, ofAsm.DocumentId);
        Assert.Equal(DocumentKind.Drawing, ofAsm.Kind);
        Assert.True(ofAsm.UpToDate);

        var ofDrawing = Assert.Single(await client.GetDrawingsAsync(drawing));
        Assert.Equal(asm, ofDrawing.DocumentId);
        Assert.Equal("25031.iam", ofDrawing.FileName);

        Assert.Empty(await client.GetDrawingsAsync(part));   // Teil hat (noch) keine eigene Zeichnung
    }

    [Fact]
    public async Task Zeichnung_wird_veraltet_wenn_das_Modell_geaendert_wird()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (_, asm, _) = await CheckInAsync(client, Set(ws));

        // Nur die Baugruppe neu eingecheckt, Zeichnung nicht aktualisiert
        await new CheckInBuilder(ws.Root).AddFile(ws.Write("25031/01_Baugruppe/25031.iam", "ASM v2"), CadSystem.Inventor, DocumentKind.Assembly).ExecuteAsync(client);

        var link = Assert.Single(await client.GetDrawingsAsync(asm));
        Assert.False(link.UpToDate);
        Assert.Equal(1, link.ModelVersion);
        Assert.Equal(2, link.ModelLatestVersion);
    }

    [Fact]
    public async Task Modell_wird_nur_zusammen_mit_seiner_Zeichnung_freigegeben()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, asm, part) = await CheckInAsync(client, Set(ws));
        await client.ChangeStateAsync(LifecycleAction.Submit, [asm, part]);

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.ChangeStateAsync(LifecycleAction.Release, [asm, part]));
        Assert.Equal(PdmProblemCodes.DrawingsNotReleased, ex.Problem.Code);
        Assert.Contains(ex.Problem.Details!, d => d.Contains("25031.iam") && d.Contains("25031.idw") && d.Contains("in Arbeit"));

        // Zusammen mit der Zeichnung geht es
        await client.ChangeStateAsync(LifecycleAction.Submit, [drawing]);
        var released = await client.ChangeStateAsync(LifecycleAction.Release, [drawing, asm, part]);
        Assert.All(released, d => Assert.Equal("001", d.Revision));
    }

    [Fact]
    public async Task Veraltete_Zeichnung_verhindert_die_Freigabe_des_Modells()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, asm, part) = await CheckInAsync(client, Set(ws));
        await new CheckInBuilder(ws.Root).AddFile(ws.Write("25031/01_Baugruppe/25031.iam", "ASM v2"), CadSystem.Inventor, DocumentKind.Assembly).ExecuteAsync(client);
        await client.ChangeStateAsync(LifecycleAction.Submit, [drawing, asm, part]);

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.ChangeStateAsync(LifecycleAction.Release, [drawing, asm, part]));

        // Die Zeichnung zeigt Version 1 der Baugruppe, freigegeben wuerde Version 2 - nichts wird freigegeben
        Assert.Equal(PdmProblemCodes.ChildrenNotReleased, ex.Problem.Code);
        Assert.Contains(ex.Problem.Details!, d => d.Contains("25031.idw") && d.Contains("Version 1") && d.Contains("Version 2"));
        Assert.Equal(LifecycleState.InReview, (await client.GetDocumentAsync(asm)).Summary.State);

        // Modell allein (Zeichnung schon freigegeben waere egal): Zeichnungsregel meldet die veraltete Zeichnung
        var alone = await Assert.ThrowsAsync<PdmClientException>(() => client.ChangeStateAsync(LifecycleAction.Release, [asm, part]));
        Assert.Equal(PdmProblemCodes.DrawingsNotReleased, alone.Problem.Code);
        Assert.Contains(alone.Problem.Details!, d => d.Contains("zeigt Version 1"));
    }

    [Fact]
    public async Task Blech_in_der_Baugruppenzeichnung_ist_kein_Hauptmodell_und_darf_vorher_frei()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        // Wie die echte 25031.idw: referenziert Baugruppe UND Blech direkt
        var builder = Set(ws).AddReference(ws.Write("25031/06_Zeichnungen/25031.idw", "IDW v1"), ws.Write("25031/02_Bauteile/Blech_1000.ipt", "PART v1"));
        var (drawing, asm, part) = await CheckInAsync(client, builder);

        var models = await client.GetDrawingsAsync(drawing);
        Assert.Equal(2, models.Count);
        Assert.True(models.Single(m => m.DocumentId == asm).Primary);
        Assert.False(models.Single(m => m.DocumentId == part).Primary);
        Assert.False(Assert.Single(await client.GetDrawingsAsync(part)).Primary);

        // Blech allein freigeben: Baugruppenzeichnung muss dafuer nicht frei sein
        await client.ChangeStateAsync(LifecycleAction.Submit, [part]);
        Assert.Equal("001", (await client.ChangeStateAsync(LifecycleAction.Release, [part])).Single().Revision);

        // Baugruppe allein weiterhin nicht
        await client.ChangeStateAsync(LifecycleAction.Submit, [asm]);
        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.ChangeStateAsync(LifecycleAction.Release, [asm]));
        Assert.Equal(PdmProblemCodes.DrawingsNotReleased, ex.Problem.Code);
    }

    [Fact]
    public async Task Zeichnungsregel_ist_abschaltbar()
    {
        using var server = new PdmTestServer(new Dictionary<string, string> { ["Pdm:Lifecycle:RequireDrawingsWithModel"] = "false" });
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (_, asm, part) = await CheckInAsync(client, Set(ws));
        await client.ChangeStateAsync(LifecycleAction.Submit, [asm, part]);

        var released = await client.ChangeStateAsync(LifecycleAction.Release, [asm, part]);

        Assert.All(released, d => Assert.Equal(LifecycleState.Released, d.State));
    }

    [Fact]
    public async Task Blaetter_werden_je_Version_gespeichert_und_nachgereicht()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);

        // Erst ohne Blaetter (wie vor E3), dann unveraendert mit Blaettern -> nachgereicht, keine neue Version
        var (drawing, _, _) = await CheckInAsync(client, Set(ws, sheets: []));
        Assert.Empty(await client.GetSheetsAsync(drawing));
        Assert.Equal(0, (await Set(ws).ExecuteAsync(client)).NewVersions);

        var sheets = await client.GetSheetsAsync(drawing);
        Assert.Equal(new[] { "Blatt:1", "Blatt:2" }, sheets.Select(s => s.Name));
        Assert.Equal("A3", sheets[0].Attributes!["Format"]);
        Assert.Equal("1:10", sheets[0].Attributes!["Massstab"]);

        // Neue Version mit einem Blatt; die alte Version behaelt ihre zwei
        await Set(ws, idw: "IDW v2", sheets: [new SheetInfo(1, "Blatt:1")]).ExecuteAsync(client);
        Assert.Single(await client.GetSheetsAsync(drawing));
        Assert.Equal(2, (await client.GetSheetsAsync(drawing, version: 1)).Count);
    }

    [Fact]
    public async Task Doppelte_Blattnummern_werden_abgelehnt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);

        var ex = await Assert.ThrowsAsync<PdmClientException>(() =>
            Set(ws, sheets: [new SheetInfo(1, "Blatt:1"), new SheetInfo(1, "Blatt:2")]).ExecuteAsync(client));

        Assert.Equal(PdmProblemCodes.InvalidRequest, ex.Problem.Code);
    }
}
