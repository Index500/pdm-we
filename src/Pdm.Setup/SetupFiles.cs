using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Pdm.Contracts;

namespace Pdm.Setup;

/// <summary>Einstellungsdateien unter ProgramData (Erweiterungsplan §9.2).</summary>
public static class ConfigFiles
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string ServerJson(SetupOptions o, string connectionString) =>
        new JsonObject
        {
            ["ConnectionStrings"] = new JsonObject { ["Pdm"] = connectionString },
            ["Pdm"] = new JsonObject
            {
                ["Database"] = new JsonObject { ["Provider"] = o.Database == DatabaseKind.Sqlite ? "Sqlite" : "Postgres", ["MigrateOnStartup"] = true },
                ["Vault"] = new JsonObject { ["Path"] = o.VaultDirectory },
                ["Server"] = new JsonObject { ["Urls"] = $"http://*:{o.Port}" },
                ["Logging"] = new JsonObject { ["Directory"] = o.LogDirectory },
                ["Backup"] = new JsonObject { ["Target"] = o.BackupTarget, ["Keep"] = 14 },
            },
        }.ToJsonString(Indented);

    public static string ClientJson(string serverUrl, string orderFolder = "")
    {
        var json = new JsonObject { ["Server"] = serverUrl };
        if (!string.IsNullOrWhiteSpace(orderFolder))
        {
            json["Workspaces"] = new JsonArray(orderFolder.Trim());
            json["CopyToOrderFolder"] = true;
        }
        return json.ToJsonString(Indented);
    }

    /// <summary>Ordner „Aufträge“ in einer vorhandenen client.json (erster Eintrag).</summary>
    public static string? ReadWorkspace(string clientJsonPath)
    {
        if (!File.Exists(clientJsonPath)) return null;
        return JsonNode.Parse(File.ReadAllText(clientJsonPath))?["Workspaces"]?.AsArray().FirstOrDefault()?.GetValue<string>();
    }

    /// <summary>
    /// Ordner „Aufträge“ in einer vorhandenen client.json sicherstellen - er steht vorn, <b>weitere Arbeitsbereiche
    /// bleiben erhalten</b> (0.69.3). Bis dahin warf jedes Update zusätzlich eingetragene Arbeitsbereiche weg, etwa
    /// den Konstruktionsordner (Praxistest 25033: nach dem Update fand der Explorer dessen Dateien nicht mehr).
    /// </summary>
    public static void WriteWorkspace(string clientJsonPath, string orderFolder)
    {
        var json = (File.Exists(clientJsonPath) ? JsonNode.Parse(File.ReadAllText(clientJsonPath)) as JsonObject : null) ?? new JsonObject();
        var folders = new List<string> { orderFolder.Trim() };
        foreach (var node in json["Workspaces"]?.AsArray() ?? [])
        {
            var value = node?.GetValue<string>()?.Trim();
            if (string.IsNullOrEmpty(value)) continue;
            if (!folders.Any(f => string.Equals(f.TrimEnd('\\', '/'), value.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))) folders.Add(value);
        }
        json["Workspaces"] = new JsonArray(folders.Select(f => (JsonNode)JsonValue.Create(f)).ToArray());
        json["CopyToOrderFolder"] ??= JsonValue.Create(true);
        File.WriteAllText(clientJsonPath, json.ToJsonString(Indented));
    }

    public static string SqliteConnectionString(SetupOptions o) => "Data Source=" + Path.Combine(o.DataDirectory, "pdm.db");

    /// <summary>Liest einen Wert aus einer vorhandenen server.json (fuer Updates), z. B. "Pdm:Vault:Path".</summary>
    public static string? Read(string serverJsonPath, string path)
    {
        if (!File.Exists(serverJsonPath)) return null;
        JsonNode? node = JsonNode.Parse(File.ReadAllText(serverJsonPath));
        foreach (var part in path.Split(':')) node = node?[part];
        return node?.GetValue<string>();
    }
}

