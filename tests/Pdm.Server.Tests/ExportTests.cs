using System.IO.Compression;
using Pdm.Client;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Vollstaendiger Export: freigegebene bzw. neueste Staende, Ableitungen genau dieser Version, Hinweise, Ordner und ZIP.</summary>
public sealed class ExportTests : IDisposable
{
    private const string Alice = "WAGNER\\alice";
    private readonly string _target = Path.Combine(Path.GetTempPath(), "pdm-export-" + Guid.NewGuid().ToString("N"));

    public ExportTests() => Directory.CreateDirectory(_target);

    public void Dispose()
    {
        try { Directory.Delete(_target, recursive: true); } catch (IOException) { }
    }

    private sealed record Set(Guid Project, Guid Drawing, Guid Asm, Guid Part1, Guid Part2);

    /// <summary>25031: Zeichnung -> Baugruppe -> zwei Teile, alles freigegeben (Index 001), PDF der Zeichnung fertig.</summary>
    private static async Task<Set> ReleasedSetAsync(PdmTestServer server, PdmClient client, TestWorkspace ws)
    {
        var project = await client.CreateProjectAsync(new ProjectSaveRequest("25031", "Werkstatt", "Autohaus"));
        var d = ws.Write("25031 - Werkstatt/06_Zeichnungen/25031.idw", "IDW");
        var a = ws.Write("25031 - Werkstatt/01_Baugruppe/25031.iam", "ASM");
        var p1 = ws.Write("25031 - Werkstatt/02_Bauteile/Blech_1.ipt", "P1 v1");
        var p2 = ws.Write("25031 - Werkstatt/02_Bauteile/Blech_2.ipt", "P2");
        var r = (await new CheckInBuilder(ws.Root)
            .AddFile(d, CadSystem.Inventor, DocumentKind.Drawing).AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(p1, CadSystem.Inventor, DocumentKind.Part).AddFile(p2, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(d, a).AddReference(a, p1).AddReference(a, p2)
            .AddStructure(a, p1, 1, itemNumber: "1", quantity: 1).AddStructure(a, p2, 2, itemNumber: "2", quantity: 2)
            .ExecuteAsync(client)).Result.Files;
        Guid Id(string name) => r.Single(f => f.ClientId.EndsWith(name)).DocumentId;
        var set = new Set(project.Id, Id("25031.idw"), Id("25031.iam"), Id("Blech_1.ipt"), Id("Blech_2.ipt"));
        await client.ChangeStateAsync(LifecycleAction.Submit, [set.Drawing, set.Asm, set.Part1, set.Part2]);
        await client.ChangeStateAsync(LifecycleAction.Release, [set.Drawing, set.Asm, set.Part1, set.Part2]);

        var worker = server.ClientFor("WAGNER\\cad-pc");
        var work = (await worker.ClaimJobAsync("CAD-PC", [DerivativeFormat.Pdf]))!;
        var bytes = System.Text.Encoding.UTF8.GetBytes("PDF der Zeichnung");
        var hash = FileHash.Sha256(bytes);
        await worker.UploadBlobAsync(hash, bytes);
        await worker.CompleteJobAsync(work.JobId, new JobResult(hash, bytes.Length, work.TargetFileName, "Test"));
        return set;
    }

    [Fact]
    public async Task Freigegebener_Stand_mit_Ableitungen_und_Hinweisen()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var s = await ReleasedSetAsync(server, client, ws);

        // Blech_1 bekommt einen neuen Index in Arbeit (Version 2), dazu ein nie freigegebenes Teil
        await client.ChangeStateAsync(LifecycleAction.Revise, [s.Part1]);
        await new CheckInBuilder(ws.Root).AddFile(ws.Write("25031 - Werkstatt/02_Bauteile/Blech_1.ipt", "P1 v2"), CadSystem.Inventor, DocumentKind.Part).ExecuteAsync(client);
        await new CheckInBuilder(ws.Root).AddFile(ws.Write("25031 - Werkstatt/02_Bauteile/Neu.ipt", "N"), CadSystem.Inventor, DocumentKind.Part).ExecuteAsync(client);

        var released = await client.GetExportPlanAsync(new ExportPlanRequest(s.Project));
        Assert.Equal(4, released.Files.Count);
        Assert.Equal(1, released.Files.Single(f => f.Document.Id == s.Part1).Version);           // freigegebener Stand, nicht Version 2
        Assert.Equal("001", released.Files.Single(f => f.Document.Id == s.Part1).Revision);
        var pdf = Assert.Single(released.Files.Single(f => f.Document.Id == s.Drawing).Derivatives);
        Assert.Equal(DerivativeFormat.Pdf, pdf.Format);
        Assert.True(released.Files.Single(f => f.Document.Id == s.Asm).IsTop);                   // die Zeichnung macht sie nicht zum Unterteil
        Assert.False(released.Files.Single(f => f.Document.Id == s.Part1).IsTop);
        Assert.Contains(released.Notes, n => n.Contains("nie freigegeben") && n.Contains("Neu.ipt"));
        Assert.DoesNotContain(released.Notes, n => n.Contains("exportiert ist"));

        var latest = await client.GetExportPlanAsync(new ExportPlanRequest(s.Project, ExportScope.Latest));
        Assert.Equal(5, latest.Files.Count);
        Assert.Equal(2, latest.Files.Single(f => f.Document.Id == s.Part1).Version);
        Assert.Contains(latest.Notes, n => n.Contains("25031.iam zeigt") && n.Contains("Blech_1.ipt Version 1, exportiert ist Version 2"));
    }

