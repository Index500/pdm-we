using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using Pdm.Contracts;

namespace Pdm.Setup;

/// <summary>
/// Ablauf von Installation und Update (Erweiterungsplan §9). Systemeingriffe laufen ueber <see cref="ISystemActions"/>,
/// damit derselbe Ablauf als Probeinstallation (<see cref="SetupOptions.Sandbox"/>) getestet werden kann.
/// </summary>
public sealed class Installer(SetupOptions o, ISystemActions sys, Action<string> log, string? payloadFile = null)
{
    public static string Version => typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private string StartMenu => o.Sandbox ? Path.Combine(o.InstallDirectory, "Startmenü") : UninstallScript.StartMenuFolder;

    // ------------------------------------------------------------------ Neuinstallation

    public async Task InstallAsync(CancellationToken ct)
    {
        var errors = o.Validate();
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        EnsureExplorerClosed();
        if (o.HasServer && !o.Sandbox && !sys.ServiceExists(PdmPaths.ServiceName) && !PortIsFree(o.Port))
        {
            throw new InvalidOperationException($"Port {o.Port} ist schon belegt. Anderen Port wählen.");
        }

        log($"{PdmPaths.ProductName} {Version} wird installiert ({ModeText(o.Mode)}).");
        Directory.CreateDirectory(o.InstallDirectory);
        Directory.CreateDirectory(o.LogDirectory);

        using (var payload = Payload.Open(payloadFile))
        {
            if (o.HasServer) log($"Server: {payload.Extract("server", o.ServerProgramDirectory)} Dateien nach {o.ServerProgramDirectory}");
            if (o.HasExplorer) log($"Explorer: {payload.Extract("explorer", o.ExplorerProgramDirectory)} Dateien nach {o.ExplorerProgramDirectory}");
            if (o.HasWorker) log($"Worker: {payload.Extract("worker", o.WorkerProgramDirectory)} Dateien nach {o.WorkerProgramDirectory}");
            InstallHiCadPlugin(payload);
            InstallInventorAddin(payload);
        }

        if (o.HasServer) await InstallServerAsync(ct);
        if (o.HasExplorer) await InstallExplorerAsync(ct);
        if (o.HasWorker) InstallWorker();

        UninstallScript.Write(o);
        sys.RegisterUninstall(new InstalledProduct(Version, o.InstallDirectory, o.DataDirectory, o.Mode, o.Port, o.VaultDirectory,
            UninstallScript.Command(o), o.HasExplorer ? o.ExplorerExe : o.ServerExe));
        log("Installation abgeschlossen.");
    }

