using System.Net;
using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>
/// End-to-End: echte Client-Bibliothek gegen echten Server (SQLite + Dateitresor), echte Dateien.
/// Ablauf wie in Konzept §6 (Check-in mit Referenzbaum, Versionierung, Sperren, Verwendungsnachweis).
/// </summary>
public sealed class CheckInTests
{
    private const string Alice = "WAGNER\\alice";
    private const string Bob = "WAGNER\\bob";

    /// <summary>Kleine "Baugruppe" wie Auftrag 25031: eine .iam mit zwei .ipt.</summary>
    private static (CheckInBuilder Builder, string Asm, string Part1, string Part2) Assembly25031(TestWorkspace ws, string asmContent = "ASM v1", string part1Content = "PART1 v1")
    {
        var asm = ws.Write("25031/01_Baugruppe/25031.iam", asmContent);
        var p1 = ws.Write("25031/02_Bauteile/Blech_1000.ipt", part1Content);
        var p2 = ws.Write("25031/02_Bauteile/Blech_1001.ipt", "PART2 v1");
        var b = new CheckInBuilder(ws.Root)
            .AddFile(asm, CadSystem.Inventor, DocumentKind.Assembly, new Dictionary<string, string> { ["Part Number"] = "25031", ["BENENNUNG2"] = "Diagonale Abstuetzung" })
            .AddFile(p1, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { ["Part Number"] = "Blech_1000" })
            .AddFile(p2, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(asm, p1)
            .AddReference(asm, p2);
        return (b, asm, p1, p2);
    }

    [Fact]
    public async Task NeueBaugruppe_legt_Dokumente_Versionen_und_Referenzen_an()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (builder, _, _, _) = Assembly25031(ws);

        var summary = await builder.ExecuteAsync(client, "Erstanlage");

        Assert.Equal(3, summary.Result.Files.Count);
        Assert.All(summary.Result.Files, f => { Assert.True(f.Created); Assert.True(f.NewVersion); Assert.Equal(1, f.Version); });
        Assert.Equal(3, summary.UploadedFiles);
        Assert.Equal(3, summary.Result.Files.Select(f => f.DocumentNumber).Distinct().Count());
        Assert.All(summary.Result.Files, f => Assert.Matches("^D\\d{6}$", f.DocumentNumber));

        var asm = (await client.SearchAsync("25031.iam")).Single();
        Assert.Equal("25031/01_Baugruppe", asm.FolderPath);
        var detail = await client.GetDocumentAsync(asm.Id);
        var v1 = Assert.Single(detail.Versions);
        Assert.Equal("Erstanlage", v1.Comment);
        Assert.Equal(Alice, v1.CreatedBy);
        Assert.Equal("Diagonale Abstuetzung", v1.Properties["BENENNUNG2"]);
        Assert.Equal(new[] { "Blech_1000.ipt", "Blech_1001.ipt" }, v1.References.Select(r => r.FileName).ToArray());
        Assert.All(v1.References, r => Assert.Equal(1, r.Version));
    }

    [Fact]
    public async Task Unveraenderter_Checkin_erzeugt_keine_Versionen_geaendertes_Teil_genau_eine()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await Assembly25031(ws).Builder.ExecuteAsync(client);

        // Nochmal dasselbe: nichts Neues, nichts hochzuladen
        var again = await Assembly25031(ws).Builder.ExecuteAsync(client);
        Assert.Equal(0, again.NewVersions);
        Assert.Equal(0, again.UploadedFiles);

        // Nur Blech_1000 geaendert -> nur dieses bekommt Version 2
        var changed = await Assembly25031(ws, part1Content: "PART1 v2").Builder.ExecuteAsync(client);
        var newOnes = changed.Result.Files.Where(f => f.NewVersion).ToList();
        var single = Assert.Single(newOnes);
        Assert.EndsWith("Blech_1000.ipt", single.ClientId);
        Assert.Equal(2, single.Version);
        Assert.Equal(1, changed.UploadedFiles);