    [Fact]
    public async Task Export_in_Ordner_und_als_ZIP()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var s = await ReleasedSetAsync(server, client, ws);
        var plan = await client.GetExportPlanAsync(new ExportPlanRequest(s.Project));

        var extra = false;
        var folder = await ProjectExport.RunAsync(client, plan, _target, new ExportOptions(), beforePack: root =>
        {
            File.WriteAllText(Path.Combine(root, "Zeichnungsliste.xlsx"), "x");
            extra = true;
            return Task.CompletedTask;
        });

        Assert.True(extra);
        Assert.StartsWith(Path.Combine(_target, "25031 - Werkstatt (freigegeben) "), folder.Path);
        Assert.Equal("P1 v1", File.ReadAllText(Path.Combine(folder.Path, "CAD", "02_Bauteile", "Blech_1.ipt")));
        Assert.True(File.Exists(Path.Combine(folder.Path, "CAD", "01_Baugruppe", "25031.iam")));
        Assert.True(File.Exists(Path.Combine(folder.Path, "Ableitungen", "PDF", plan.Files.Single(f => f.Document.Id == s.Drawing).Derivatives[0].FileName)));
        Assert.True(File.Exists(Path.Combine(folder.Path, "Stücklisten", "Stückliste 25031.xlsx")));
        Assert.True(File.Exists(Path.Combine(folder.Path, "Inhalt.xlsx")));
        Assert.Equal(6, folder.Files);                                                         // 4 CAD + 1 PDF + 1 Stueckliste
        using (var book = new ClosedXML.Excel.XLWorkbook(Path.Combine(folder.Path, "Inhalt.xlsx")))
        {
            var sheet = book.Worksheet("Inhalt");
            Assert.Equal("SHA-256", sheet.Cell(4, 11).GetString());
            Assert.Contains(Enumerable.Range(5, 6), r => sheet.Cell(r, 2).GetString().EndsWith("Blech_1.ipt") && sheet.Cell(r, 4).GetString() == "001");
        }

        // noch einmal am selben Tag: abgelehnt statt ueberschrieben
        await Assert.ThrowsAsync<InvalidOperationException>(() => ProjectExport.RunAsync(client, plan, _target, new ExportOptions()));

        var zipTarget = Path.Combine(_target, "zip");
        Directory.CreateDirectory(zipTarget);
        var zip = await ProjectExport.RunAsync(client, plan, zipTarget, new ExportOptions(Derivatives: false, Boms: false, Zip: true));
        Assert.EndsWith(".zip", zip.Path);
        Assert.Single(Directory.GetFileSystemEntries(zipTarget));                                // nur die ZIP, kein Ordner
        using var archive = ZipFile.OpenRead(zip.Path);
        Assert.Contains(archive.Entries, e => e.FullName.EndsWith("CAD/02_Bauteile/Blech_2.ipt"));
        Assert.Contains(archive.Entries, e => e.FullName.EndsWith("Inhalt.xlsx"));
        Assert.DoesNotContain(archive.Entries, e => e.FullName.Contains("Ableitungen"));
    }
}
