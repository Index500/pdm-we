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
        Assert.True(fields.Single(f => f.Key == "auftragsnummer").InSync);          // _SZNATTRS05 = 26001 (0.65.0: Auftragsnummer)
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
        Assert.Equal("Szene|_SZNATTRS05|26001", Set("auftragsnummer"));              // auch wenn schon gleich: das Plugin vergleicht selbst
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

        // Felder ohne Ziel in der Szene (Benennung zielt auf ein Teileattribut, Projektbezeichnung hat kein HiCAD-Ziel):
        // kein Abgleich, kein Hinweis (Probelauf 14.11.2026: dauerhaftes ⚠)
        await client.SetFieldsAsync(id, new Dictionary<string, string?> { ["benennung"] = "Halle" });
        var fields = await client.GetFieldsAsync(id);
        Assert.Null(fields.Single(f => f.Key == "benennung").InSync);
        Assert.Null(fields.Single(f => f.Key == "projektbezeichnung").InSync);
        Assert.Equal(DocumentHint.None, (await client.SearchAsync()).Single(d => d.Id == id).Hints);

        await client.SetFieldsAsync(id, new Dictionary<string, string?> { ["planinhalt@1000"] = "Neu" });
        Assert.Equal(DocumentHint.FieldMismatch, (await client.SearchAsync()).Single(d => d.Id == id).Hints);
    }

    [Fact]
    public async Task Indextabelle_mit_den_letzten_drei_Indizes_und_dem_kommenden()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await client.CreateProjectAsync(new ProjectSaveRequest("26001", "Wasserdrehdurchführung", "Autohaus Günster"));
        var id = await SceneAsync(client, ws);
        var today = DateTime.Now.ToString("dd.MM.yyyy");

        async Task<string[]> RowsAsync(bool forSubmit, string? note = null)
        {
            var plan = Assert.Single(await client.GetTransferPlanAsync([id], forSubmit: forSubmit, writer: CadSystem.HiCad, changeNote: note));
            var table = plan.Values.Where(v => RevisionTable.IsKey(v.Key, out _)).ToList();
            Assert.Equal(12, table.Count);                                              // 3 Zeilen x 4 Spalten, immer vollstaendig
            Assert.All(table, v => Assert.Equal(HiCadTarget.Scene, v.PropertySet));
            return new[] { "A", "B", "C" }.Select(r => string.Join("|", Enumerable.Range(1, 4)
                .Select(c => table.Single(v => v.Key == $"indextabelle.{r}.{c}").Value))).ToArray();
        }

        async Task ReleaseAsync(int n, string? note)
        {
            var file = ws.Write($"{Order}/06_Zeichnungen/26001.SZA", "SZA Stand " + n);
            await new CheckInBuilder(ws.Root).AddFile(file, CadSystem.HiCad, DocumentKind.Scene,
                new Dictionary<string, string>()).ExecuteAsync(client);
            await client.ChangeStateAsync(LifecycleAction.Submit, [id], changeNote: note);
            await client.ChangeStateAsync(LifecycleAction.Release, [id]);
            await client.ChangeStateAsync(LifecycleAction.Revise, [id]);
        }

        // vor der ersten Freigabe: nur der kommende Index, ohne Text = "Erstausgabe"
        Assert.Equal([$"001|{today}|Erstausgabe|alice", "|||", "|||"], await RowsAsync(forSubmit: true));
        Assert.Equal(["|||", "|||", "|||"], await RowsAsync(forSubmit: false));       // in Arbeit ohne Freigabe: leer

        await ReleaseAsync(1, null);
        await ReleaseAsync(2, "Bohrung Ø12 statt Ø10");
        Assert.Equal([$"001|{today}|Erstausgabe|alice", $"002|{today}|Bohrung Ø12 statt Ø10|alice", "|||"], await RowsAsync(forSubmit: false));
        Assert.Equal("Bohrung Ø12 statt Ø10", (await client.GetDocumentAsync(id)).Versions.First(v => v.ReleasedRevision == "002").ChangeNote);

        // vierter Index: die aelteste Zeile faellt heraus, der neueste steht oben (C)
        await ReleaseAsync(3, "Blatt 1001 ergänzt");
        string[] expected = [$"002|{today}|Bohrung Ø12 statt Ø10|alice", $"003|{today}|Blatt 1001 ergänzt|alice", $"004|{today}|Maße korrigiert|alice"];
        Assert.Equal(expected, await RowsAsync(forSubmit: true, note: "Maße korrigiert"));

        // in Pruefung: der eingereichte Index gehoert dazu (sonst meldet das Plugin eine Abweichung zur Datei)
        var file = ws.Write($"{Order}/06_Zeichnungen/26001.SZA", "SZA Stand 4");
        await new CheckInBuilder(ws.Root).AddFile(file, CadSystem.HiCad, DocumentKind.Scene, new Dictionary<string, string>()).ExecuteAsync(client);
        await client.ChangeStateAsync(LifecycleAction.Submit, [id], changeNote: "Maße korrigiert");
        Assert.Equal(expected, await RowsAsync(forSubmit: false));
    }

    [Fact]
    public void Map_fuer_das_PDM_liest_den_Massstab_aus_dem_PDM_Attribut()
    {
        // Ausschnitt aus C:\HiCAD\sys\SchrFe_ausAttr.dat (Probelauf 14.11.2026: Massstab 1:75 wurde ueber die API zu 1:1)
        const string map = "#  Zuordnung der Szenen- oder Koerperattribute zu\r\n"
                           + "  1  s     _SZNATTRS04   Planinhalt\r\n  1  s     $MASSSTAB     Masstab1\r\n  1  s     _SZNATTRS35   Index\r\n";
        var pdm = HiCadTitleBlockMap.WithPdmScale(map);
        Assert.Contains("  1  s     PDM_MASSSTAB     Masstab1\r\n", pdm);
        Assert.DoesNotContain("$MASSSTAB", pdm);
        Assert.Equal(map.Replace("$MASSSTAB", "PDM_MASSSTAB"), pdm);       // alle anderen Zeilen unveraendert
    }
}
