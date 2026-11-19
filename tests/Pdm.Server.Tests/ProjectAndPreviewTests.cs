using Pdm.Client;
using Pdm.Contracts;
using Pdm.Server.Services;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E1 (Projekte + Feld-Mapping) und E2 (Vorschau).</summary>
public sealed class ProjectAndPreviewTests
{
    private const string Alice = "WAGNER\\alice";
    private static readonly byte[] PngA = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
    private static readonly byte[] PngB = [0x89, 0x50, 0x4E, 0x47, 9, 9, 9];

    private sealed class FakePreview(byte[]? png) : IPreviewProvider
    {
        public int Calls { get; private set; }

        public byte[]? TryCreatePng(string filePath) { Calls++; return png; }
    }

    private static ProjectSaveRequest Project25031 => new("25031", "Diagonale Abstützung", "Autohaus Günster");

    [Theory]
    [InlineData("25031 - Autohaus Günster Diagonale Abstützung/06_Zeichnungen/01_Baugruppe", "25031")]
    [InlineData("25031/01_Baugruppe", "25031")]
    [InlineData("240010 Schweißbar div. Blechabwicklungen/06_Zeichnungen", "240010")]
    [InlineData("25031_Schweißbar/x", "25031")]
    [InlineData("Normteile/DIN 933", "NORMTEILE")]
    [InlineData("", null)]
    public void Projektnummer_wird_aus_dem_ersten_Ordner_gelesen(string folder, string? expected) =>
        Assert.Equal(expected, ProjectService.NumberFromFolder(folder));

    [Fact]
    public async Task Neues_Projekt_ordnet_vorhandene_und_spaetere_Dokumente_ueber_den_Ordner_zu()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await new CheckInBuilder(ws.Root)
            .AddFile(ws.Write("25031 - Autohaus Günster/06_Zeichnungen/01_Baugruppe/25031.iam", "ASM"), CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(ws.Write("250311 - Anderer Auftrag/x.ipt", "X"), CadSystem.Inventor, DocumentKind.Part)
            .ExecuteAsync(client);

        var project = await client.CreateProjectAsync(Project25031);

        Assert.Equal(1, project.DocumentCount);   // 250311 gehoert NICHT zu 25031
        await new CheckInBuilder(ws.Root)
            .AddFile(ws.Write("25031 - Autohaus Günster/06_Zeichnungen/02_Bauteile/Blech_1000.ipt", "P"), CadSystem.Inventor, DocumentKind.Part)
            .ExecuteAsync(client);
        var docs = await client.SearchAsync(projectId: project.Id);
        Assert.Equal(new[] { "25031.iam", "Blech_1000.ipt" }.OrderBy(x => x), docs.Select(d => d.FileName).OrderBy(x => x));
        Assert.All(docs, d => Assert.Equal("25031", d.ProjectNumber));
    }

    [Fact]
    public async Task Projektnummer_ist_eindeutig_und_nicht_aenderbar()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var project = await client.CreateProjectAsync(Project25031);

        var duplicate = await Assert.ThrowsAsync<PdmClientException>(() => client.CreateProjectAsync(Project25031 with { Name = "Kopie" }));
        Assert.Equal(PdmProblemCodes.Duplicate, duplicate.Problem.Code);

        var renumber = await Assert.ThrowsAsync<PdmClientException>(() => client.UpdateProjectAsync(project.Id, Project25031 with { Number = "25032" }));
        Assert.Equal(PdmProblemCodes.InvalidRequest, renumber.Problem.Code);