    private async Task InstallServerAsync(CancellationToken ct)
    {
        // Datenbank
        string connection;
        if (o.Database == DatabaseKind.Sqlite)
        {
            connection = ConfigFiles.SqliteConnectionString(o);
            log("Datenbank: SQLite (Einzelplatz, zum Ausprobieren) in " + o.DataDirectory);
        }
        else if (o.Sandbox && string.IsNullOrEmpty(o.Postgres.AdminPassword))
        {
            connection = $"Host={o.Postgres.Host};Port={o.Postgres.Port};Database={o.Postgres.Database};Username={o.Postgres.AppUser}";
            log("[Probe] PostgreSQL: Datenbank und Benutzer würden angelegt.");
        }
        else
        {
            connection = await PostgresSetup.PrepareAsync(o.Postgres, log, ct);
        }

        // Dienst zuerst: Das virtuelle Dienstkonto existiert erst danach und bekommt dann Ordnerrechte.
        var existing = sys.ServiceExists(PdmPaths.ServiceName);
        if (existing) sys.StopService(PdmPaths.ServiceName);
        else sys.CreateService(PdmPaths.ServiceName, PdmPaths.ServiceDisplayName, "PDM W+E: Dokumente, Versionen, Freigaben (Windows-Anmeldung).", o.ServerExe);

        sys.GrantServiceAccess(o.DataDirectory, exclusive: false);
        sys.GrantServiceAccess(o.VaultDirectory, exclusive: true);

        if (File.Exists(o.ServerConfigFile))
        {
            var keep = o.ServerConfigFile + ".vorher-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Copy(o.ServerConfigFile, keep);
            log("Vorhandene server.json gesichert: " + keep);
        }
        await File.WriteAllTextAsync(o.ServerConfigFile, ConfigFiles.ServerJson(o, connection), ct);
        sys.ProtectFile(o.ServerConfigFile);
        log("Einstellungen: " + o.ServerConfigFile);

        sys.AddFirewallRule(UninstallScript.FirewallRule, o.Port, o.ServerExe);
        if (!string.IsNullOrWhiteSpace(o.BackupTarget))
        {
            Directory.CreateDirectory(o.BackupTarget);
            sys.CreateDailyTask(UninstallScript.BackupTask, o.ServerExe, $"backup \"{o.BackupTarget}\"", o.BackupTime);
            log($"Tägliche Sicherung um {o.BackupTime} nach {o.BackupTarget}");
        }

        sys.CreateShortcut(Path.Combine(StartMenu, "Server-Status.lnk"), "explorer.exe", o.LocalServerUrl + "api/info", "Läuft der PDM-Server?");
        sys.CreateShortcut(Path.Combine(StartMenu, "Protokolle.lnk"), "explorer.exe", $"\"{o.LogDirectory}\"", "Protokolle von PDM W+E");

        sys.StartService(PdmPaths.ServiceName);
        if (!o.Sandbox) await WaitForServerAsync(o.LocalServerUrl, Version, ct);
    }

    private async Task InstallExplorerAsync(CancellationToken ct)
    {
        var server = o.Mode == SetupMode.Workstation ? Normalize(o.ServerUrl) : o.LocalServerUrl;
        if (o.Mode == SetupMode.Workstation && !o.Sandbox)
        {
            var info = await TryGetInfoAsync(server, ct);
            log(info is null
                ? $"Hinweis: Server {server} ist gerade nicht erreichbar. Der Explorer verbindet sich, sobald er läuft."
                : $"Server erreichbar: {info.Machine}, Version {info.Version}.");
        }
        Directory.CreateDirectory(o.DataDirectory);
        await File.WriteAllTextAsync(o.ClientConfigFile, ConfigFiles.ClientJson(server, o.OrderFolder), ct);
        log($"Arbeitsplatz verbindet sich mit {server}");
        sys.CreateShortcut(Path.Combine(StartMenu, "PDM W+E Explorer.lnk"), o.ExplorerExe, "", "PDM W+E Explorer");
    }

    /// <summary>
    /// HiCAD-Plugin (E7) an Arbeitsplaetzen mit HiCAD. Laeuft HiCAD, wird nichts angefasst (die DLL ist geladen) - dann
    /// Hinweis, das Setup nach dem Schliessen von HiCAD erneut auszufuehren.
    /// </summary>
    private void InstallHiCadPlugin(Payload payload)
    {
        if (!o.HasExplorer || o.Sandbox || !payload.Has("hicad")) return;
        if (HiCadPlugin.FindHiCad() is not { } hiCad) { log("HiCAD nicht gefunden: kein HiCAD-Plugin."); return; }
        if (HiCadPlugin.HiCadRunning())
        {
            log("HiCAD läuft: HiCAD-Plugin nicht installiert. Bitte HiCAD schließen und das Setup erneut ausführen.");
            return;
        }
        var target = HiCadPlugin.PluginDirectory(hiCad);
        log($"HiCAD-Plugin: {payload.Extract("hicad", target, log)} Dateien nach {target}");
        HiCadPlugin.WriteConfig(hiCad, enabled: true);
        log("HiCAD-Plugin in Plugins.config eingetragen (Sicherung: Plugins.config.vor-pdm-we.bak). Fenster „PDM W+E“ in HiCAD.");
    }

