using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E6: Uebertragungsplan (welche PDM-Werte muessen in welche Datei, was darf geschrieben werden).</summary>
public sealed class TransferTests
{
    private const string Alice = "WAGNER\\alice";
    private const string Bob = "WAGNER\\bob";

    private static async Task<(Guid Drawing, Guid Asm, TestWorkspace Ws)> SetAsync(PdmClient client, string projectName = "Diagonale Abstützung")
    {
        await client.CreateProjectAsync(new ProjectSaveRequest("25031", projectName, "Autohaus Günster"));
        var ws = new TestWorkspace();
        var d = ws.Write("25031 - Günster/06_Zeichnungen/25031.idw", "IDW v1");
        var a = ws.Write("25031 - Günster/06_Zeichnungen/01_Baugruppe/25031.iam", "ASM v1");
        var props = new Dictionary<string, string> { ["BENENNUNG1"] = "Autohaus Günster", ["BENENNUNG2"] = "Alte Bezeichnung", ["Designer"] = "alice" };
        var r = (await new CheckInBuilder(ws.Root)
            .AddFile(d, CadSystem.Inventor, DocumentKind.Drawing, props)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly, props)
            .AddReference(d, a)
            .ExecuteAsync(client)).Result.Files;
        return (r.Single(f => f.ClientId.EndsWith(".idw")).DocumentId, r.Single(f => f.ClientId.EndsWith(".iam")).DocumentId, ws);
    }

    [Fact]
    public async Task Plan_enthaelt_nur_abweichende_Werte_mit_iProperty_Ziel()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var (drawing, asm, ws) = await SetAsync(client);
        using var _ = ws;

        var plans = await client.GetTransferPlanAsync([drawing, asm]);

        Assert.Equal(2, plans.Count);
        var plan = plans.Single(p => p.DocumentId == asm);
        Assert.True(plan.Allowed);
        Assert.Equal(1, plan.Version);
        Assert.Equal((await client.GetDocumentAsync(asm)).Versions[0].BlobHash, plan.BlobHash);
        var keys = plan.Values.Select(v => v.Key).Order().ToList();
        // 0.65.0: Im Schriftkopf steht die Auftragsnummer; ohne eigenen Wert ist das die Projektnummer
        Assert.Equal(["auftragsnummer", "projektbezeichnung"], keys);         // Kunde und Konstrukteur stimmen schon
        var name = plan.Values.Single(v => v.Key == "projektbezeichnung");
        Assert.Equal(("Inventor User Defined Properties", "BENENNUNG2", "Diagonale Abstützung", "Alte Bezeichnung"),
            (name.PropertySet, name.Name, name.Value, name.FileValue));
        Assert.Equal(("Design Tracking Properties", "Project", "25031"),
            plan.Values.Single(v => v.Key == "auftragsnummer") is var p ? (p.PropertySet, p.Name, p.Value) : default);
    }

    [Fact]
    public async Task Index_und_Freigabe_werden_nicht_uebertragen_und_Freigegebenes_ist_gesperrt()
    {
        using var server = new PdmTestServer(new Dictionary<string, string> { ["Pdm:Derivatives:OnRelease"] = "false" });
        var client = server.ClientFor(Alice);
        var (drawing, asm, ws) = await SetAsync(client);
        using var _ = ws;
        await client.ChangeStateAsync(LifecycleAction.Submit, [drawing, asm]);
        await client.ChangeStateAsync(LifecycleAction.Release, [drawing, asm]);

        var released = (await client.GetTransferPlanAsync([asm])).Single();
        Assert.False(released.Allowed);
        Assert.Contains("Neuer Index", released.Reason);

        await client.ChangeStateAsync(LifecycleAction.Revise, [drawing, asm]);
        var again = (await client.GetTransferPlanAsync([asm])).Single();
        Assert.True(again.Allowed);
        Assert.DoesNotContain(again.Values, v => v.Key is "index" or "freigabedatum" or "freigegebenvon");
    }

    [Fact]
    public async Task Vor_Zur_Pruefung_gehoert_der_kommende_Index_dazu()
    {
        using var server = new PdmTestServer(new Dictionary<string, string> { ["Pdm:Derivatives:OnRelease"] = "false" });
        var client = server.ClientFor(Alice);
        var (drawing, asm, ws) = await SetAsync(client);
        using var _ = ws;

        // In Arbeit steht der Index noch nicht fest: kein Sollwert, kein Abgleich
        var inWork = (await client.GetFieldsAsync(drawing)).Single(f => f.Key == "index");
        Assert.Null(inWork.Value);
        Assert.Contains("Zur Prüfung", inWork.Origin);

        var plan = (await client.GetTransferPlanAsync([drawing], forSubmit: true)).Single();
        var index = Assert.Single(plan.Values, v => v.Key == "index");
        Assert.Equal(("Inventor User Defined Properties", "CAK_INDEX", "001", "Index (kommend)"), (index.PropertySet, index.Name, index.Value, index.Label));

        // Arbeitsplatz hat den Index geschrieben und neu eingecheckt, dann zur Pruefung
        var d = ws.Write("25031 - Günster/06_Zeichnungen/25031.idw", "IDW v1 + Index");
        await new CheckInBuilder(ws.Root).AddFile(d, CadSystem.Inventor, DocumentKind.Drawing, new Dictionary<string, string>
        {
            ["BENENNUNG1"] = "Autohaus Günster", ["BENENNUNG2"] = "Diagonale Abstützung", ["Project"] = "25031", ["Designer"] = "alice", ["CAK_INDEX"] = "001",
        }).ExecuteAsync(client);
        await client.ChangeStateAsync(LifecycleAction.Submit, [drawing]);
        var inReview = (await client.GetFieldsAsync(drawing)).Single(f => f.Key == "index");
        Assert.Equal("001", inReview.Value);
        Assert.True(inReview.InSync);

        await client.ChangeStateAsync(LifecycleAction.Submit, [asm]);
        await client.ChangeStateAsync(LifecycleAction.Release, [drawing, asm]);
        var released = (await client.GetFieldsAsync(drawing)).Single(f => f.Key == "index");
        Assert.Equal("001", released.Value);
        Assert.True(released.InSync);                                   // freigegebener Stand: Schriftkopf stimmt ohne neue Version

        // Nach "Neuer Index": als naechstes kommt 002
        await client.ChangeStateAsync(LifecycleAction.Revise, [drawing]);
        Assert.Equal("002", (await client.GetTransferPlanAsync([drawing], forSubmit: true)).Single().Values.Single(v => v.Key == "index").Value);
        Assert.DoesNotContain((await client.GetTransferPlanAsync([drawing])).Single().Values, v => v.Key == "index");
    }

    [Fact]
    public async Task Von_anderen_ausgecheckt_und_Nicht_Inventor_wird_nicht_beschrieben()
    {
        using var server = new PdmTestServer();
        var alice = server.ClientFor(Alice);
        var (drawing, asm, ws) = await SetAsync(alice);
        using var _ = ws;
        var pdf = ws.Write("25031 - Günster/05_Informationen/Datenblatt.pdf", "%PDF");
        var pdfId = (await new CheckInBuilder(ws.Root).AddFile(pdf, CadSystem.None, DocumentKind.Other).ExecuteAsync(alice)).Result.Files[0].DocumentId;
        var bob = server.ClientFor(Bob);
        await bob.LockAsync(asm);

        var plans = await alice.GetTransferPlanAsync([asm, pdfId]);

        Assert.Contains("Ausgecheckt von WAGNER\\bob", plans.Single(p => p.DocumentId == asm).Reason);
        Assert.Contains("Nur Inventor", plans.Single(p => p.DocumentId == pdfId).Reason);
        Assert.True((await bob.GetTransferPlanAsync([asm])).Single().Allowed);        // fuer den, der ausgecheckt hat, schon
    }

    [Fact]
    public async Task Nach_dem_Einchecken_mit_den_neuen_Werten_ist_nichts_mehr_offen()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var (_, asm, ws) = await SetAsync(client);
        using var _ = ws;

        // So sieht es aus, nachdem der Arbeitsplatz die Werte geschrieben und die Datei neu eingecheckt hat
        var a = ws.Write("25031 - Günster/06_Zeichnungen/01_Baugruppe/25031.iam", "ASM v1 + iProperties");
        await new CheckInBuilder(ws.Root)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly, new Dictionary<string, string>
            {
                ["BENENNUNG1"] = "Autohaus Günster", ["BENENNUNG2"] = "Diagonale Abstützung", ["Project"] = "25031", ["Designer"] = "alice",
            })
            .ExecuteAsync(client, "PDM-Felder übertragen");

        var plan = (await client.GetTransferPlanAsync([asm])).Single();
        Assert.Empty(plan.Values);
        Assert.Equal(2, plan.Version);
        Assert.All((await client.GetFieldsAsync(asm)).Where(f => f.Key is "auftragsnummer" or "projektbezeichnung"), f => Assert.True(f.InSync));
    }

    /// <summary>
    /// 0.69.2: Konstrukteur und „Freigegeben von“ stehen mit dem Anzeigenamen aus der Benutzerverwaltung im
    /// Schriftkopf („Wagner“), nicht mit dem Anmeldenamen. Ohne Anzeigenamen bleibt es beim Anmeldenamen ohne Domäne.
    /// </summary>
    [Fact]
    public async Task Konstrukteur_steht_mit_dem_Anzeigenamen_im_Schriftkopf()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var (_, asm, ws) = await SetAsync(client);
        using var _ = ws;

        Assert.Equal("alice", (await client.GetFieldsAsync(asm)).Single(f => f.Key == "konstrukteur").Value);

        var me = (await client.GetUsersAsync()).Single(u => string.Equals(u.Login, Alice, StringComparison.OrdinalIgnoreCase));
        await client.SaveUserAsync(new UserSaveRequest(me.Login, "Wagner", me.Roles, me.Active));

        Assert.Equal("Wagner", (await client.GetFieldsAsync(asm)).Single(f => f.Key == "konstrukteur").Value);
    }

    /// <summary>
    /// 0.65.0 (Entscheidung 19): Im Schriftkopf steht die Auftragsnummer, nicht der Projektschlüssel - das Projekt heißt
    /// künftig nach der Sache. Ohne eigenen Wert gilt das Projektattribut, sonst die Projektnummer; je Dokument änderbar.
    /// </summary>
    [Fact]
    public async Task Auftragsnummer_steht_im_Schriftkopf_und_ist_je_Dokument_aenderbar()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var (drawing, asm, ws) = await SetAsync(client);
        using var _ = ws;

        // Altprojekt ohne Attribut: die Projektnummer steht im Plankopf, wie vor 0.65.0
        var fields = await client.GetFieldsAsync(asm);
        var order = fields.Single(f => f.Key == "auftragsnummer");
        Assert.Equal(("25031", "Projekt 25031", "Design Tracking Properties|Project", true), (order.Value, order.Origin, order.InventorTarget, order.Editable));
        var number = fields.Single(f => f.Key == "projektnummer");
        Assert.Null(number.InventorTarget);                                   // ordnet im PDM, steht nicht mehr in der Datei
        Assert.Null(number.InSync);

        // Benanntes Projekt: die laufende Auftragsnummer kommt aus dem Projektattribut
        var project = (await client.GetProjectsAsync("25031")).Single();
        await client.UpdateProjectAsync(project.Id, new ProjectSaveRequest("25031", "Schallschutzwand", "Autohaus Günster",
            Attributes: new Dictionary<string, string> { [ProjectSettings.OrderNumberKey] = "26033" }));
        Assert.Equal("26033", (await client.GetFieldsAsync(asm)).Single(f => f.Key == "auftragsnummer").Value);

        // Ein Teil, das zu einem anderen Auftrag gehoert, bekommt seinen eigenen Wert
        await client.SetFieldsAsync(drawing, new Dictionary<string, string?> { ["auftragsnummer"] = "26040" });
        Assert.Equal("26040", (await client.GetFieldsAsync(drawing)).Single(f => f.Key == "auftragsnummer").Value);
        Assert.Equal("26033", (await client.GetFieldsAsync(asm)).Single(f => f.Key == "auftragsnummer").Value);
    }

    /// <summary>
    /// 0.60.0: Zeichnungsnummer und Sachnummer zielen beide auf "Part Number". An einem Modell stuende die Zeichnungsnummer
    /// deshalb leer da und zeigte als Dateiwert die Bauteilnummer - dort gibt es das Feld gar nicht erst.
    /// </summary>
    [Fact]
    public async Task Zeichnungsnummer_gibt_es_nur_an_Zeichnungen()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var (drawing, asm, ws) = await SetAsync(client);
        using var _ = ws;

        var atDrawing = await client.GetFieldsAsync(drawing);
        var atModel = await client.GetFieldsAsync(asm);

        Assert.Contains(atDrawing, f => f.Key == "zeichnungsnummer");
        Assert.DoesNotContain(atModel, f => f.Key == "zeichnungsnummer");
        Assert.Contains(atModel, f => f.Key == "sachnummer");                 // die Bauteilnummer bleibt
    }
}
