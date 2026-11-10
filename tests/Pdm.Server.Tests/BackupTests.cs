using Microsoft.Extensions.DependencyInjection;
using Pdm.Client;
using Pdm.Contracts;
using Pdm.Server.Hosting;
using Pdm.Server.Services;
using Pdm.Server.Storage;

namespace Pdm.Server.Tests;

/// <summary>Installation I1: Sichern, Wiederherstellen (Umzug), Tresorpruefung, Serverinfo, Wartungsbefehle.</summary>
public sealed class BackupTests : IDisposable
{
    private const string Alice = "WAGNER\\alice";
    private readonly string _target = Path.Combine(Path.GetTempPath(), "pdm-backup-" + Guid.NewGuid().ToString("N"));

    private static async Task<IReadOnlyList<CheckInResultFile>> CheckInAsync(PdmClient client, TestWorkspace ws, string asm = "ASM v1")
    {
        var a = ws.Write("25031/01_Baugruppe/25031.iam", asm);
        var p = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "PART v1");
        var result = await new CheckInBuilder(ws.Root)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(p, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(a, p)
            .ExecuteAsync(client);
        return result.Result.Files;
    }

    private static BackupService Backup(PdmTestServer server, out IServiceScope scope)
    {
        scope = server.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<BackupService>();
    }

    [Fact]
    public async Task Serverinfo_ist_ohne_Anmeldung_abrufbar()
    {
        using var server = new PdmTestServer();

        var info = await server.ClientFor(null).GetServerInfoAsync();

        Assert.Equal(PdmPaths.ProductName, info.Product);
        Assert.Equal(PdmApiInfo.ApiLevel, info.ApiLevel);
        Assert.Equal("SQLite", info.Database);
    }

    [Fact]
    public async Task Sicherung_und_Wiederherstellung_auf_einem_zweiten_Server()
    {
        using var source = new PdmTestServer();
        using var ws = new TestWorkspace();
        var files = await CheckInAsync(source.ClientFor(Alice), ws);
        await CheckInAsync(source.ClientFor(Alice), ws, asm: "ASM v2");          // zweite Version

        var (folder, manifest) = await Backup(source, out var s1).BackupAsync(_target, null, CancellationToken.None);
        s1.Dispose();
        Assert.Equal(2, manifest.Documents);
        Assert.Equal(3, manifest.Blobs);
        Assert.Equal(3, manifest.BlobsCopied);
        Assert.True(File.Exists(Path.Combine(folder, "datenbank.sqlite")));

        // Zweite Sicherung kopiert keinen Inhalt erneut
        await Task.Delay(1100);   // Ordnername hat Sekundenaufloesung
        var (_, again) = await Backup(source, out var s2).BackupAsync(_target, null, CancellationToken.None);
        s2.Dispose();
        Assert.Equal(0, again.BlobsCopied);

        // "Neuer Server": eigene Datenbank und leerer Tresor
        using var target = new PdmTestServer();
        _ = await target.ClientFor(Alice).GetProjectsAsync();                  // Server gestartet, Datenbank angelegt
        var restore = Backup(target, out var s3);
        await Assert.ThrowsAsync<InvalidOperationException>(() => restore.RestoreAsync(folder, force: false, null, CancellationToken.None));
        var check = await restore.RestoreAsync(folder, force: true, null, CancellationToken.None);
        s3.Dispose();

        Assert.True(check.Ok);
        Assert.Equal(3, check.Checked);
        var client = target.ClientFor(Alice);
        var docs = await client.SearchAsync("25031");
        Assert.Equal(2, docs.Count);
        var asm = docs.Single(d => d.FileName == "25031.iam");
        Assert.Equal(2, asm.LatestVersion);
        var path = Path.Combine(target.Root, "download.iam");
        await client.DownloadBlobAsync((await client.GetDocumentAsync(asm.Id)).Versions[0].BlobHash, path);
        Assert.Equal("ASM v2", await File.ReadAllTextAsync(path));
        Assert.Equal(files.Single(f => f.ClientId.EndsWith(".iam")).DocumentNumber, asm.Number);
    }

    [Fact]
    public async Task Pruefung_findet_fehlende_und_beschaedigte_Inhalte()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        await CheckInAsync(server.ClientFor(Alice), ws);
        var svc = Backup(server, out var scope);
        using var _ = scope;
        var vault = scope.ServiceProvider.GetRequiredService<FileSystemBlobStore>();
        Assert.True((await svc.VerifyAsync(full: true, CancellationToken.None)).Ok);

        var blobs = Directory.EnumerateFiles(vault.Root, "*", SearchOption.AllDirectories).Where(f => BlobHash.IsValid(Path.GetFileName(f))).ToList();
        File.SetAttributes(blobs[0], FileAttributes.Normal);
        File.Delete(blobs[0]);
        File.SetAttributes(blobs[1], FileAttributes.Normal);
        await File.WriteAllTextAsync(blobs[1], "manipuliert");

        var quick = await svc.VerifyAsync(full: false, CancellationToken.None);
        var full = await svc.VerifyAsync(full: true, CancellationToken.None);

        Assert.Single(quick.Missing);
        Assert.Empty(quick.Corrupt);                 // ohne Pruefsummen nicht erkennbar
        Assert.Single(full.Missing);
        Assert.Equal(Path.GetFileName(blobs[1]), Assert.Single(full.Corrupt));

        // Eine Sicherung mit fehlendem Inhalt wird abgelehnt statt still unvollstaendig zu sein
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.BackupAsync(_target, null, CancellationToken.None));
    }

    [Fact]
    public void Sicherung_enthaelt_kein_Datenbankpasswort()
    {
        const string json = """{"ConnectionStrings":{"Pdm":"Host=localhost;Port=5432;Database=pdm_we;Username=pdm_app;Password=geheim123"},"Pdm":{"Vault":{"Path":"D:\\PDM\\Tresor"}}}""";

        var cleaned = BackupService.WithoutPassword(json);

        Assert.DoesNotContain("geheim123", cleaned);
        Assert.Contains("pdm_app", cleaned);
        Assert.Contains("Tresor", cleaned);
    }

    [Theory]
    [InlineData(new[] { "backup", @"D:\Sicherung" }, "backup", new[] { @"D:\Sicherung" }, new string[0])]
    [InlineData(new[] { "restore", @"D:\S\x", "--force", "--Pdm:Vault:Path=E:\\T" }, "restore", new[] { @"D:\S\x", "--force" }, new[] { "--Pdm:Vault:Path=E:\\T" })]
    [InlineData(new[] { "--urls=http://*:5189" }, null, new string[0], new[] { "--urls=http://*:5189" })]
    public void Wartungsbefehle_werden_von_Host_Einstellungen_getrennt(string[] args, string? command, string[] commandArgs, string[] hostArgs)
    {
        var (c, ca, ha) = ServerCli.Split(args);

        Assert.Equal(command, c);
        Assert.Equal(commandArgs, ca);
        Assert.Equal(hostArgs, ha);
    }

    public void Dispose()
    {
        if (!Directory.Exists(_target)) return;
        foreach (var f in Directory.EnumerateFiles(_target, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_target, recursive: true);
    }
}