        var updated = await client.UpdateProjectAsync(project.Id, Project25031 with { Customer = "Autohaus Günster GmbH", Status = ProjectStatus.Closed });
        Assert.Equal("Autohaus Günster GmbH", updated.Customer);
        Assert.Equal(ProjectStatus.Closed, updated.Status);
    }

    [Fact]
    public async Task Felder_erben_Projektwerte_und_vergleichen_mit_der_Datei()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await client.CreateProjectAsync(Project25031);
        var result = await new CheckInBuilder(ws.Root)
            .AddFile(ws.Write("25031/01_Baugruppe/25031.iam", "ASM"), CadSystem.Inventor, DocumentKind.Assembly,
                new Dictionary<string, string> { ["Project"] = "25031", ["BENENNUNG1"] = "Autohaus Guenster (alt)" })
            .ExecuteAsync(client);
        var id = result.Result.Files.Single().DocumentId;

        var fields = (await client.GetFieldsAsync(id)).ToDictionary(f => f.Key);

        Assert.Equal("25031", fields["projektnummer"].Value);
        Assert.Equal("Projekt 25031", fields["projektnummer"].Origin);
        Assert.Null(fields["projektnummer"].InventorTarget);               // 0.65.0: ordnet im PDM, steht nicht in der Datei
        Assert.True(fields["auftragsnummer"].InSync);                      // Datei hat dieselbe Nummer im Schriftkopf
        Assert.Equal("Autohaus Günster", fields["kunde"].Value);
        Assert.Equal("Autohaus Guenster (alt)", fields["kunde"].FileValue);
        Assert.False(fields["kunde"].InSync);                              // Datei weicht ab -> muss uebertragen werden
        Assert.Equal("Inventor User Defined Properties|BENENNUNG2", fields["projektbezeichnung"].InventorTarget);
        Assert.False(fields["kunde"].Editable);                            // geerbt, nur im Projekt aenderbar
        Assert.True(fields["benennung"].Editable);
        Assert.Equal("alice", fields["konstrukteur"].Value);                // ohne Domaene, wie Inventor "Designer"
        Assert.Null(fields["index"].Value);                                // noch nie freigegeben
    }

    [Fact]
    public async Task Manuelle_Felder_lassen_sich_nur_in_Arbeit_pflegen()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var id = (await new CheckInBuilder(ws.Root)
            .AddFile(ws.Write("25031/02_Bauteile/Blech_1000.ipt", "P"), CadSystem.Inventor, DocumentKind.Part)
            .ExecuteAsync(client)).Result.Files.Single().DocumentId;

        var after = (await client.SetFieldsAsync(id, new Dictionary<string, string?> { ["benennung"] = "Blech 300x350x6", ["sachnummer"] = "25031_01" }))
            .ToDictionary(f => f.Key);
        Assert.Equal("Blech 300x350x6", after["benennung"].Value);
        Assert.Equal("im PDM eingegeben", after["benennung"].Origin);

        var notManual = await Assert.ThrowsAsync<PdmClientException>(() => client.SetFieldsAsync(id, new Dictionary<string, string?> { ["index"] = "Z" }));
        Assert.Equal(PdmProblemCodes.InvalidRequest, notManual.Problem.Code);

        await client.ChangeStateAsync(LifecycleAction.Submit, [id]);
        await client.ChangeStateAsync(LifecycleAction.Release, [id]);
        var released = (await client.GetFieldsAsync(id)).ToDictionary(f => f.Key);
        Assert.Equal("001", released["index"].Value);
        Assert.Equal("alice", released["freigegebenvon"].Value);
        Assert.False(released["benennung"].Editable);
        var locked = await Assert.ThrowsAsync<PdmClientException>(() => client.SetFieldsAsync(id, new Dictionary<string, string?> { ["benennung"] = "neu" }));
        Assert.Equal(PdmProblemCodes.NotEditable, locked.Problem.Code);
    }

    [Fact]
    public async Task Vorschaubild_wird_beim_Checkin_gespeichert_und_ist_abrufbar()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var provider = new FakePreview(PngA);
        var builder = new CheckInBuilder(ws.Root) { PreviewProvider = provider }
            .AddFile(ws.Write("25031/01_Baugruppe/25031.iam", "ASM"), CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(ws.Write("25031/x.sza", "SZENE"), CadSystem.HiCad, DocumentKind.Scene, previewPng: PngB);   // HiCAD liefert selbst (SnapShot)

        var result = await builder.ExecuteAsync(client);

        Assert.Equal(1, provider.Calls);   // nur fuer die Datei ohne mitgeliefertes Bild
        var asm = result.Result.Files.Single(f => f.ClientId.EndsWith(".iam")).DocumentId;
        var scene = result.Result.Files.Single(f => f.ClientId.EndsWith(".sza")).DocumentId;
        Assert.Equal(PngA, await client.GetPreviewAsync(asm));
        Assert.Equal(PngB, await client.GetPreviewAsync(scene));
        Assert.Equal(PngA, await client.GetPreviewAsync(asm, version: 1));
        Assert.NotNull((await client.SearchAsync("25031.iam")).Single().PreviewHash);
        Assert.NotNull((await client.GetDocumentAsync(asm)).Versions.Single().PreviewHash);
    }

    [Fact]
    public async Task Vorschaubild_kann_fuer_unveraenderte_Dateien_nachgereicht_werden()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var path = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "P");
        var id = (await new CheckInBuilder(ws.Root).AddFile(path, CadSystem.Inventor, DocumentKind.Part).ExecuteAsync(client)).Result.Files.Single().DocumentId;
        Assert.Null(await client.GetPreviewAsync(id));
        await client.ChangeStateAsync(LifecycleAction.Submit, [id]);
        await client.ChangeStateAsync(LifecycleAction.Release, [id]);   // auch freigegebene Stände bekommen ihr Bild

        var again = await new CheckInBuilder(ws.Root) { PreviewProvider = new FakePreview(PngA) }
            .AddFile(path, CadSystem.Inventor, DocumentKind.Part).ExecuteAsync(client);

        Assert.Equal(0, again.NewVersions);
        Assert.Equal(PngA, await client.GetPreviewAsync(id));
    }

    [Fact]
    public async Task Checkin_mit_nicht_hochgeladenem_Vorschaubild_wird_abgelehnt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var builder = new CheckInBuilder(ws.Root) { PreviewProvider = new FakePreview(PngA) }
            .AddFile(ws.Write("25031/a.ipt", "A"), CadSystem.Inventor, DocumentKind.Part);
        var request = builder.BuildRequest();
        var file = request.Files.Single();
        await client.UploadBlobAsync(file.BlobHash, file.ClientId);   // nur der Inhalt, nicht das Bild

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.CheckInAsync(request));

        Assert.Equal(PdmProblemCodes.MissingBlobs, ex.Problem.Code);
        Assert.Equal([file.PreviewHash!], ex.Problem.Details!);
    }
}
