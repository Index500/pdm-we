using Pdm.Client;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E4: Ableitungsauftraege, Worker-Schnittstelle, Automatik bei Freigabe, aktuell/veraltet.</summary>
public sealed class DerivativeTests
{
    private const string Alice = "WAGNER\\alice";
    private static readonly Dictionary<string, string> SheetMetal = new() { ["PDM:SubType"] = "SheetMetal" };

    /// <summary>25031.idw -> 25031.iam -> Blech_1000.ipt (Blechteil).</summary>
    private static CheckInBuilder Set(TestWorkspace ws, string asm = "ASM v1")
    {
        var d = ws.Write("25031/06_Zeichnungen/25031.idw", "IDW v1");
        var a = ws.Write("25031/01_Baugruppe/25031.iam", asm);
        var p = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "PART v1");
        return new CheckInBuilder(ws.Root)
            .AddFile(d, CadSystem.Inventor, DocumentKind.Drawing)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(p, CadSystem.Inventor, DocumentKind.Part, SheetMetal)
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

    private static async Task ReleaseAsync(PdmClient client, params Guid[] ids)
    {
        await client.ChangeStateAsync(LifecycleAction.Submit, ids);
        await client.ChangeStateAsync(LifecycleAction.Release, ids);
    }

    /// <summary>Was ein Worker tut: Ergebnis hochladen und melden.</summary>
    private static async Task CompleteAsync(PdmClient worker, JobWork work, string content)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        var hash = FileHash.Sha256(bytes);
        await worker.UploadBlobAsync(hash, bytes);
        await worker.CompleteJobAsync(work.JobId, new JobResult(hash, bytes.Length, work.TargetFileName, "Inventor Test"));
    }

    [Fact]
    public async Task Freigabe_legt_die_Standardableitungen_an()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, asm, part) = await CheckInAsync(client, Set(ws));

        await ReleaseAsync(client, drawing, asm, part);

        var jobs = await client.GetJobsAsync();
        Assert.All(jobs, j => { Assert.Equal(JobStatus.Queued, j.Status); Assert.Equal(JobTrigger.Release, j.Trigger); });
        Assert.Equal(new[] { DerivativeFormat.Pdf, DerivativeFormat.Dwg }.Order(), jobs.Where(j => j.DocumentId == drawing).Select(j => j.Format).Order());
        Assert.Equal([DerivativeFormat.Step], jobs.Where(j => j.DocumentId == asm).Select(j => j.Format));
        Assert.Equal(new[] { DerivativeFormat.Step, DerivativeFormat.Dxf }.Order(), jobs.Where(j => j.DocumentId == part).Select(j => j.Format).Order());
    }

    [Fact]
    public async Task Automatik_ist_abschaltbar()
    {
        using var server = new PdmTestServer(new Dictionary<string, string> { ["Pdm:Derivatives:OnRelease"] = "false" });
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, asm, part) = await CheckInAsync(client, Set(ws));

        await ReleaseAsync(client, drawing, asm, part);

        Assert.Empty(await client.GetJobsAsync());
    }

    [Fact]
    public async Task Worker_bekommt_Datei_mit_allen_Referenzen_und_meldet_das_Ergebnis()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var worker = server.ClientFor("WAGNER\\cad-pc");
        var (drawing, asm, part) = await CheckInAsync(client, Set(ws));
        await ReleaseAsync(client, drawing, asm, part);

        var work = await worker.ClaimJobAsync("CAD-PC", [DerivativeFormat.Pdf]);

        Assert.NotNull(work);
        Assert.Equal(drawing, work.DocumentId);
        Assert.True(work.Released);
        Assert.Equal("001", work.Revision);
        Assert.Equal("25031_rev.001.pdf", work.TargetFileName);
        Assert.Equal(["25031.idw", "25031.iam", "Blech_1000.ipt"], work.Files.Select(f => f.FileName));
        Assert.True(work.Files[0].IsRoot);
        Assert.Equal([new WorkReference(0, 1), new WorkReference(1, 2)], work.References);
        Assert.Null(await worker.ClaimJobAsync("CAD-PC", [DerivativeFormat.Pdf]));   // der einzige PDF-Auftrag ist vergeben

        await CompleteAsync(worker, work, "%PDF-Test");

        var derivative = Assert.Single(await client.GetDerivativesAsync(drawing));
        Assert.Equal("25031_rev.001.pdf", derivative.FileName);
        Assert.True(derivative.Released);
        Assert.True(derivative.Current);
        var job = (await client.GetJobsAsync(drawing)).Single(j => j.Format == DerivativeFormat.Pdf);
        Assert.Equal(JobStatus.Done, job.Status);
        Assert.Equal("CAD-PC", job.Worker);
        Assert.Equal(derivative.Id, job.DerivativeId);
    }

    [Fact]
    public async Task Entwurf_manuell_und_veraltet_nach_neuer_Version()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (_, asm, _) = await CheckInAsync(client, Set(ws));

        var jobs = await client.RequestDerivativesAsync([asm]);
        var again = await client.RequestDerivativesAsync([asm]);                    // kein doppelter Auftrag
        Assert.Equal(jobs.Single().Id, again.Single().Id);

        var work = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Step]);
        Assert.False(work!.Released);
        Assert.Equal("25031_v1_ENTWURF.stp", work.TargetFileName);
        await CompleteAsync(client, work, "STEP v1");
        Assert.True((await client.GetDerivativesAsync(asm)).Single().Current);

        await new CheckInBuilder(ws.Root).AddFile(ws.Write("25031/01_Baugruppe/25031.iam", "ASM v2"), CadSystem.Inventor, DocumentKind.Assembly).ExecuteAsync(client);

        Assert.False((await client.GetDerivativesAsync(asm)).Single().Current);
    }

    [Fact]
    public async Task Farbige_PDF_je_Projekt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var project = await client.CreateProjectAsync(new ProjectSaveRequest("25031", "Hubjoch", "Autohaus"));
        var (drawing, _, _) = await CheckInAsync(client, Set(ws));

        await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Pdf]);
        Assert.False((await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Pdf]))!.Color);       // Standard: schwarz-weiss

        await client.UpdateProjectAsync(project.Id, new ProjectSaveRequest("25031", "Hubjoch", "Autohaus",
            Attributes: new Dictionary<string, string> { [ProjectSettings.ColorPdf] = "ja" }));
        await new CheckInBuilder(ws.Root).AddFile(ws.Write("25031/06_Zeichnungen/25031.idw", "IDW v2"), CadSystem.Inventor, DocumentKind.Drawing).ExecuteAsync(client);
        await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Pdf]);
        Assert.True((await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Pdf]))!.Color);
        Assert.True(ProjectSettings.IsColorPdf((await client.GetProjectsAsync()).Single().Attributes));
    }

    [Fact]
    public async Task Projekt_bestimmt_die_Formate_bei_Freigabe()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await client.CreateProjectAsync(new ProjectSaveRequest("25031", "Hubjoch", "Autohaus",
            Attributes: new Dictionary<string, string> { [ProjectSettings.ReleaseFormatsKey] = "Pdf,Dxf" }));
        var (drawing, asm, part) = await CheckInAsync(client, Set(ws));

        await ReleaseAsync(client, drawing, asm, part);

        var jobs = await client.GetJobsAsync();
        Assert.Equal([DerivativeFormat.Pdf], jobs.Where(j => j.DocumentId == drawing).Select(j => j.Format));   // kein DWG
        Assert.DoesNotContain(jobs, j => j.DocumentId == asm);                                                   // kein STEP
        Assert.Equal([DerivativeFormat.Dxf], jobs.Where(j => j.DocumentId == part).Select(j => j.Format));

        // "Standard" fuer die Baugruppe: im Projekt nichts eingeschaltet; gezielt STEP geht trotzdem
        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.RequestDerivativesAsync([asm]));
        Assert.Contains(ex.Problem.Details!, d => d.Contains("im Projekt"));
        Assert.Equal(DerivativeFormat.Step, (await client.RequestDerivativesAsync([asm], [DerivativeFormat.Step])).Single().Format);
    }

    [Fact]
    public async Task Projekt_bestimmt_Ablage_und_Fusszeile_des_Workers()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var project = await client.CreateProjectAsync(new ProjectSaveRequest("25031", "Hubjoch", "Autohaus"));
        var (drawing, _, _) = await CheckInAsync(client, Set(ws));

        await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Pdf]);
        var standard = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Pdf]);
        Assert.True(standard!.CopyToOrderFolder);
        Assert.Null(standard.OrderSubfolder);
        Assert.True(standard.PdfFooter);
        await CompleteAsync(client, standard, "PDF");

        // unzulaessiger Unterordner wird abgelehnt
        var bad = await Assert.ThrowsAsync<PdmClientException>(() => client.UpdateProjectAsync(project.Id, new ProjectSaveRequest("25031", "Hubjoch", "Autohaus",
            Attributes: new Dictionary<string, string> { [ProjectSettings.OrderSubfolderKey] = "../Fremd" })));
        Assert.Contains(bad.Problem.Details!, d => d.StartsWith("Ablage:"));

        await client.UpdateProjectAsync(project.Id, new ProjectSaveRequest("25031", "Hubjoch", "Autohaus",
            Attributes: new Dictionary<string, string>
            {
                [ProjectSettings.OrderSubfolderKey] = "08_Fertigung\\{Format}",
                [ProjectSettings.PdfFooterKey] = "nein",
                [ProjectSettings.OrderFolderCopyKey] = "nein",
            }));
        await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Dwg]);
        var work = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Dwg]);
        Assert.False(work!.CopyToOrderFolder);
        Assert.Equal("08_Fertigung/DWG", work.OrderSubfolder);
        Assert.False(work.PdfFooter);
    }

    [Fact]
    public async Task PDF_je_Blatt_entsteht_mit_der_PDF()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, _, _) = await CheckInAsync(client, Set(ws));

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.RequestDerivativesAsync([drawing], [DerivativeFormat.PdfSheets]));
        Assert.Contains(ex.Problem.Details!, d => d.Contains("zusammen mit der PDF"));

        await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Pdf, DerivativeFormat.Dwg]);
        async Task<(string Hash, long Size)> Up(string content) { var b = System.Text.Encoding.UTF8.GetBytes(content); var h = FileHash.Sha256(b); await client.UploadBlobAsync(h, b); return (h, b.Length); }

        // PdfSheets nur zusammen mit einer PDF, nicht mit DWG
        var dwg = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Dwg]);
        var d = await Up("DWG");
        var zipForDwg = await Up("ZIP falsch");
        await Assert.ThrowsAsync<PdmClientException>(() => client.CompleteJobAsync(dwg!.JobId, new JobResult(d.Hash, d.Size, dwg.TargetFileName,
            Extras: [new JobExtra(DerivativeFormat.PdfSheets, zipForDwg.Hash, zipForDwg.Size, "x.zip")])));

        var pdfWork = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Pdf]);
        var pdf = await Up("PDF 2 Seiten");
        var zip = await Up("ZIP 2 PDFs");
        await client.CompleteJobAsync(pdfWork!.JobId, new JobResult(pdf.Hash, pdf.Size, pdfWork.TargetFileName, "Inventor Test",
            Extras: [new JobExtra(DerivativeFormat.PdfSheets, zip.Hash, zip.Size, "25031_v1_ENTWURF_Blaetter.zip")]));

        var derivatives = await client.GetDerivativesAsync(drawing);
        var combined = derivatives.Single(x => x.Format == DerivativeFormat.Pdf);
        var sheets = derivatives.Single(x => x.Format == DerivativeFormat.PdfSheets);
        Assert.True(combined.Current);
        Assert.True(sheets.Current);
        Assert.Equal(("25031_v1_ENTWURF_Blaetter.zip", zip.Hash, 1), (sheets.FileName, sheets.BlobHash, sheets.Version));
        Assert.Equal(pdf.Hash, PdfChoice.Pick((await client.GetDocumentAsync(drawing)).Summary, derivatives, null)!.BlobHash);   // Ansicht zeigt die Gesamt-PDF
    }

    [Fact]
    public async Task Leichte_3D_Ansicht_entsteht_mit_dem_STEP()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, asm, _) = await CheckInAsync(client, Set(ws));

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.RequestDerivativesAsync([asm], [DerivativeFormat.Mesh]));
        Assert.Contains(ex.Problem.Details!, d => d.Contains("zusammen mit dem STEP"));

        async Task<(string Hash, long Size)> Up(string content) { var b = System.Text.Encoding.UTF8.GetBytes(content); var h = FileHash.Sha256(b); await client.UploadBlobAsync(h, b); return (h, b.Length); }
        await client.RequestDerivativesAsync([asm], [DerivativeFormat.Step]);
        await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Pdf]);

        // 3D-Ansicht nur zu einem STEP, nicht zu einer PDF
        var pdfWork = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Pdf]);
        var pdf = await Up("PDF");
        var wrong = await Up("GLB falsch");
        await Assert.ThrowsAsync<PdmClientException>(() => client.CompleteJobAsync(pdfWork!.JobId, new JobResult(pdf.Hash, pdf.Size, pdfWork.TargetFileName,
            Extras: [new JobExtra(DerivativeFormat.Mesh, wrong.Hash, wrong.Size, "x_3D.glb")])));

        var stepWork = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Step]);
        var step = await Up("STEP");
        var glb = await Up("GLB");
        await client.CompleteJobAsync(stepWork!.JobId, new JobResult(step.Hash, step.Size, stepWork.TargetFileName, "Inventor Test",
            Extras: [new JobExtra(DerivativeFormat.Mesh, glb.Hash, glb.Size, "25031_v1_ENTWURF_3D.glb")]));

        var derivatives = await client.GetDerivativesAsync(asm);
        Assert.True(derivatives.Single(d => d.Format == DerivativeFormat.Step).Current);
        var mesh = derivatives.Single(d => d.Format == DerivativeFormat.Mesh);
        Assert.Equal(("25031_v1_ENTWURF_3D.glb", true), (mesh.FileName, mesh.Current));
        Assert.Equal(glb.Hash, ModelChoice.Pick((await client.GetDocumentAsync(asm)).Summary, derivatives, null)!.BlobHash);   // Ansicht nimmt das Netz
    }

    [Fact]
    public async Task Langer_Hinweis_wird_gekuerzt()
    {
        // Probelauf 14.11.2026: DXF-Hinweis mit allen Dateien > 4000 Zeichen -> PostgreSQL lehnte den Abschluss ab (HTTP 500)
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (_, asm, _) = await CheckInAsync(client, Set(ws));
        await client.RequestDerivativesAsync([asm]);
        var work = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Step]);
        var bytes = System.Text.Encoding.UTF8.GetBytes("STEP");
        var hash = FileHash.Sha256(bytes);
        await client.UploadBlobAsync(hash, bytes);

        await client.CompleteJobAsync(work!.JobId, new JobResult(hash, bytes.Length, work.TargetFileName, "HiCAD Test", new string('x', 6000)));

        var job = (await client.GetJobsAsync()).Single(j => j.Id == work.JobId);
        Assert.Equal(JobStatus.Done, job.Status);
        Assert.True(job.Message!.Length <= 4000);
    }

    [Fact]
    public async Task Unpassende_Formate_werden_abgelehnt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, asm, _) = await CheckInAsync(client, Set(ws));

        var step = await Assert.ThrowsAsync<PdmClientException>(() => client.RequestDerivativesAsync([drawing], [DerivativeFormat.Step]));
        var dxf = await Assert.ThrowsAsync<PdmClientException>(() => client.RequestDerivativesAsync([asm], [DerivativeFormat.Dxf]));

        Assert.Equal(PdmProblemCodes.NotSupported, step.Problem.Code);
        Assert.Contains(dxf.Problem.Details!, d => d.Contains("nur für Blechteile"));
        Assert.Empty(await client.GetJobsAsync());
    }

    [Fact]
    public async Task Fehler_mit_Wiederholung_und_endgueltiger_Fehler()
    {
        using var server = new PdmTestServer(new Dictionary<string, string> { ["Pdm:Derivatives:MaxAttempts"] = "2" });
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (_, asm, _) = await CheckInAsync(client, Set(ws));
        await client.RequestDerivativesAsync([asm]);

        var first = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Step]);
        await client.FailJobAsync(first!.JobId, new JobFailure("Inventor-Dialog: Pfad zu lang", Retry: true));
        Assert.Equal(JobStatus.Queued, (await client.GetJobsAsync()).Single().Status);

        var second = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Step]);
        await client.FailJobAsync(second!.JobId, new JobFailure("wieder", Retry: true));

        var job = (await client.GetJobsAsync()).Single();
        Assert.Equal(JobStatus.Failed, job.Status);                                  // 2 Versuche verbraucht
        Assert.Equal(2, job.Attempts);
        Assert.Equal("wieder", job.Message);
    }

    [Fact]
    public async Task Verstummter_Worker_gibt_den_Auftrag_frei()
    {
        using var server = new PdmTestServer(new Dictionary<string, string> { ["Pdm:Derivatives:LeaseMinutes"] = "0", ["Pdm:Derivatives:MaxAttempts"] = "2" });
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (_, asm, _) = await CheckInAsync(client, Set(ws));
        await client.RequestDerivativesAsync([asm]);

        var a = await client.ClaimJobAsync("PC-A", [DerivativeFormat.Step]);          // PC-A meldet sich nie wieder
        await Task.Delay(50);
        var b = await client.ClaimJobAsync("PC-B", [DerivativeFormat.Step]);
        Assert.Equal(a!.JobId, b!.JobId);
        await Task.Delay(50);
        Assert.Null(await client.ClaimJobAsync("PC-C", [DerivativeFormat.Step]));    // nach 2 Versuchen: Fehler statt Endlosschleife

        var job = (await client.GetJobsAsync()).Single();
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Contains("PC-B", job.Message);
    }

    [Fact]
    public async Task Wartender_Auftrag_kann_abgebrochen_werden()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, _, _) = await CheckInAsync(client, Set(ws));
        var jobs = await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Pdf]);

        await client.CancelJobAsync(jobs.Single().Id);

        Assert.Equal(JobStatus.Canceled, (await client.GetJobsAsync()).Single().Status);
        Assert.Null(await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Pdf]));
    }

    [Fact]
    public async Task Fehlgeschlagener_Auftrag_wird_mit_frischen_Versuchen_wiederholt()
    {
        using var server = new PdmTestServer(new Dictionary<string, string> { ["Pdm:Derivatives:MaxAttempts"] = "1" });
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, asm, _) = await CheckInAsync(client, Set(ws));
        await client.RequestDerivativesAsync([asm]);
        var work = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Step]);
        await client.FailJobAsync(work!.JobId, new JobFailure("Lizenz nicht verfügbar", Retry: true));
        var failed = (await client.GetJobsAsync(status: JobStatus.Failed)).Single();
        Assert.Equal(1, failed.Attempts);

        // fertige Auftraege sind nicht wiederholbar, ebenso wartende
        var pdf = (await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Pdf])).Single();
        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.RetryJobsAsync([failed.Id, pdf.Id]));
        Assert.Contains(ex.Problem.Details!, d => d.Contains("25031.idw"));

        var retried = (await client.RetryJobsAsync([failed.Id])).Single();
        Assert.Equal(failed.Id, retried.Id);
        Assert.Equal(JobStatus.Queued, retried.Status);
        Assert.Equal(0, retried.Attempts);
        Assert.Null(retried.Message);
        Assert.Null(retried.Worker);
        Assert.Empty(await client.GetJobsAsync(status: JobStatus.Failed));

        var again = await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Step]);
        Assert.Equal(failed.Id, again!.JobId);
        await CompleteAsync(client, again, "STEP");
        Assert.Equal(JobStatus.Done, (await client.GetJobsAsync(documentId: asm)).Single().Status);
    }

    [Fact]
    public async Task Wiederholen_legt_keinen_doppelten_Auftrag_an()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (drawing, _, _) = await CheckInAsync(client, Set(ws));
        var canceled = (await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Pdf])).Single();
        await client.CancelJobAsync(canceled.Id);
        var fresh = (await client.RequestDerivativesAsync([drawing], [DerivativeFormat.Pdf])).Single();   // inzwischen neu angefordert

        var result = (await client.RetryJobsAsync([canceled.Id])).Single();

        Assert.Equal(fresh.Id, result.Id);
        Assert.Equal("25031.idw", result.FileName);
        Assert.Equal(JobStatus.Canceled, (await client.GetJobsAsync()).Single(j => j.Id == canceled.Id).Status);
    }

    [Fact]
    public async Task Worker_erscheinen_mit_letzter_Meldung_und_aktuellem_Auftrag()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        Assert.Empty(await client.GetWorkersAsync());
        var (_, asm, _) = await CheckInAsync(client, Set(ws));
        await client.RequestDerivativesAsync([asm]);

        Assert.Null(await client.ClaimJobAsync("HiCAD-CAD01", [DerivativeFormat.Pdf], cadSystems: [CadSystem.HiCad]));
        var work = await client.ClaimJobAsync("CAD01", [DerivativeFormat.Step, DerivativeFormat.Pdf]);

        var workers = await client.GetWorkersAsync();
        Assert.Equal(["CAD01", "HiCAD-CAD01"], workers.Select(w => w.Name));
        var inventor = workers[0];
        Assert.Equal([CadSystem.Inventor], inventor.CadSystems);
        Assert.Equal([DerivativeFormat.Step, DerivativeFormat.Pdf], inventor.Formats);
        Assert.Equal("25031.iam (Step)", inventor.CurrentJob);
        Assert.True(DateTime.UtcNow - inventor.LastSeenUtc < TimeSpan.FromMinutes(1));
        Assert.Null(workers[1].CurrentJob);

        await CompleteAsync(client, work!, "STEP");
        Assert.Null((await client.GetWorkersAsync())[0].CurrentJob);
    }
}