    /// <summary>
    /// Inventor-Add-in an Arbeitsplaetzen mit Inventor 2025. Laeuft Inventor, ist die DLL geladen - dann nichts anfassen und
    /// darauf hinweisen, das Setup nach dem Schliessen von Inventor erneut auszufuehren.
    /// </summary>
    private void InstallInventorAddin(Payload payload)
    {
        if (!o.HasExplorer || o.Sandbox || !payload.Has("inventor")) return;
        if (InventorAddin.FindInventor() is null) { log("Inventor 2025 nicht gefunden: kein Inventor-Add-in."); return; }
        if (InventorAddin.InventorRunning())
        {
            log("Inventor läuft: Inventor-Add-in nicht installiert. Bitte Inventor schließen und das Setup erneut ausführen.");
            return;
        }
        log($"Inventor-Add-in: {payload.Extract("inventor", o.InventorProgramDirectory, log)} Dateien nach {o.InventorProgramDirectory}");
        InventorAddin.WriteManifest(o.InventorProgramDirectory);
        log($"Inventor-Add-in angemeldet ({InventorAddin.ManifestPath}). Registerkarte „PDM W+E“ in Inventor.");
    }

    private void InstallWorker()
    {
        var autostart = o.Sandbox ? Path.Combine(StartMenu, "Autostart", "PDM W+E Worker.lnk") : UninstallScript.WorkerAutostart;
        sys.CreateShortcut(autostart, o.WorkerExe, "", "PDM W+E Worker: erzeugt PDF, DWG, STEP und DXF mit Inventor");
        log(string.IsNullOrWhiteSpace(o.OrderFolder)
            ? "Worker: Ableitungen nur im PDM (kein Auftragsordner angegeben)."
            : $"Worker: freigegebene Ableitungen zusätzlich in {o.OrderFolder}");
        StartAsUser(o.WorkerExe);
    }