/// <summary>Legt Datenbank und Benutzer in einer vorhandenen PostgreSQL an (Admin-Passwort tippt der Anwender ein, es wird nicht gespeichert).</summary>
public static class PostgresSetup
{
    public static async Task<string> PrepareAsync(PostgresOptions pg, Action<string> log, CancellationToken ct)
    {
        var admin = new NpgsqlConnectionStringBuilder
        {
            Host = pg.Host, Port = pg.Port, Username = pg.AdminUser, Password = pg.AdminPassword, Database = "postgres", Timeout = 15,
        };
        var password = NewPassword();
        await using var conn = new NpgsqlConnection(admin.ToString());
        await conn.OpenAsync(ct);
        log($"Verbunden mit PostgreSQL {conn.PostgreSqlVersion} auf {pg.Host}:{pg.Port}.");

        // Namen sind geprueft (nur a-z, 0-9, _), das Passwort besteht nur aus Buchstaben und Ziffern: DDL ohne Parameter ist hier sicher.
        var roleExists = await ScalarAsync(conn, "select count(*) from pg_roles where rolname = @n", pg.AppUser, ct) > 0;
        await ExecAsync(conn, roleExists
            ? $"alter role \"{pg.AppUser}\" with login password '{password}'"
            : $"create role \"{pg.AppUser}\" with login password '{password}'", ct);
        log(roleExists ? $"Benutzer {pg.AppUser} vorhanden, neues Passwort gesetzt." : $"Benutzer {pg.AppUser} angelegt.");

        var dbExists = await ScalarAsync(conn, "select count(*) from pg_database where datname = @n", pg.Database, ct) > 0;
        if (!dbExists)
        {
            await ExecAsync(conn, $"create database \"{pg.Database}\" owner \"{pg.AppUser}\" encoding 'UTF8' template template0", ct);
            log($"Datenbank {pg.Database} angelegt.");
        }
        else
        {
            log($"Datenbank {pg.Database} ist schon vorhanden und wird weiterverwendet.");
        }

        return new NpgsqlConnectionStringBuilder { Host = pg.Host, Port = pg.Port, Database = pg.Database, Username = pg.AppUser, Password = password }.ToString();
    }

    private static async Task<long> ScalarAsync(NpgsqlConnection conn, string sql, string name, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("n", name);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
    }

    private static async Task ExecAsync(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static string NewPassword(int length = 32)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        var sb = new StringBuilder(length);
        for (var i = 0; i < length; i++) sb.Append(chars[RandomNumberGenerator.GetInt32(chars.Length)]);
        return sb.ToString();
    }
}

/// <summary>
/// Die mitgelieferten Programme: payload.zip mit den Ordnern "server/" und "explorer/" (self-contained veroeffentlicht).
/// Eingebettet in die Setup-exe; zum Entwickeln auch als Datei (/payload=...).
/// </summary>
public sealed class Payload : IDisposable
{
    private readonly Stream _stream;
    private readonly ZipArchive _zip;

    private Payload(Stream stream)
    {
        _stream = stream;
        _zip = new ZipArchive(stream, ZipArchiveMode.Read);
    }

    public static Payload Open(string? file)
    {
        if (!string.IsNullOrEmpty(file)) return new Payload(File.OpenRead(file));
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
                     ?? throw new InvalidOperationException("Dieses Setup enthält keine Programme (payload.zip fehlt). Bitte mit build\\Build-Setup.ps1 bauen.");
        return new Payload(stream);
    }

    /// <summary>Eintragsname mit '/' (Windows PowerShell 5.1 schreibt ZIP-Eintraege mit '\').</summary>
    private static string NameOf(ZipArchiveEntry e) => e.FullName.Replace('\\', '/');

