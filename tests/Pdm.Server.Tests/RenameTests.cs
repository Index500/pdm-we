using Pdm.Client;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Umbenennen und Verschieben mit Historie: im PDM, fuer Ableitungen alter Staende und auf dem Arbeitsplatz.</summary>
public sealed class RenameTests
{
    private const string Alice = "WAGNER\\alice";
    private const string Bob = "WAGNER\\bob";

    private static async Task<(Guid Asm, Guid Part)> CheckInAsync(PdmClient client, TestWorkspace ws)
    {
        var a = ws.Write("25031/01_Baugruppe/25031.iam", "ASM v1");
        var p = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "PART v1");
        var r = (await new CheckInBuilder(ws.Root)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(p, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(a, p)
            .AddStructure(a, p, 2, itemNumber: "1", quantity: 2)
            .ExecuteAsync(client)).Result.Files;
        return (r.Single(f => f.ClientId.EndsWith("25031.iam")).DocumentId, r.Single(f => f.ClientId.EndsWith("Blech_1000.ipt")).DocumentId);
    }

    [Fact]
    public async Task Umbenennen_legt_neue_Version_an_und_alte_Staende_behalten_ihren_Namen()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var worker = server.ClientFor("WAGNER\\cad-pc");
        var (asm, part) = await CheckInAsync(client, ws);

        var plan = await client.RenameAsync(new RenameRequest(part, "25031/03_Bleche", "Seitenblech.ipt", DryRun: true));
        Assert.Null(plan.NewVersion);
        Assert.Equal("Blech_1000.ipt", (await client.GetDocumentAsync(part)).Summary.FileName);   // nur geprueft
        var parent = Assert.Single(plan.Parents);
        Assert.Equal(asm, parent.DocumentId);
        Assert.Equal(1, parent.Version);

        var done = await client.RenameAsync(new RenameRequest(part, "25031/03_Bleche", "Seitenblech.ipt"));
        Assert.Equal(2, done.NewVersion);
        var detail = await client.GetDocumentAsync(part);
        Assert.Equal("25031/03_Bleche", detail.Summary.FolderPath);
        Assert.Equal("Seitenblech.ipt", detail.Summary.FileName);
        Assert.Equal(2, detail.Summary.LatestVersion);
        Assert.Equal(detail.Versions[1].BlobHash, detail.Versions[0].BlobHash);              // gleicher Inhalt
        Assert.Contains("Blech_1000.ipt → 25031/03_Bleche/Seitenblech.ipt", detail.Versions[0].Comment);
        Assert.Single(await client.SearchAsync("Seitenblech"));
        Assert.Empty(await client.SearchAsync("Blech_1000"));
        Assert.Contains(await client.GetAuditAsync(part), a => a.Action == "Rename");

        // die Baugruppe (noch Version 1) findet ihr Teil in der Ableitung unter dem alten Namen
        await client.RequestDerivativesAsync([asm], [DerivativeFormat.Step]);
        var work = (await worker.ClaimJobAsync("CAD-PC", [DerivativeFormat.Step]))!;
        Assert.Equal(["25031.iam", "Blech_1000.ipt"], work.Files.Select(f => f.FileName));
        Assert.Equal("25031/02_Bauteile", work.Files[1].FolderPath);

        // nach dem Nachziehen der Referenz (neue Baugruppenversion) unter dem neuen
        var a2 = ws.Write("25031/01_Baugruppe/25031.iam", "ASM v2");
        var p2 = ws.Write("25031/03_Bleche/Seitenblech.ipt", "PART v1");
        var again = await new CheckInBuilder(ws.Root)
            .AddFile(a2, CadSystem.Inventor, DocumentKind.Assembly).AddFile(p2, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(a2, p2).ExecuteAsync(client);
        Assert.Equal(part, again.Result.Files.Single(f => f.ClientId.EndsWith("Seitenblech.ipt")).DocumentId);
        Assert.False(again.Result.Files.Single(f => f.DocumentId == part).NewVersion);
        await client.RequestDerivativesAsync([asm], [DerivativeFormat.Step]);
        var work2 = (await worker.ClaimJobAsync("CAD-PC", [DerivativeFormat.Step]))!;
        Assert.Equal(["25031.iam", "Seitenblech.ipt"], work2.Files.Select(f => f.FileName));
        Assert.Equal(2, work2.Files[1].Version);
    }

    [Fact]
    public async Task Umbenannte_Baugruppe_behaelt_Struktur_und_Referenzen()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (asm, part) = await CheckInAsync(client, ws);

        var done = await client.RenameAsync(new RenameRequest(asm, "25031/01_Baugruppe", "Gestell.iam"));

