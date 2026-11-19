using System.IO.Compression;
using System.Text.Json;
using Pdm.Setup;

namespace Pdm.Setup.Tests;

/// <summary>Setup (Erweiterungsplan §9): Ablauf als Probeinstallation, Einstellungen, Deinstallation, Kommandozeile.</summary>
public sealed class SetupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pdm-setup-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = new();

    private string FakePayload(params string[] folders)
    {
        Directory.CreateDirectory(_root);
        var zip = Path.Combine(_root, $"payload-{Guid.NewGuid():N}.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var folder in folders)
        {
            var exe = folder switch { "server" => "PdmServer.exe", "worker" => "PdmWorker.exe", _ => "PdmExplorer.exe" };
            using (var w = new StreamWriter(archive.CreateEntry($"{folder}/{exe}").Open())) w.Write("exe " + folder);
            using (var w = new StreamWriter(archive.CreateEntry($"{folder}/runtimes/win-x64/native/x.dll").Open())) w.Write("dll");
        }
        return zip;
    }

    private SetupOptions Sandbox(SetupMode mode) => SetupCommandLine.Parse([$"/sandbox={_root}", $"/mode={mode}"]).Options;

    [Fact]
    public void Server_Programmordner_ohne_dll_gilt_als_unvollstaendig()
    {
        // 14.11.2026: altes Setup 0.5.0 brach ab, PdmServer.exe blieb stehen, PdmServer.dll fehlte -> Sicherung schlug fehl
        var o = Sandbox(SetupMode.Complete);
        Directory.CreateDirectory(o.ServerProgramDirectory);
        Assert.False(o.ServerProgramComplete);
        File.WriteAllText(o.ServerExe, "exe");
        Assert.False(o.ServerProgramComplete);
        File.WriteAllText(Path.Combine(o.ServerProgramDirectory, "PdmServer.dll"), "dll");
        Assert.True(o.ServerProgramComplete);
    }

    [Fact]
    public void Abgebrochenes_Update_nutzt_alte_Sicherung_nur_wenn_der_Server_seitdem_nicht_lief()
    {
        var backups = Path.Combine(_root, "Sicherungen", "vor-update");
        var logs = Path.Combine(_root, "logs");
        var backup = Directory.CreateDirectory(Path.Combine(backups, "20261111-052406")).FullName;
        Directory.CreateDirectory(logs);
        var marker = Path.Combine(backup, "sicherung.json");
        File.WriteAllText(marker, "{}");
        File.SetLastWriteTime(marker, DateTime.Now.AddHours(-42));         // aelter als ein Tag
        var serverLog = Path.Combine(logs, "server-20261111.log");
        File.WriteAllText(serverLog, "Dienst angehalten");
        File.SetLastWriteTime(serverLog, DateTime.Now.AddHours(-42).AddSeconds(1));
        File.WriteAllText(Path.Combine(logs, "setup-20261111-052422.log"), "Setup jünger, zählt nicht");

        Assert.Equal(backup, Installer.BackupAfterLastServerRun(backups, logs));

        File.SetLastWriteTime(serverLog, DateTime.Now.AddHours(-1));          // Server lief nach der Sicherung
        Assert.Null(Installer.BackupAfterLastServerRun(backups, logs));
        Assert.Null(Installer.BackupAfterLastServerRun(Path.Combine(_root, "fehlt"), logs));
    }

    [Fact]
    public async Task Probeinstallation_Server_und_Arbeitsplatz()
    {
        var o = Sandbox(SetupMode.Complete);
        var sys = new SandboxSystem(_log.Add);

        await new Installer(o, sys, _log.Add, FakePayload("server", "explorer")).InstallAsync(CancellationToken.None);

        Assert.True(File.Exists(o.ServerExe));
        Assert.True(File.Exists(Path.Combine(o.ServerProgramDirectory, "runtimes", "win-x64", "native", "x.dll")));
        Assert.True(File.Exists(o.ExplorerExe));
        Assert.True(Directory.Exists(o.VaultDirectory));

        using var server = JsonDocument.Parse(File.ReadAllText(o.ServerConfigFile));
        var pdm = server.RootElement.GetProperty("Pdm");
        Assert.Equal("Sqlite", pdm.GetProperty("Database").GetProperty("Provider").GetString());
        Assert.Equal(o.VaultDirectory, pdm.GetProperty("Vault").GetProperty("Path").GetString());
        Assert.Equal("http://*:5189", pdm.GetProperty("Server").GetProperty("Urls").GetString());
        Assert.Contains("pdm.db", server.RootElement.GetProperty("ConnectionStrings").GetProperty("Pdm").GetString());

        using var client = JsonDocument.Parse(File.ReadAllText(o.ClientConfigFile));
        Assert.Equal("http://localhost:5189/", client.RootElement.GetProperty("Server").GetString());

        // Reihenfolge: Dienst vor den Ordnerrechten (virtuelles Konto existiert erst danach), Start zuletzt
        var create = sys.Actions.FindIndex(a => a.StartsWith("Dienst anlegen"));
        var grant = sys.Actions.FindIndex(a => a.StartsWith("Rechte"));
        var start = sys.Actions.FindIndex(a => a.StartsWith("Dienst starten"));
        Assert.True(create >= 0 && create < grant && grant < start);
        Assert.Contains(sys.Actions, a => a.StartsWith("Firewall: PDM W+E Server, Port 5189"));
        Assert.Contains(sys.Actions, a => a.StartsWith("Datei schützen") && a.EndsWith("server.json"));
        Assert.Contains(sys.Actions, a => a.Contains("PDM W+E Explorer.lnk"));
        Assert.Contains(sys.Actions, a => a.StartsWith("Apps und Features"));
        Assert.True(File.Exists(o.UninstallScript));
    }

    [Fact]
    public async Task Worker_wird_mit_Autostart_und_Auftragsordner_eingerichtet()
    {
        var orders = Path.Combine(_root, "Aufträge");
        var o = Sandbox(SetupMode.Complete) with { InstallWorker = true, OrderFolder = orders };
        var sys = new SandboxSystem(_log.Add);

        await new Installer(o, sys, _log.Add, FakePayload("server", "explorer", "worker")).InstallAsync(CancellationToken.None);

        Assert.True(File.Exists(o.WorkerExe));
        Assert.Contains(sys.Actions, a => a.Contains("PDM W+E Worker.lnk") && a.Contains("PdmWorker.exe"));
        using var client = JsonDocument.Parse(File.ReadAllText(o.ClientConfigFile));
        Assert.Equal(orders, client.RootElement.GetProperty("Workspaces")[0].GetString());
        Assert.True(client.RootElement.GetProperty("CopyToOrderFolder").GetBoolean());
        Assert.Contains("PdmWorker", File.ReadAllText(o.UninstallScript));
    }

    [Fact]
    public async Task Update_fuegt_den_Worker_hinzu_und_behaelt_die_Einstellungen()
    {
        // Stand 0.5: Server und Arbeitsplatz, noch ohne Worker
        var old = Sandbox(SetupMode.Complete) with { InstallWorker = false };
        await new Installer(old, new SandboxSystem(_log.Add), _log.Add, FakePayload("server", "explorer")).InstallAsync(CancellationToken.None);
        var serverJson = File.ReadAllText(old.ServerConfigFile);
        var existing = new InstalledProduct("0.5.0", old.InstallDirectory, old.DataDirectory, SetupMode.Complete, old.Port, old.VaultDirectory, "", "");

        var orders = Path.Combine(_root, "Aufträge");
        var o = Installer.FromInstalled(existing) with { Sandbox = true, InstallWorker = true, OrderFolder = orders };
        var sys = new SandboxSystem(_log.Add);
        await new Installer(o, sys, _log.Add, FakePayload("server", "explorer", "worker")).UpdateAsync(existing, CancellationToken.None);

        Assert.True(File.Exists(o.WorkerExe));
        Assert.Contains(sys.Actions, a => a.Contains("PDM W+E Worker.lnk"));
        Assert.Equal(serverJson, File.ReadAllText(o.ServerConfigFile));               // Einstellungen unveraendert
        using var client = JsonDocument.Parse(File.ReadAllText(o.ClientConfigFile));
        Assert.Equal("http://localhost:5189/", client.RootElement.GetProperty("Server").GetString());
        Assert.Equal(orders, client.RootElement.GetProperty("Workspaces")[0].GetString());
        Assert.Contains(sys.Actions, a => a.StartsWith("Apps und Features") && a.Contains(Installer.Version));
    }

    [Fact]
    public async Task Update_richtet_die_taegliche_Sicherung_nach_wenn_keine_besteht()
    {
        // Sicherungstest 15.11.2026: Erstinstallation ohne taegliche Sicherung
        var old = Sandbox(SetupMode.Complete) with { InstallWorker = false };
        await new Installer(old, new SandboxSystem(_log.Add), _log.Add, FakePayload("server", "explorer")).InstallAsync(CancellationToken.None);
        var existing = new InstalledProduct("0.30.0", old.InstallDirectory, old.DataDirectory, SetupMode.Complete, old.Port, old.VaultDirectory, "", "");
        var target = Path.Combine(_root, "Sicherung");

        var o = Installer.FromInstalled(existing) with { Sandbox = true, BackupTarget = target, BackupTime = "21:30" };
        var sys = new SandboxSystem(_log.Add);
        await new Installer(o, sys, _log.Add, FakePayload("server", "explorer")).UpdateAsync(existing, CancellationToken.None);

        Assert.True(Directory.Exists(target));
        Assert.Contains(sys.Actions, a => a.StartsWith("Aufgabe: " + UninstallScript.BackupTask) && a.Contains("21:30") && a.Contains($"backup \"{target}\""));

        // vorhandene Aufgabe bleibt unveraendert
        var sys2 = new SandboxSystem(_log.Add);
        sys2.Tasks.Add(UninstallScript.BackupTask);
        await new Installer(o, sys2, _log.Add, FakePayload("server", "explorer")).UpdateAsync(existing, CancellationToken.None);
        Assert.DoesNotContain(sys2.Actions, a => a.StartsWith("Aufgabe: "));
    }

    [Fact]
    public async Task Ohne_Worker_kein_Autostart()
    {
        var o = Sandbox(SetupMode.Complete) with { InstallWorker = false };
        var sys = new SandboxSystem(_log.Add);

        await new Installer(o, sys, _log.Add, FakePayload("server", "explorer", "worker")).InstallAsync(CancellationToken.None);

        Assert.False(Directory.Exists(o.WorkerProgramDirectory));
        Assert.DoesNotContain(sys.Actions, a => a.Contains("Worker"));
        using var client = JsonDocument.Parse(File.ReadAllText(o.ClientConfigFile));
        Assert.False(client.RootElement.TryGetProperty("Workspaces", out _));
    }

    [Fact]
    public async Task Probeinstallation_nur_Arbeitsplatz_ohne_Server()
    {
        var o = Sandbox(SetupMode.Workstation) with { ServerUrl = "http://pdm-server:5189" };
        var sys = new SandboxSystem(_log.Add);

        await new Installer(o, sys, _log.Add, FakePayload("server", "explorer")).InstallAsync(CancellationToken.None);

        Assert.True(File.Exists(o.ExplorerExe));
        Assert.False(Directory.Exists(o.ServerProgramDirectory));
        Assert.False(File.Exists(o.ServerConfigFile));
        Assert.DoesNotContain(sys.Actions, a => a.StartsWith("Dienst") || a.StartsWith("Firewall"));
        using var client = JsonDocument.Parse(File.ReadAllText(o.ClientConfigFile));
        Assert.Equal("http://pdm-server:5189/", client.RootElement.GetProperty("Server").GetString());
        Assert.DoesNotContain("sc.exe", File.ReadAllText(o.UninstallScript));
    }

    [Fact]
    public async Task Taegliche_Sicherung_wird_als_Aufgabe_eingerichtet()
    {
        var o = Sandbox(SetupMode.Complete) with { BackupTarget = Path.Combine(_root, "Sicherung"), BackupTime = "21:30" };
        var sys = new SandboxSystem(_log.Add);

        await new Installer(o, sys, _log.Add, FakePayload("server", "explorer")).InstallAsync(CancellationToken.None);

        var task = Assert.Single(sys.Actions, a => a.StartsWith("Aufgabe:"));
        Assert.Contains("21:30", task);
        Assert.Contains("backup \"" + o.BackupTarget + "\"", task);
    }

    [Fact]
    public async Task Vorhandene_Einstellungen_werden_vor_dem_Ueberschreiben_gesichert()
    {
        var o = Sandbox(SetupMode.Server);
        Directory.CreateDirectory(o.DataDirectory);
        File.WriteAllText(o.ServerConfigFile, "{\"alt\":true}");

        await new Installer(o, new SandboxSystem(_log.Add), _log.Add, FakePayload("server")).InstallAsync(CancellationToken.None);

        var kept = Assert.Single(Directory.GetFiles(o.DataDirectory, "server.json.vorher-*"));
        Assert.Equal("{\"alt\":true}", File.ReadAllText(kept));
    }

    [Fact]
    public void Deinstallation_entfernt_Programme_aber_keine_Daten()
    {
        var o = new SetupOptions { InstallDirectory = @"C:\Program Files\PDM W+E", VaultDirectory = @"D:\PDM\Tresor" };

        var script = UninstallScript.Create(o);

        Assert.Contains("sc.exe delete PdmWE", script);
        Assert.Contains("advfirewall firewall delete rule name='PDM W+E Server'", script);
        Assert.Contains(@"Remove-Item -LiteralPath 'C:\Program Files\PDM W+E' -Recurse", script);
        Assert.DoesNotContain(@"Remove-Item -LiteralPath 'D:\PDM\Tresor'", script);
        Assert.DoesNotContain("drop database", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"Tresor: D:\PDM\Tresor", script);
    }

    [Fact]
    public void Payload_mit_Backslash_Eintraegen_wird_entpackt()
    {
        // So schreibt Windows PowerShell 5.1 (ZipFile.CreateFromDirectory) die Eintraege - beim ersten Probelauf: 0 Dateien
        Directory.CreateDirectory(_root);
        var zip = Path.Combine(_root, "ps51.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var w = new StreamWriter(archive.CreateEntry(@"server\runtimes\PdmServer.exe").Open())) w.Write("x");

        using var payload = Payload.Open(zip);

        Assert.Equal(1, payload.Extract("server", Path.Combine(_root, "ziel")));
        Assert.True(File.Exists(Path.Combine(_root, "ziel", "runtimes", "PdmServer.exe")));
    }

    [Fact]
    public void Belegte_Datei_laesst_den_alten_Programmordner_vollstaendig_stehen()
    {
        // Befund beim Update 0.5 -> 0.6: clrjit.dll belegt, der Server-Ordner war danach halb geloescht
        var target = Path.Combine(_root, "Server");
        Directory.CreateDirectory(Path.Combine(target, "runtimes"));
        File.WriteAllText(Path.Combine(target, "PdmServer.exe"), "alt");
        File.WriteAllText(Path.Combine(target, "runtimes", "a.dll"), "alt");
        var locked = Path.Combine(target, "clrjit.dll");
        File.WriteAllText(locked, "alt");

        using (var payload = Payload.Open(FakePayload("server")))
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<InvalidOperationException>(() => payload.Extract("server", target, retries: 2));
        }

        Assert.Equal("alt", File.ReadAllText(Path.Combine(target, "PdmServer.exe")));
        Assert.True(File.Exists(Path.Combine(target, "runtimes", "a.dll")));
        Assert.False(Directory.Exists(target + ".neu"));

        // Danach (Datei frei) klappt der Austausch, Reste werden aufgeraeumt
        using (var payload = Payload.Open(FakePayload("server")))
        {
            Assert.Equal(2, payload.Extract("server", target, retries: 2));
        }
        Assert.Equal("exe server", File.ReadAllText(Path.Combine(target, "PdmServer.exe")));
        Assert.False(File.Exists(locked));
        Assert.Equal(Array.Empty<string>(), Directory.GetDirectories(_root).Select(Path.GetFileName).Where(n => n!.StartsWith("Server.")).ToArray());
    }

    [Fact]
    public void Payload_mit_Pfad_ausserhalb_des_Ziels_wird_abgelehnt()
    {
        Directory.CreateDirectory(_root);
        var zip = Path.Combine(_root, "boese.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var w = new StreamWriter(archive.CreateEntry("server/../../ausserhalb.txt").Open())) w.Write("x");

        using var payload = Payload.Open(zip);

        Assert.Throws<InvalidOperationException>(() => payload.Extract("server", Path.Combine(_root, "ziel")));
        Assert.False(File.Exists(Path.Combine(_root, "ausserhalb.txt")));
    }

    [Theory]
    [InlineData(SetupMode.Workstation, "", "Serveradresse")]
    [InlineData(SetupMode.Complete, "", "Passwort")]
    public void Pruefung_der_Eingaben(SetupMode mode, string serverUrl, string expected)
    {
        var o = new SetupOptions { Mode = mode, ServerUrl = serverUrl };

        Assert.Contains(o.Validate(), e => e.Contains(expected));
    }

    [Fact]
    public void Datenbanknamen_sind_eingeschraenkt()
    {
        var o = new SetupOptions { Postgres = new PostgresOptions(AdminPassword: "x", Database: "pdm'; drop") };

        Assert.Contains(o.Validate(), e => e.StartsWith("Datenbankname"));
    }

    [Fact]
    public void Kommandozeile_liest_Optionen_und_Passwort_nur_aus_Umgebungsvariable()
    {
        Environment.SetEnvironmentVariable("PDM_TEST_PG", "geheim");
        var cmd = SetupCommandLine.Parse(["/quiet", "/mode=server", "/db=postgres", "/pghost=db01", "/pgport=5433", "/pgpasswordenv=PDM_TEST_PG",
            @"/vault=D:\Tresor", "/port=5200", @"/backup=\\nas\pdm", "/log=C:\\Temp\\s.log", "/worker=no", @"/orders=D:\Aufträge"]);

        Assert.True(cmd.Quiet);
        Assert.Equal(SetupMode.Server, cmd.Options.Mode);
        Assert.Equal(DatabaseKind.Postgres, cmd.Options.Database);
        Assert.Equal("db01", cmd.Options.Postgres.Host);
        Assert.Equal(5433, cmd.Options.Postgres.Port);
        Assert.Equal("geheim", cmd.Options.Postgres.AdminPassword);
        Assert.Equal(@"D:\Tresor", cmd.Options.VaultDirectory);
        Assert.Equal(5200, cmd.Options.Port);
        Assert.Equal(@"\\nas\pdm", cmd.Options.BackupTarget);
        Assert.False(cmd.Options.Sandbox);
        Assert.False(cmd.Options.InstallWorker);
        Assert.Equal(@"D:\Aufträge", cmd.Options.OrderFolder);
    }

    [Fact]
    public void Generiertes_Datenbankpasswort_ist_lang_und_ohne_Sonderzeichen()
    {
        var a = PostgresSetup.NewPassword();
        var b = PostgresSetup.NewPassword();

        Assert.Equal(32, a.Length);
        Assert.NotEqual(a, b);
        Assert.True(a.All(char.IsAsciiLetterOrDigit));
    }

    /// <summary>
    /// 0.69.3: Ein Update stellt den Auftragsordner sicher, wirft aber keine weiteren Arbeitsbereiche weg. Vorher war
    /// der zusätzlich eingetragene Konstruktionsordner nach jedem Setup verschwunden, und der Explorer fand die
    /// Dateien dort nicht mehr („Datei nicht im Arbeitsbereich gefunden“).
    /// </summary>
    [Fact]
    public void Update_behaelt_zusaetzliche_Arbeitsbereiche()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "client.json");
        File.WriteAllText(file, """
            {
              "Server": "http://localhost:5189/",
              "Workspaces": [ "D:\\Aufträge", "D:\\Konstruktion" ],
              "CopyToOrderFolder": false
            }
            """);

        ConfigFiles.WriteWorkspace(file, "D:\\Aufträge");

        var json = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
        Assert.Equal(["D:\\Aufträge", "D:\\Konstruktion"], json.GetProperty("Workspaces").EnumerateArray().Select(e => e.GetString()));
        Assert.False(json.GetProperty("CopyToOrderFolder").GetBoolean());      // eigene Einstellung bleibt
        Assert.Equal("http://localhost:5189/", json.GetProperty("Server").GetString());

        // Ein neuer Auftragsordner kommt nach vorn, die anderen bleiben dahinter
        ConfigFiles.WriteWorkspace(file, "E:\\Aufträge 2027");
        Assert.Equal(["E:\\Aufträge 2027", "D:\\Aufträge", "D:\\Konstruktion"],
            JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("Workspaces").EnumerateArray().Select(e => e.GetString()));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