        // Baugruppe neu gespeichert (Inhalt geaendert) -> referenziert jetzt exakt Blech_1000 v2 ("wie gespeichert")
        var asmSaved = await Assembly25031(ws, asmContent: "ASM v2", part1Content: "PART1 v2").Builder.ExecuteAsync(client);
        var asmResult = asmSaved.Result.Files.Single(f => f.ClientId.EndsWith("25031.iam"));
        Assert.Equal(2, asmResult.Version);
        var detail = await client.GetDocumentAsync(asmResult.DocumentId);
        var v2 = detail.Versions.Single(v => v.Version == 2);
        var v1 = detail.Versions.Single(v => v.Version == 1);
        Assert.Equal(2, v2.References.Single(r => r.FileName == "Blech_1000.ipt").Version);
        Assert.Equal(1, v1.References.Single(r => r.FileName == "Blech_1000.ipt").Version);   // alter Stand bleibt reproduzierbar
    }

    [Fact]
    public async Task Gleicher_Inhalt_wird_nur_einmal_hochgeladen_und_gespeichert()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var a = ws.Write("26001/03_Normteile/DIN 933 - M8 x 25.ipt", "NORMTEIL");
        var b = ws.Write("26002/03_Normteile/DIN 933 - M8 x 25.ipt", "NORMTEIL");

        var summary = await new CheckInBuilder(ws.Root)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Part)
            .AddFile(b, CadSystem.Inventor, DocumentKind.Part)
            .ExecuteAsync(client);

        Assert.Equal(2, summary.NewVersions);
        Assert.Equal(1, summary.UploadedFiles);
        var blobFiles = Directory.EnumerateFiles(server.VaultPath, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + ".tmp")).ToList();
        var blob = Assert.Single(blobFiles);
        Assert.True(File.GetAttributes(blob).HasFlag(FileAttributes.ReadOnly), "Inhalte im Tresor muessen schreibgeschuetzt sein");
    }

    [Fact]
    public async Task Checkin_ohne_hochgeladene_Inhalte_wird_abgelehnt_und_aendert_nichts()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var request = Assembly25031(ws).Builder.BuildRequest();

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.CheckInAsync(request));

        Assert.Equal(HttpStatusCode.Conflict, ex.Status);
        Assert.Equal(PdmProblemCodes.MissingBlobs, ex.Problem.Code);
        Assert.Equal(3, ex.Problem.Details!.Count);
        Assert.Empty(await client.SearchAsync());
    }

    [Fact]
    public async Task Upload_mit_falschem_Hash_wird_abgelehnt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var file = ws.Write("x/a.ipt", "INHALT");
        var wrongHash = new string('a', 64);

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.UploadBlobAsync(wrongHash, file));

        Assert.Equal(PdmProblemCodes.HashMismatch, ex.Problem.Code);
        Assert.Contains(wrongHash, await client.GetMissingBlobsAsync([wrongHash]));
    }

    [Fact]
    public async Task Ungueltige_Referenz_wird_abgelehnt()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);
        var request = new CheckInRequest([
            new CheckInFile("a", "25031", "a.iam", CadSystem.Inventor, DocumentKind.Assembly, new string('b', 64), 1, References: ["fehlt"]),
        ]);

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => client.CheckInAsync(request));

        Assert.Equal(PdmProblemCodes.InvalidRequest, ex.Problem.Code);
        Assert.Contains(ex.Problem.Details!, d => d.Contains("nicht im Check-in enthalten"));
    }

    [Fact]
    public async Task Ausgecheckte_Dokumente_sind_fuer_andere_gesperrt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var bob = server.ClientFor(Bob);
        await Assembly25031(ws).Builder.ExecuteAsync(alice);
        var part = (await alice.SearchAsync("Blech_1000")).Single();

        var locked = await alice.LockAsync(part.Id);
        Assert.Equal(Alice, locked.LockedBy);

        // Bob darf weder einchecken noch Alice' Sperre aufheben
        var checkIn = await Assert.ThrowsAsync<PdmClientException>(() => Assembly25031(ws, part1Content: "Bob").Builder.ExecuteAsync(bob));
        Assert.Equal(PdmProblemCodes.Locked, checkIn.Problem.Code);
        Assert.Contains(checkIn.Problem.Details!, d => d.Contains("Blech_1000.ipt") && d.Contains(Alice));
        var unlock = await Assert.ThrowsAsync<PdmClientException>(() => bob.UnlockAsync(part.Id));
        Assert.Equal(PdmProblemCodes.Locked, unlock.Problem.Code);

        // Alice checkt ein -> Sperre wird automatisch aufgehoben, danach darf Bob
        await Assembly25031(ws, part1Content: "Alice").Builder.ExecuteAsync(alice);
        Assert.Null((await alice.GetDocumentAsync(part.Id)).Summary.LockedBy);
        var bobs = await Assembly25031(ws, part1Content: "Bob").Builder.ExecuteAsync(bob);
        Assert.Equal(3, bobs.Result.Files.Single(f => f.DocumentId == part.Id).Version);
    }

    [Fact]
    public async Task Verwendungsnachweis_findet_die_Baugruppe()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await Assembly25031(ws).Builder.ExecuteAsync(client);
        var part = (await client.SearchAsync("Blech_1001")).Single();

        var usedIn = await client.GetWhereUsedAsync(part.Id);

        var entry = Assert.Single(usedIn);
        Assert.Equal("25031.iam", entry.FileName);
        Assert.Equal(1, entry.ChildVersion);
    }

    [Fact]
    public async Task Download_liefert_exakt_den_eingecheckten_Inhalt()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (builder, asm, _, _) = Assembly25031(ws);
        await builder.ExecuteAsync(client);
        var doc = (await client.SearchAsync("25031.iam")).Single();
        var hash = (await client.GetDocumentAsync(doc.Id)).Versions.Single().BlobHash;

        var target = Path.Combine(ws.Root, "download", "25031.iam");
        await client.DownloadBlobAsync(hash, target);

        Assert.Equal(File.ReadAllText(asm), File.ReadAllText(target));
    }

    [Fact]
    public async Task Nummernkreis_vergibt_auch_bei_gleichzeitigen_Anfragen_jede_Nummer_genau_einmal()
    {
        using var server = new PdmTestServer();
        var client = server.ClientFor(Alice);

        var numbers = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => client.NextNumberAsync("25031")));

        Assert.Equal(30, numbers.Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 30).Select(i => $"25031_{i:00}").OrderBy(x => x), numbers.OrderBy(x => x));
    }

    [Fact]
    public async Task Protokoll_haelt_Checkin_und_Sperren_fest()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        await Assembly25031(ws).Builder.ExecuteAsync(client);
        var part = (await client.SearchAsync("Blech_1000")).Single();
        await client.LockAsync(part.Id);
        await client.UnlockAsync(part.Id);

        var audit = await client.GetAuditAsync(part.Id);

        Assert.Equal(new[] { "Unlock", "Lock", "CheckIn", "ArticleCreated" }, audit.Select(a => a.Action).ToArray());
        Assert.All(audit, a => Assert.Equal(Alice, a.User));
    }

    [Fact]
    public async Task Ohne_Anmeldung_kein_Zugriff()
    {
        using var server = new PdmTestServer();
        var anonymous = server.ClientFor(null);

        var ex = await Assert.ThrowsAsync<PdmClientException>(() => anonymous.SearchAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, ex.Status);
    }
}