        Assert.Empty(done.Parents);
        var structure = await client.GetStructureAsync(asm);
        Assert.Contains(structure, n => n.Document?.Id == part);
        var used = Assert.Single(await client.GetWhereUsedAsync(part));
        Assert.Equal("Gestell.iam", used.FileName);
        Assert.Equal(2, used.ParentVersion);
    }

    [Fact]
    public async Task Umbenennen_wird_abgelehnt_wenn_es_Freigegebenes_oder_Fremdes_trifft()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var bob = server.ClientFor(Bob);
        var (asm, part) = await CheckInAsync(client, ws);
        var other = (await new CheckInBuilder(ws.Root).AddFile(ws.Write("25031/02_Bauteile/Blech_1001.ipt", "P2"), CadSystem.Inventor, DocumentKind.Part)
            .ExecuteAsync(client)).Result.Files.Single().DocumentId;

        async Task<string> Code(Guid id, string folder, string name, PdmClient? c = null) =>
            (await Assert.ThrowsAsync<PdmClientException>(() => (c ?? client).RenameAsync(new RenameRequest(id, folder, name, DryRun: true)))).Problem.Code;

        await Code(part, "25031/02_Bauteile", "Blech.iam");                          // andere Endung
        await Code(part, "26001 - Anderer Auftrag", "Blech_1000.ipt");               // anderer Auftrag
        await Code(part, "25031/02_Bauteile", "Bl:ech.ipt");                         // ungueltiges Zeichen
        Assert.Equal(PdmProblemCodes.Duplicate, await Code(part, "25031/02_Bauteile", "blech_1001.ipt"));

        await bob.LockAsync(part);
        Assert.Equal(PdmProblemCodes.Locked, await Code(part, "25031/02_Bauteile", "Neu.ipt"));
        await bob.UnlockAsync(part);

        // Baugruppe freigegeben, Teil wieder in Arbeit: die Referenz in der freigegebenen Baugruppe laesst sich nicht nachziehen
        await client.ChangeStateAsync(LifecycleAction.Submit, [asm, part]);
        await client.ChangeStateAsync(LifecycleAction.Release, [asm, part]);
        Assert.Equal(PdmProblemCodes.NotEditable, await Code(part, "25031/02_Bauteile", "Neu.ipt"));
        await client.ChangeStateAsync(LifecycleAction.Revise, [part]);
        var blocked = await Assert.ThrowsAsync<PdmClientException>(() => client.RenameAsync(new RenameRequest(part, "25031/02_Bauteile", "Neu.ipt", DryRun: true)));
        Assert.Equal(PdmProblemCodes.InUse, blocked.Problem.Code);
        Assert.Contains(blocked.Problem.Details!, d => d.Contains("25031.iam"));

        // Gross-/Kleinschreibung allein ist erlaubt
        var caseOnly = await client.RenameAsync(new RenameRequest(other, "25031/02_Bauteile", "BLECH_1001.ipt"));
        Assert.Equal(2, caseOnly.NewVersion);
    }

    // ---------------------------------------------------------------- Ablauf auf dem Arbeitsplatz

    [Fact]
    public async Task Arbeitsplatz_verschiebt_Datei_zieht_Referenz_nach_und_checkt_die_Baugruppe_ein()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var inventor = new TextInventor();
        var asmPath = ws.Write("25031/01_Baugruppe/25031.iam", "ASM");
        var partPath = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "PART");
        TextInventor.SetReferences(asmPath, partPath);
        var first = await WorkspaceCheckIn.Prepare(ws.Root, [asmPath], source: inventor, previews: NoPreviews.Instance).Builder.ExecuteAsync(client);
        var part = first.Result.Files.Single(f => f.ClientId.EndsWith("Blech_1000.ipt")).DocumentId;

        var plan = await DocumentRename.PreviewAsync(client, part, "25031/03_Bleche", "Seitenblech.ipt");
        var outcome = await DocumentRename.RunAsync(client, plan, roots: [ws.Root], replacer: inventor, source: inventor, previews: NoPreviews.Instance);

        var newPath = Path.Combine(ws.Root, "25031", "03_Bleche", "Seitenblech.ipt");
        Assert.Equal(newPath, outcome.NewPath);
        Assert.True(File.Exists(newPath));
        Assert.False(File.Exists(partPath));
        Assert.Equal([newPath], TextInventor.References(asmPath));
        Assert.Empty(outcome.Notes);
        Assert.Equal(1, outcome.CheckIn!.NewVersions);                       // nur die Baugruppe, das Teil ist unveraendert
        var used = Assert.Single(await client.GetWhereUsedAsync(part));
        Assert.Equal(2, used.ParentVersion);
        Assert.Equal(2, used.ChildVersion);                                  // neue Baugruppenversion -> Teil unter neuem Namen
    }

    [Fact]
    public async Task Arbeitsplatz_dreht_alles_zurueck_wenn_der_Server_ablehnt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var inventor = new TextInventor();
        var asmPath = ws.Write("25031/01_Baugruppe/25031.iam", "ASM");
        var partPath = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "PART");
        TextInventor.SetReferences(asmPath, partPath);
        var first = await WorkspaceCheckIn.Prepare(ws.Root, [asmPath], source: inventor, previews: NoPreviews.Instance).Builder.ExecuteAsync(client);
        var part = first.Result.Files.Single(f => f.ClientId.EndsWith("Blech_1000.ipt")).DocumentId;
        var asmBefore = File.ReadAllText(asmPath);

        var plan = await DocumentRename.PreviewAsync(client, part, "25031/02_Bauteile", "Neu.ipt");
        await server.ClientFor(Bob).LockAsync(part);                         // zwischen Pruefen und Ausfuehren

        await Assert.ThrowsAsync<PdmClientException>(() => DocumentRename.RunAsync(client, plan, roots: [ws.Root], replacer: inventor, source: inventor, previews: NoPreviews.Instance));
        Assert.True(File.Exists(partPath));
        Assert.False(File.Exists(Path.Combine(ws.Root, "25031", "02_Bauteile", "Neu.ipt")));
        Assert.Equal(asmBefore, File.ReadAllText(asmPath));
        Assert.Equal("Blech_1000.ipt", (await client.GetDocumentAsync(part)).Summary.FileName);
    }

    [Fact]
    public async Task Arbeitsplatz_lehnt_lokal_geaenderte_Datei_ab()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var partPath = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "PART");
        var part = (await new CheckInBuilder(ws.Root).AddFile(partPath, CadSystem.Inventor, DocumentKind.Part).ExecuteAsync(client)).Result.Files.Single().DocumentId;
        File.WriteAllText(partPath, "PART geaendert");

        var plan = await DocumentRename.PreviewAsync(client, part, "25031/02_Bauteile", "Neu.ipt");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DocumentRename.RunAsync(client, plan, roots: [ws.Root], replacer: new TextInventor(), previews: NoPreviews.Instance));
        Assert.Contains("zuerst einchecken", ex.Message);
        Assert.True(File.Exists(partPath));
    }


    /// <summary>
    /// 0.72.0: Aus einem Auftragsteil wird ein Wiederholteil, indem es in den Ordner „Wiederholteile“ wandert - mit
    /// Nummer, Versionen und Verwendern. Dort gehoert es keinem Auftrag mehr; zurueck im Auftrag bekommt es dessen
    /// Projekt wieder. In einen fremden Auftrag bleibt Verschieben verboten.
    /// </summary>
    [Fact]
    public async Task Verschieben_in_die_Wiederholteile_loest_das_Teil_vom_Auftrag()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await client.CreateProjectAsync(new ProjectSaveRequest("25031", "Hubjoch", "Autohaus"));
        var (asm, part) = await CheckInAsync(client, ws);
        var before = await client.GetDocumentAsync(part);
        Assert.Equal("25031", before.Summary.ProjectNumber);

        var moved = await client.RenameAsync(new RenameRequest(part, "Wiederholteile", "Fussplatte.ipt"));
        Assert.Equal(2, moved.NewVersion);
        var detail = await client.GetDocumentAsync(part);
        Assert.Equal("Wiederholteile", detail.Summary.FolderPath);
        Assert.Equal(before.Summary.Number, detail.Summary.Number);          // dieselbe Nummer, derselbe Artikel
        Assert.Equal(before.Summary.ArticleNumber, detail.Summary.ArticleNumber);
        Assert.Null(detail.Summary.ProjectId);
        Assert.Null(detail.Summary.ProjectNumber);

        // Die Baugruppe des Auftrags haengt weiter daran - ueber den Auftrag hinweg
        Assert.Contains(await client.GetWhereUsedAsync(part), w => w.DocumentId == asm);
        Assert.Single(await client.SearchAsync(new DocumentFilter(Folder: "Wiederholteile")));

        // zurueck in den Auftrag: Projekt wieder da
        await client.RenameAsync(new RenameRequest(part, "25031/02_Bauteile", "Fussplatte.ipt"));
        Assert.Equal("25031", (await client.GetDocumentAsync(part)).Summary.ProjectNumber);

        // in einen fremden Auftrag bleibt es verboten
        var bad = await Assert.ThrowsAsync<PdmClientException>(() => client.RenameAsync(new RenameRequest(part, "26012/02_Bauteile", "Fussplatte.ipt")));
        Assert.Contains("Auftragsordner", bad.Problem.Message);
    }
}