    /// <summary>Programm als angemeldeter Benutzer starten (das Setup selbst laeuft mit Adminrechten).</summary>
    private void StartAsUser(string exe)
    {
        if (o.Sandbox || !File.Exists(exe)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = false });
        log("Gestartet: " + Path.GetFileName(exe));
    }

    // ------------------------------------------------------------------ Update

    /// <summary>Update einer vorhandenen Installation: Sicherung, Dienst anhalten, Programme tauschen, Dienst starten. Einstellungen bleiben.</summary>
    public async Task UpdateAsync(InstalledProduct existing, CancellationToken ct)
    {
        EnsureExplorerClosed();
        log($"Update von {existing.Version} auf {Version} ({ModeText(existing.Mode)}).");
        var workerWasInstalled = Directory.Exists(o.WorkerProgramDirectory);
        StopWorker();
        if (o.HasServer && !o.Sandbox)
        {
            var target = Path.Combine(o.DataDirectory, "Sicherungen", "vor-update");
            if (o.ServerProgramComplete)
            {
                log("Sicherung vor dem Update nach " + target + " ...");
                var (code, output) = await RunAsync(o.ServerExe, $"backup \"{target}\"", o.DataDirectory, ct);
                foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) log("  " + line);
                if (code != 0) throw new InvalidOperationException("Die Sicherung vor dem Update ist fehlgeschlagen. Update abgebrochen, nichts wurde geändert.");
            }
            else
            {
                // Abgebrochenes Update (Programmordner unvollstaendig): Der Dienst lief seitdem nicht, die Sicherung von damals ist aktuell.
                var recent = BackupAfterLastServerRun(target, o.LogDirectory)
                             ?? throw new InvalidOperationException("Der Server-Programmordner ist unvollständig und es gibt keine Sicherung, die nach dem letzten Serverlauf entstanden ist. Bitte melden.");
                log($"Server-Programmordner unvollständig (abgebrochenes Update). Verwende die Sicherung {Path.GetFileName(recent)}; der Server lief seitdem nicht.");
            }
            sys.StopService(PdmPaths.ServiceName);
            WaitForExit("PdmServer", o.ServerProgramDirectory);
        }
        SetUpDailyBackupOnUpdate();

        using (var payload = Payload.Open(payloadFile))
        {
            if (o.HasServer) log($"Server: {payload.Extract("server", o.ServerProgramDirectory, log)} Dateien ersetzt.");
            if (o.HasExplorer) log($"Explorer: {payload.Extract("explorer", o.ExplorerProgramDirectory, log)} Dateien ersetzt.");
            if (o.HasWorker && payload.Has("worker"))
            {
                log($"Worker: {payload.Extract("worker", o.WorkerProgramDirectory, log)} Dateien {(workerWasInstalled ? "ersetzt" : "neu installiert")}.");
            }
            InstallHiCadPlugin(payload);
            InstallInventorAddin(payload);
        }

        if (o.HasWorker && !string.IsNullOrWhiteSpace(o.OrderFolder)) ConfigFiles.WriteWorkspace(o.ClientConfigFile, o.OrderFolder);
        UninstallScript.Write(o);
        if (o.HasWorker && workerWasInstalled) StartAsUser(o.WorkerExe);
        else if (o.HasWorker) InstallWorker();      // neu hinzugekommen: Autostart einrichten und starten
        sys.RegisterUninstall(existing with { Version = Version });
        if (o.HasServer)
        {
            sys.StartService(PdmPaths.ServiceName);
            if (!o.Sandbox) await WaitForServerAsync(o.LocalServerUrl, Version, ct);
        }
        log("Update abgeschlossen.");
    }

    /// <summary>
    /// Taegliche Sicherung beim Update nachruesten (Sicherungstest 15.11.2026: bei der Erstinstallation nicht eingerichtet,
    /// es gab nur die Sicherungen vor Updates auf demselben Laufwerk). Nur mit Server, nur wenn noch keine Aufgabe besteht
    /// und ein Ziel angegeben ist; eine vorhandene Aufgabe bleibt unveraendert.
    /// </summary>
    private void SetUpDailyBackupOnUpdate()
    {
        if (!o.HasServer || string.IsNullOrWhiteSpace(o.BackupTarget)) return;
        if (sys.TaskExists(UninstallScript.BackupTask))
        {
            log("Tägliche Sicherung ist schon eingerichtet – unverändert.");
            return;
        }
        Directory.CreateDirectory(o.BackupTarget);
        sys.CreateDailyTask(UninstallScript.BackupTask, o.ServerExe, $"backup \"{o.BackupTarget}\"", o.BackupTime);
        log($"Tägliche Sicherung eingerichtet: um {o.BackupTime} nach {o.BackupTarget}");
    }

    /// <summary>Optionen fuer ein Update aus dem Registry-Eintrag der vorhandenen Installation.</summary>
    public static SetupOptions FromInstalled(InstalledProduct p) => new()
    {
        Mode = p.Mode,
        InstallDirectory = p.InstallDirectory,
        DataDirectory = p.DataDirectory,
        VaultDirectory = p.VaultDirectory,
        Port = p.Port,
        InstallWorker = Directory.Exists(Path.Combine(p.InstallDirectory, "Worker")),
        Database = (ConfigFiles.Read(Path.Combine(p.DataDirectory, "server.json"), "Pdm:Database:Provider") ?? "Postgres")
            .Equals("Sqlite", StringComparison.OrdinalIgnoreCase) ? DatabaseKind.Sqlite : DatabaseKind.Postgres,
    };

    // ------------------------------------------------------------------ Hilfen

    /// <summary>
    /// Juengste Sicherung (Ordner mit sicherung.json), wenn der Server danach nicht mehr gelaufen ist, sonst null.
    /// Massstab ist das Serverprotokoll: Beim Anhalten schreibt der Server noch kurz nach der Sicherung, daher die Toleranz.
    /// </summary>
    public static string? BackupAfterLastServerRun(string root, string logDirectory, TimeSpan? tolerance = null)
    {
        if (!Directory.Exists(root)) return null;
        var newest = Directory.GetDirectories(root)
            .Where(d => File.Exists(Path.Combine(d, "sicherung.json")))
            .OrderByDescending(d => File.GetLastWriteTime(Path.Combine(d, "sicherung.json")))
            .FirstOrDefault();
        if (newest is null) return null;
        var backupTime = File.GetLastWriteTime(Path.Combine(newest, "sicherung.json"));
        var lastServerRun = Directory.Exists(logDirectory)
            ? Directory.GetFiles(logDirectory, "server-*.log").Select(File.GetLastWriteTime).DefaultIfEmpty(DateTime.MinValue).Max()
            : DateTime.MinValue;
        return lastServerRun <= backupTime + (tolerance ?? TimeSpan.FromMinutes(15)) ? newest : null;
    }

    /// <summary>Wartet, bis alle Prozesse aus dem Programmordner wirklich beendet sind („STOPPED“ meldet der Dienst schon vorher).</summary>
    private void WaitForExit(string processName, string directory)
    {
        foreach (var p in Process.GetProcessesByName(processName))
        {
            try
            {
                if (p.MainModule?.FileName?.StartsWith(directory, StringComparison.OrdinalIgnoreCase) != true) continue;
                if (!p.WaitForExit(30000)) { p.Kill(); p.WaitForExit(10000); log($"{processName} musste beendet werden."); }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    /// <summary>Worker beenden (ein laufender Auftrag wird vom Server spaeter erneut vergeben).</summary>
    private void StopWorker()
    {
        if (o.Sandbox) return;
        foreach (var p in Process.GetProcessesByName("PdmWorker"))
        {
            try { p.Kill(); p.WaitForExit(10000); log("Worker beendet (wird nach dem Update neu gestartet)."); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    private void EnsureExplorerClosed()
    {
        if (o.Sandbox) return;
        var running = Process.GetProcessesByName("PdmExplorer")
            .Where(p => { try { return p.MainModule?.FileName?.StartsWith(o.InstallDirectory, StringComparison.OrdinalIgnoreCase) == true; } catch { return false; } })
            .ToList();
        if (running.Count > 0) throw new InvalidOperationException("Der PDM-Explorer ist noch geöffnet. Bitte schließen und das Setup erneut starten.");
    }

    private async Task WaitForServerAsync(string url, string expectedVersion, CancellationToken ct)
    {
        log("Warte auf den Server ...");
        for (var i = 0; i < 90; i++)
        {
            var info = await TryGetInfoAsync(url, ct);
            if (info is not null)
            {
                if (info.Version != expectedVersion) throw new InvalidOperationException($"Server meldet Version {info.Version}, erwartet {expectedVersion}.");
                log($"Server läuft: {url} ({info.Database}, Version {info.Version}).");
                return;
            }
            await Task.Delay(1000, ct);
        }
        throw new InvalidOperationException($"Der Server antwortet nicht unter {url}. Protokolle prüfen: {o.LogDirectory}");
    }

    public static async Task<ServerInfo?> TryGetInfoAsync(string url, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(Normalize(url)), Timeout = TimeSpan.FromSeconds(3) };
            return await http.GetFromJsonAsync<ServerInfo>("api/info", PdmJson.Options, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string Normalize(string url) => url.EndsWith('/') ? url : url + "/";

    private static bool PortIsFree(int port)
    {
        try
        {
            var l = new TcpListener(IPAddress.Any, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static async Task<(int Code, string Output)> RunAsync(string exe, string arguments, string dataDirectory, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.Environment["PDM_DATA_DIR"] = dataDirectory;   // Server liest seine server.json aus genau diesem Datenordner
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(exe + " startet nicht.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return (p.ExitCode, await stdout + await stderr);
    }

    public static string ModeText(SetupMode mode) => mode switch
    {
        SetupMode.Complete => "Server und Arbeitsplatz",
        SetupMode.Workstation => "nur Arbeitsplatz",
        _ => "nur Server",
    };
}
