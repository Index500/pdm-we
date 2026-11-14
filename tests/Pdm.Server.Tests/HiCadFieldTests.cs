using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E7: Felder fuer den HiCAD-Plankopf (Szenenattribute) und Planinhalt je Blatt.</summary>
public sealed class HiCadFieldTests
{
    private const string Alice = "WAGNER\\alice";
    private const string Order = "26001 - Günster";

    private static async Task<Guid> SceneAsync(PdmClient client, TestWorkspace ws, Dictionary<string, string>? props = null, string content = "SZA v1")
    {
        var f = ws.Write($"{Order}/06_Zeichnungen/26001.SZA", content);
        var sheets = new List<SheetInfo>
        {
            new(1, "1000", new Dictionary<string, string> { ["_SZNATTRS04"] = "Ansicht" }),
            new(2, "1001"),
        };
        var r = await new CheckInBuilder(ws.Root).AddFile(f, CadSystem.HiCad, DocumentKind.Scene,
            props ?? new Dictionary<string, string> { ["_SZNATTRS05"] = "26001", ["_SZNATTRS04"] = "Layout" }, sheets: sheets).ExecuteAsync(client);
        return r.Result.Files.Single().DocumentId;
    }

    [Fact]
    public async Task Planinhalt_je_Blatt_mit_Wert_aus_der_Datei()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await client.CreateProjectAsync(new ProjectSaveRequest("26001", "Wasserdrehdurchführung", "Autohaus Günster"));
        var id = await SceneAsync(client, ws);

        var fields = await client.GetFieldsAsync(id);
        var p1000 = fields.Single(f => f.Key == "planinhalt@1000");
        var p1001 = fields.Single(f => f.Key == "planinhalt@1001");
        Assert.Equal(("1000", "Ansicht", "Planinhalt · Blatt 1000"), (p1000.Sheet, p1000.FileValue, p1000.Label));
        Assert.Equal("Layout", p1001.FileValue);                                   // ohne Blattattribut: Szenenwert
        Assert.True(fields.Single(f => f.Key == "projektnummer").InSync);           // _SZNATTRS05 = 26001
        Assert.False(fields.Single(f => f.Key == "kunde").InSync);                  // Auftraggeber fehlt in der Szene

        await client.SetFieldsAsync(id, new Dictionary<string, string?> { ["planinhalt"] = "Übersicht", ["planinhalt@1001"] = "Detail A" });
        fields = await client.GetFieldsAsync(id);
        Assert.Equal("Übersicht", fields.Single(f => f.Key == "planinhalt@1000").Value);   // Vorgabe fuer alle Blaetter
        Assert.Equal("Detail A", fields.Single(f => f.Key == "planinhalt@1001").Value);    // eigener Blattwert

        await Assert.ThrowsAsync<PdmClientException>(() => client.SetFieldsAsync(id, new Dictionary<string, string?> { ["projektnummer@1000"] = "x" }));
    }

    [Fact]
    public async Task Plan_fuer_das_HiCAD_Plugin_mit_Szene_Blatt_und_kommendem_Index()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await client.CreateProjectAsync(new ProjectSaveRequest("26001", "Wasserdrehdurchführung", "Autohaus Günster"));
        var id = await SceneAsync(client, ws);
        await client.SetFieldsAsync(id, new Dictionary<string, string?> { ["planinhalt@1001"] = "Detail A" });

        // Explorer (Inventor-Weg) laesst HiCAD-Szenen aus
        var inventor = Assert.Single(await client.GetTransferPlanAsync([id]));
        Assert.False(inventor.Allowed);
        Assert.Contains("HiCAD", inventor.Reason);

        var plan = Assert.Single(await client.GetTransferPlanAsync([id], forSubmit: true, writer: CadSystem.HiCad));
        Assert.True(plan.Allowed);
        string Set(string key) => plan.Values.Single(v => v.Key == key) is var v ? $"{v.PropertySet}|{v.Name}|{v.Value}" : "";
        Assert.Equal("Szene|_SZNATTRS05|26001", Set("projektnummer"));              // auch wenn schon gleich: das Plugin vergleicht selbst
        Assert.Equal("Szene|_SZNATTRS29|Autohaus Günster", Set("kunde"));
        Assert.Equal("Blatt:1001|_SZNATTRS04|Detail A", Set("planinhalt@1001"));
        Assert.DoesNotContain(plan.Values, v => v.Key == "planinhalt@1000");          // kein Wert im PDM: nichts zu schreiben
        Assert.Equal("Szene|_SZNATTRS35|001", Set("index"));                      // Entscheidung 1: dreistellig
        Assert.Equal("Index (kommend)", plan.Values.Single(v => v.Key == "index").Label);
    }

    [Fact]
    public async Task Abweichendes_Feld_in_der_Szene_gibt_einen_Hinweis()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await client.CreateProjectAsync(new ProjectSaveRequest("26001", "Wasserdrehdurchführung", "Autohaus Günster"));
        var id = await SceneAsync(client, ws, new Dictionary<string, string> { ["_SZNATTRS05"] = "26001", ["_SZNATTRS29"] = "Autohaus Günster" });
        Assert.Equal(DocumentHint.None, (await client.SearchAsync()).Single(d => d.Id == id).Hints);

        await client.SetFieldsAsync(id, new Dictionary<string, string?> { ["planinhalt@1000"] = "Neu" });
        Assert.Equal(DocumentHint.FieldMismatch, (await client.SearchAsync()).Single(d => d.Id == id).Hints);
    }
}