    public bool Has(string folder) => _zip.Entries.Any(e => NameOf(e).StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Ersetzt einen Programmordner ohne halbfertige Zwischenstaende (Befund Update 0.5 → 0.6: Loeschen brach an einer
    /// belegten Datei ab, der Server-Ordner war danach halb leer):
    /// 1. neu in "&lt;Ziel&gt;.neu" entpacken, 2. alten Ordner per Umbenennen beiseite, 3. neuen an seine Stelle,
    /// 4. alten loeschen (gelingt das nicht, raeumt das naechste Setup auf). Scheitert 2. oder 3., bleibt der alte Ordner.
    /// </summary>
    public int Extract(string folder, string target, Action<string>? log = null, int retries = 30)
    {
        target = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar);
        CleanUpLeftovers(target, log);
        var staging = target + ".neu";
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        var count = ExtractTo(folder, staging);
        if (!Directory.Exists(target))
        {
            Directory.Move(staging, target);
            return count;
        }

        var old = $"{target}.alt-{DateTime.Now:yyyyMMdd-HHmmss}";
        if (!Retry(() => Directory.Move(target, old), retries))
        {
            Directory.Delete(staging, recursive: true);
            throw new InvalidOperationException($"{target} ist noch in Benutzung (Programm läuft noch?). Nichts wurde geändert - bitte Setup erneut starten.");
        }
        try
        {
            Directory.Move(staging, target);
        }
        catch (IOException)
        {
            Directory.Move(old, target);   // zurueck auf den alten Stand
            throw;
        }
        if (!Retry(() => Directory.Delete(old, recursive: true), retries)) log?.Invoke($"Alter Ordner {old} wird beim nächsten Setup entfernt.");
        return count;
    }

    private static void CleanUpLeftovers(string target, Action<string>? log)
    {
        var parent = Path.GetDirectoryName(target);
        if (parent is null || !Directory.Exists(parent)) return;
        foreach (var leftover in Directory.GetDirectories(parent, Path.GetFileName(target) + ".alt-*"))
        {
            try { Directory.Delete(leftover, recursive: true); log?.Invoke("Aufgeräumt: " + leftover); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Kurz belegte Dateien (Prozess beendet sich gerade, Virenscanner) bis zu 15 s abwarten.</summary>
    private static bool Retry(Action action, int retries)
    {
        for (var i = 0; i < retries; i++)
        {
            try { action(); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
        }
        return false;
    }

    private int ExtractTo(string folder, string target)
    {
        Directory.CreateDirectory(target);
        var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        var count = 0;
        foreach (var entry in _zip.Entries.Where(e => NameOf(e).StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)))
        {
            var name = NameOf(entry);
            var relative = name[(folder.Length + 1)..];
            if (relative.Length == 0) continue;
            var path = Path.GetFullPath(Path.Combine(target, relative));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Ungültiger Pfad in payload.zip: " + entry.FullName);
            if (name.EndsWith('/')) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
            count++;
        }
        return count;
    }

    public void Dispose()
    {
        _zip.Dispose();
        _stream.Dispose();
    }
}

/// <summary>
/// Deinstallation als PowerShell-Skript im Programmordner (klein, nachvollziehbar). Entfernt Programme, Dienst,
/// Firewall-Regel, Aufgabe, Verknuepfungen und den Eintrag in „Apps und Features“. Datenbank, Tresor und
/// Einstellungen bleiben immer erhalten (Erweiterungsplan §9.3).
/// </summary>
public static class UninstallScript
{
    public const string FirewallRule = "PDM W+E Server";
    public const string BackupTask = @"PDM W+E\Sicherung";

    public static string StartMenuFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), PdmPaths.ProductName);

    /// <summary>Autostart des Workers bei jeder Anmeldung (Inventor braucht eine Benutzersitzung, kein Dienst).</summary>
    public static string WorkerAutostart => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "PDM W+E Worker.lnk");

    public static string Create(SetupOptions o)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var sb = new StringBuilder();
        sb.AppendLine("# PDM W+E deinstallieren. Daten (Datenbank, Tresor, Einstellungen) bleiben erhalten.");
        sb.AppendLine("#Requires -RunAsAdministrator");
        sb.AppendLine("$ErrorActionPreference = 'Continue'");
        sb.AppendLine("Write-Host 'PDM W+E wird entfernt ...'");
        sb.AppendLine("Get-Process PdmExplorer, PdmWorker -ErrorAction SilentlyContinue | Stop-Process -Force");
        if (o.HasWorker) sb.AppendLine($"Remove-Item -LiteralPath {Q(WorkerAutostart)} -Force -ErrorAction SilentlyContinue");
        if (o.HasExplorer && HiCadPlugin.FindHiCad() is { } hiCad)
        {
            // HiCAD-Plugin (E7): Eintrag deaktivieren, Ordner entfernen
            var config = HiCadPlugin.ConfigPath(hiCad);
            sb.AppendLine($"if (Test-Path -LiteralPath {Q(config)}) {{ $c = [IO.File]::ReadAllText({Q(config)}); " +
                          $"$c = $c -replace '<Plugin\\s+Assembly=\"{HiCadPlugin.Assembly.Replace(".", "\\.")}\"[^>]*/>', " +
                          $"'<Plugin Assembly=\"{HiCadPlugin.Assembly}\" Enabled=\"no\" LocationType=\"Path\" RelativePath=\"{HiCadPlugin.Folder}\" />'; " +
                          $"[IO.File]::WriteAllText({Q(config)}, $c) }}");
            sb.AppendLine($"Remove-Item -LiteralPath {Q(HiCadPlugin.PluginDirectory(hiCad))} -Recurse -Force -ErrorAction SilentlyContinue");
        }
        if (o.HasExplorer)
        {
            // Inventor-Add-in: Manifest entfernen, damit Inventor nicht nach der geloeschten DLL sucht
            sb.AppendLine($"Remove-Item -LiteralPath {Q(InventorAddin.ManifestPath)} -Force -ErrorAction SilentlyContinue");
        }
        if (o.HasServer)
        {
            sb.AppendLine($"sc.exe stop {PdmPaths.ServiceName} | Out-Null; Start-Sleep -Seconds 3");
            sb.AppendLine($"sc.exe delete {PdmPaths.ServiceName} | Out-Null");
            sb.AppendLine($"netsh.exe advfirewall firewall delete rule name={Q(FirewallRule)} | Out-Null");
            sb.AppendLine($"schtasks.exe /Delete /TN {Q(BackupTask)} /F 2>$null | Out-Null");
        }
        sb.AppendLine($"Remove-Item -LiteralPath {Q(StartMenuFolder)} -Recurse -Force -ErrorAction SilentlyContinue");
        sb.AppendLine(@"Remove-Item -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PDMWE' -Recurse -Force -ErrorAction SilentlyContinue");
        sb.AppendLine($"Set-Location $env:TEMP; Remove-Item -LiteralPath {Q(o.InstallDirectory)} -Recurse -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("Write-Host ''");
        sb.AppendLine("Write-Host 'Fertig. Erhalten geblieben sind:'");
        sb.AppendLine($"Write-Host {Q("  Einstellungen und Protokolle: " + o.DataDirectory)}");
        if (o.HasServer)
        {
            sb.AppendLine($"Write-Host {Q("  Tresor: " + o.VaultDirectory)}");
            sb.AppendLine(o.Database == DatabaseKind.Postgres
                ? $"Write-Host {Q($"  Datenbank: {o.Postgres.Database} in PostgreSQL ({o.Postgres.Host}:{o.Postgres.Port})")}"
                : $"Write-Host {Q("  Datenbank: " + Path.Combine(o.DataDirectory, "pdm.db"))}");
        }
        sb.AppendLine("Read-Host 'Eingabetaste zum Schließen'");
        return sb.ToString();
    }

    /// <summary>Mit BOM speichern, damit Windows PowerShell 5.1 Umlaute in Pfaden richtig liest.</summary>
    public static void Write(SetupOptions o) => File.WriteAllText(o.UninstallScript, Create(o), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

    public static string Command(SetupOptions o) => $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{o.UninstallScript}\"";
}
