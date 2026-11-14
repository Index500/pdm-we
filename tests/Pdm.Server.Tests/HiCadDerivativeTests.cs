using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>E7: Ableitungen aus HiCAD-Szenen - erzeugt vom HiCAD-Plugin, nicht vom Inventor-Worker.</summary>
public sealed class HiCadDerivativeTests
{
    private const string Alice = "WAGNER\\alice";
    private static readonly DerivativeFormat[] All = [DerivativeFormat.Pdf, DerivativeFormat.Dwg, DerivativeFormat.Step, DerivativeFormat.Dxf];

    private static async Task<Guid> SceneAsync(PdmClient client, TestWorkspace ws)
    {
        var f = ws.Write("26099 - Test/06_Zeichnungen/TAXI_NAGEL.SZA", "SZA v1");
        return (await new CheckInBuilder(ws.Root).AddFile(f, CadSystem.HiCad, DocumentKind.Scene).ExecuteAsync(client)).Result.Files.Single().DocumentId;
    }

    [Fact]
    public async Task Szene_bekommt_PDF_DWG_und_STEP_und_nur_das_Plugin_holt_sie_ab()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var scene = await SceneAsync(client, ws);

        var jobs = await client.RequestDerivativesAsync([scene]);
        Assert.Equal([DerivativeFormat.Pdf, DerivativeFormat.Dwg, DerivativeFormat.Step], jobs.Select(j => j.Format).Order().ToArray());
        await Assert.ThrowsAsync<PdmClientException>(() => client.RequestDerivativesAsync([scene], [DerivativeFormat.Dxf]));

        Assert.Null(await client.ClaimJobAsync("CAD-PC", All));                                     // Inventor-Worker (alt, ohne Angabe)
        Assert.Null(await client.ClaimJobAsync("CAD-PC", All, cadSystems: [CadSystem.Inventor]));
        var work = await client.ClaimJobAsync("HiCAD-CAD-PC", [DerivativeFormat.Pdf], cadSystems: [CadSystem.HiCad]);
        Assert.NotNull(work);
        Assert.Equal(("TAXI_NAGEL.SZA", "TAXI_NAGEL_v1_ENTWURF.pdf"), (work.FileName, work.TargetFileName));
        Assert.Single(work.Files);
    }

    [Fact]
    public async Task Freigabe_einer_Szene_legt_die_Auftraege_an()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var scene = await SceneAsync(client, ws);
        await client.ChangeStateAsync(LifecycleAction.Submit, [scene]);
        await client.ChangeStateAsync(LifecycleAction.Release, [scene]);

        var jobs = await client.GetJobsAsync(scene);
        Assert.Equal(3, jobs.Count);
        Assert.All(jobs, j => Assert.Equal((JobTrigger.Release, JobStatus.Queued), (j.Trigger, j.Status)));
        var work = await client.ClaimJobAsync("HiCAD-CAD-PC", [DerivativeFormat.Step], cadSystems: [CadSystem.HiCad]);
        Assert.Equal("TAXI_NAGEL_rev.001.stp", work!.TargetFileName);
    }

    [Fact]
    public async Task Szene_mit_Blechteilen_bekommt_DXF_Abwicklungen()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var f = ws.Write("25030 - Test/06_Zeichnungen/25030.SZA", "SZA mit Blech");
        var scene = (await new CheckInBuilder(ws.Root)
            .AddFile(f, CadSystem.HiCad, DocumentKind.Scene, new Dictionary<string, string> { [PdmPropertyNames.SheetMetalCount] = "3" })
            .ExecuteAsync(client)).Result.Files.Single().DocumentId;

        var jobs = await client.RequestDerivativesAsync([scene]);                                  // Standard: mit DXF
        Assert.Contains(DerivativeFormat.Dxf, jobs.Select(j => j.Format));
        var work = await client.ClaimJobAsync("HiCAD-CAD-PC", [DerivativeFormat.Dxf], cadSystems: [CadSystem.HiCad]);
        Assert.Equal("25030_v1_ENTWURF.dxf", work!.TargetFileName);
        Assert.Null(await client.ClaimJobAsync("CAD-PC", [DerivativeFormat.Dxf], cadSystems: [CadSystem.Inventor]));   // nicht der Inventor-Worker
    }
}
