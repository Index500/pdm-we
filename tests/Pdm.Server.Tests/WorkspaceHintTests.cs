using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E13: Hinweise in der Liste, Ansicht "Arbeitsbereich", Merkliste.</summary>
public sealed class WorkspaceHintTests
{
    private const string Alice = "WAGNER\\alice";
    private const string Order = "25031 - Günster";

    private static async Task<(Guid Drawing, Guid Asm)> SetAsync(PdmClient client, TestWorkspace ws, Dictionary<string, string>? props = null)
    {
        var d = ws.Write($"{Order}/06_Zeichnungen/25031.idw", "IDW v1");
        var a = ws.Write($"{Order}/06_Zeichnungen/01_Baugruppe/25031.iam", "ASM v1");
        var r = (await new CheckInBuilder(ws.Root)
            .AddFile(d, CadSystem.Inventor, DocumentKind.Drawing, props)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly, props)
            .AddReference(d, a)
            .ExecuteAsync(client)).Result.Files;
        return (r.Single(f => f.ClientId.EndsWith(".idw")).DocumentId, r.Single(f => f.ClientId.EndsWith(".iam")).DocumentId);
    }

    private static async Task<DocumentHint> HintOf(PdmClient client, Guid id) => (await client.SearchAsync()).Single(d => d.Id == id).Hints;

    [Fact]
    public async Task Zeichnung_bekommt_einen_Hinweis_wenn_die_Baugruppe_neuer_ist()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, asm) = await SetAsync(client, ws);
        Assert.Equal(DocumentHint.None, await HintOf(client, drawing));

        var a = ws.Write($"{Order}/06_Zeichnungen/01_Baugruppe/25031.iam", "ASM v2");
        await new CheckInBuilder(ws.Root).AddFile(a, CadSystem.Inventor, DocumentKind.Assembly).ExecuteAsync(client);

        Assert.Equal(DocumentHint.DrawingOutdated, await HintOf(client, drawing));
        Assert.Equal(DocumentHint.None, await HintOf(client, asm));
        Assert.Equal(DocumentHint.DrawingOutdated, (await client.GetDocumentAsync(drawing)).Summary.Hints);
    }

    [Fact]
    public async Task Ableitung_und_Feld_bekommen_Hinweise()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await client.CreateProjectAsync(new ProjectSaveRequest("25031", "Diagonale Abstützung", "Autohaus Günster"));
        var ok = new Dictionary<string, string> { ["Project"] = "25031", ["BENENNUNG1"] = "Autohaus Günster", ["BENENNUNG2"] = "Diagonale Abstützung" };
        var (drawing, asm) = await SetAsync(client, ws, ok);
        Assert.Equal(DocumentHint.None, await HintOf(client, drawing));                     // Felder stimmen, Konstrukteur zaehlt nicht

        await client.RequestDerivativesAsync([asm], [DerivativeFormat.Step]);
        var work = (await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Step]))!;
        var bytes = "STEP"u8.ToArray();
        var hash = FileHash.Sha256(bytes);
        await client.UploadBlobAsync(hash, bytes);
        await client.CompleteJobAsync(work.JobId, new JobResult(hash, bytes.Length, work.TargetFileName));
        Assert.Equal(DocumentHint.None, await HintOf(client, asm));

        var a = ws.Write($"{Order}/06_Zeichnungen/01_Baugruppe/25031.iam", "ASM v2");
        await new CheckInBuilder(ws.Root).AddFile(a, CadSystem.Inventor, DocumentKind.Assembly,
            new Dictionary<string, string> { ["Project"] = "25031", ["BENENNUNG1"] = "Kunde alt", ["BENENNUNG2"] = "Diagonale Abstützung" }).ExecuteAsync(client);

        Assert.Equal(DocumentHint.DerivativeOutdated | DocumentHint.FieldMismatch, await HintOf(client, asm));
    }

    [Fact]
    public async Task Arbeitsbereich_listet_geaenderte_neue_veraltete_und_fehlende_Dateien()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await SetAsync(client, ws);
        var part = ws.Write($"{Order}/06_Zeichnungen/02_Bauteile/Blech_1000.ipt", "PART v1");
        await new CheckInBuilder(ws.Root).AddFile(part, CadSystem.Inventor, DocumentKind.Part).ExecuteAsync(client);
        var part2 = ws.Write($"{Order}/06_Zeichnungen/02_Bauteile/Blech_1001.ipt", "P2 v1");
        await new CheckInBuilder(ws.Root).AddFile(part2, CadSystem.Inventor, DocumentKind.Part).ExecuteAsync(client);

        // geaendert, nicht eingecheckt (Abnahme)
        var idw = ws.Write($"{Order}/06_Zeichnungen/25031.idw", "IDW v1 + Bemaßung");
        File.SetLastWriteTimeUtc(idw, DateTime.UtcNow.AddMinutes(5));
        // neu, noch nicht im PDM; Inventor-Sicherungen und Sperrdateien zaehlen nicht
        ws.Write($"{Order}/06_Zeichnungen/02_Bauteile/Lasche.ipt", "NEU");
        ws.Write($"{Order}/06_Zeichnungen/OldVersions/25031.0001.idw", "ALT");
        ws.Write($"{Order}/06_Zeichnungen/~$Zeichnungsliste.xlsx", "LOCK");
        ws.Write($"{Order}/05_Informationen/Bilder/IMG_1.jpeg", "JPEG");
        // veraltet: im PDM gibt es Version 2, lokal liegt noch der Inhalt von Version 1
        ws.Write($"{Order}/06_Zeichnungen/02_Bauteile/Blech_1000.ipt", "PART v2");
        await new CheckInBuilder(ws.Root).AddFile(part, CadSystem.Inventor, DocumentKind.Part).ExecuteAsync(client);
        ws.Write($"{Order}/06_Zeichnungen/02_Bauteile/Blech_1000.ipt", "PART v1");
        File.SetLastWriteTimeUtc(part, DateTime.UtcNow.AddDays(-1));
        // fehlt lokal
        File.Delete(part2);
        // Ableitungskopien des Workers und eingecheckte Dateien eines nicht verglichenen Typs zaehlen nicht
        ws.Write($"{Order}/06_Zeichnungen/25031_rev.001.pdf", "PDF");
        var note = ws.Write($"{Order}/06_Zeichnungen/Notiz.txt", "TXT");
        await new CheckInBuilder(ws.Root).AddFile(note, CadSystem.None, DocumentKind.Other).ExecuteAsync(client);

        var scan = await WorkspaceScan.ScanAsync(client, Path.Combine(ws.Root, Order));

        LocalState State(string file) => scan.Single(s => s.FileName == file).State;
        Assert.Equal(LocalState.LocallyChanged, State("25031.idw"));
        Assert.Equal(LocalState.Current, State("25031.iam"));
        Assert.Equal(LocalState.NotInPdm, State("Lasche.ipt"));
        Assert.Equal(LocalState.Outdated, State("Blech_1000.ipt"));
        Assert.Equal(LocalState.MissingLocally, State("Blech_1001.ipt"));
        Assert.Equal(5, scan.Count);                                                       // ohne OldVersions, Sperrdatei, Bild
        Assert.Equal(7, (await WorkspaceScan.ScanAsync(client, Path.Combine(ws.Root, Order), allFiles: true)).Count);   // + Bild, + Notiz (aktuell)
    }

    [Fact]
    public async Task Vormerken_legt_eine_persoenliche_Merkliste_an()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var (drawing, asm) = await SetAsync(alice, ws);

        Assert.Equal(2, await alice.BookmarkAsync([drawing, asm]));
        Assert.Equal(0, await alice.BookmarkAsync([drawing]));

        var list = Assert.Single(await alice.GetCollectionsAsync());
        Assert.Equal(("Merkliste", false, 2), (list.Name, list.Shared, list.Count));
        Assert.Empty(await server.ClientFor("WAGNER\\bob").GetCollectionsAsync());          // persoenlich
    }
}
