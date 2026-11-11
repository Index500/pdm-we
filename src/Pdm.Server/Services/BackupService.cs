using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pdm.Contracts;
using Pdm.Server.Data;
using Pdm.Server.Storage;

namespace Pdm.Server.Services;

/// <summary>Beschreibung einer Sicherung (sicherung.json im Sicherungsordner).</summary>
public sealed record BackupManifest(
    DateTime CreatedAtUtc,
    string ServerVersion,
    string Provider,
    string DatabaseFile,
    string DatabaseSha256,
    int Documents,
    int Blobs,
    int BlobsCopied,
    long BytesCopied,
    string Machine);

public sealed record VaultCheckResult(int Checked, IReadOnlyList<string> Missing, IReadOnlyList<string> Corrupt)
{
    public bool Ok => Missing.Count == 0 && Corrupt.Count == 0;
}

/// <summary>
/// Sichern, Wiederherstellen und Pruefen (Erweiterungsplan §9.2, §9.6). Aufbau am Sicherungsziel:
/// <code>
/// &lt;Ziel&gt;\tresor\ab\cd\abcd...      gemeinsam fuer alle Sicherungen, nur fehlende Inhalte werden kopiert
/// &lt;Ziel&gt;\20261111-210000\           je Sicherung: datenbank.sqlite bzw. datenbank.dump, server.json (ohne Passwort), sicherung.json
/// </code>
/// Reihenfolge Datenbank vor Tresor: Der Tresor waechst nur, deshalb liegt jeder Inhalt, den die gesicherte Datenbank kennt,
/// danach sicher auch in der Sicherung.
/// </summary>
public sealed class BackupService(PdmDbContext db, IConfiguration config, FileSystemBlobStore vault, TimeProvider time, IHostEnvironment env,
    ILogger<BackupService> log)
{
    public const string ManifestFile = "sicherung.json";
    public const string VaultFolder = "tresor";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private bool IsSqlite => (config["Pdm:Database:Provider"] ?? "Postgres").Equals("Sqlite", StringComparison.OrdinalIgnoreCase);

    private string ConnectionString => Environment.ExpandEnvironmentVariables(config.GetConnectionString("Pdm") ?? "");

    // ------------------------------------------------------------------ Sichern

    public async Task<(string Folder, BackupManifest Manifest)> BackupAsync(string targetRoot, IProgress<string>? progress, CancellationToken ct)
    {
        targetRoot = Path.GetFullPath(targetRoot);
        var now = time.GetUtcNow().UtcDateTime;
        var folder = Path.Combine(targetRoot, now.ToLocalTime().ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(folder);

        // 1. Datenbank
        progress?.Report("Sichere Datenbank ...");
        string dbFile;
        if (IsSqlite)
        {
            dbFile = Path.Combine(folder, "datenbank.sqlite");
            await using var source = new SqliteConnection(ConnectionString);
            await source.OpenAsync(ct);
            await using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbFile, Pooling = false }.ToString());
            await target.OpenAsync(ct);
            source.BackupDatabase(target);
        }
        else
        {
            dbFile = Path.Combine(folder, "datenbank.dump");
            var cs = new NpgsqlConnectionStringBuilder(ConnectionString);
            await RunPgToolAsync("pg_dump", cs, ["--format=custom", "--no-owner", "--file=" + dbFile, cs.Database!], ct);
        }

        // 2. Tresor (inkrementell, mit Pruefung jeder neu kopierten Datei)
        progress?.Report("Gleiche Tresor ab ...");
        var (blobs, copied, bytes) = await CopyVaultAsync(vault.Root, Path.Combine(targetRoot, VaultFolder), progress, ct);

        // 3. Einstellungen ohne Passwort (nur im Betrieb: nur dann liest der Server die server.json)
        if (env.IsProduction() && File.Exists(PdmPaths.ServerConfigFile))
        {
            try
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "server.json"), WithoutPassword(await File.ReadAllTextAsync(PdmPaths.ServerConfigFile, ct)), ct);
            }
            catch (UnauthorizedAccessException)
            {
                progress?.Report("Hinweis: server.json nicht lesbar (nur Administratoren/Dienst) - Einstellungen nicht mitgesichert.");
                log.LogWarning("server.json nicht lesbar, Einstellungen nicht mitgesichert");
            }
        }

        // 4. Kennt die Sicherung jeden Inhalt, den die Datenbank braucht?
        var missing = await MissingInAsync(Path.Combine(targetRoot, VaultFolder), ct);
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"Sicherung unvollständig: {missing.Count} Inhalt(e) fehlen im gesicherten Tresor, z. B. {missing[0]}. " +
                                                "Fehlen sie auch im Tresor des Servers? Mit 'PdmServer.exe verify' prüfen.");
        }

        var manifest = new BackupManifest(now, ServerVersion, IsSqlite ? "Sqlite" : "Postgres", Path.GetFileName(dbFile), Sha256(dbFile),
            await db.Documents.CountAsync(ct), blobs, copied, bytes, Environment.MachineName);
        await File.WriteAllTextAsync(Path.Combine(folder, ManifestFile), JsonSerializer.Serialize(manifest, Json), ct);
        CleanUpOldBackups(targetRoot, config.GetValue("Pdm:Backup:Keep", 14));
        log.LogInformation("Sicherung {Folder}: {Documents} Dokumente, {Copied} von {Blobs} Inhalten neu kopiert ({Bytes} Bytes)",
            folder, manifest.Documents, copied, blobs, bytes);
        return (folder, manifest);
    }

    // ------------------------------------------------------------------ Wiederherstellen

    /// <summary>
    /// Stellt eine Sicherung auf diesem Server her (Umzug, Notfall). Eine vorhandene Datenbank wird nur mit
    /// <paramref name="force"/> ersetzt; bei SQLite bleibt die alte Datei umbenannt liegen.
    /// </summary>
    public async Task<VaultCheckResult> RestoreAsync(string backupFolder, bool force, IProgress<string>? progress, CancellationToken ct)
    {
        backupFolder = Path.GetFullPath(backupFolder);
        var manifestPath = Path.Combine(backupFolder, ManifestFile);
        if (!File.Exists(manifestPath)) throw new InvalidOperationException($"Keine Sicherung gefunden: {manifestPath} fehlt.");
        var manifest = JsonSerializer.Deserialize<BackupManifest>(await File.ReadAllTextAsync(manifestPath, ct))
                       ?? throw new InvalidOperationException("sicherung.json ist leer.");
        var provider = IsSqlite ? "Sqlite" : "Postgres";
        if (!manifest.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Die Sicherung stammt aus {manifest.Provider}, dieser Server ist auf {provider} eingestellt.");
        }
        var dbFile = Path.Combine(backupFolder, manifest.DatabaseFile);
        if (Sha256(dbFile) != manifest.DatabaseSha256) throw new InvalidOperationException("Die gesicherte Datenbank ist beschädigt (Prüfsumme passt nicht).");

        // 1. Tresor zuerst: Fehlt dabei etwas, ist die Datenbank noch unangetastet.
        progress?.Report("Stelle Tresor her ...");
        var sourceVault = Path.Combine(Path.GetDirectoryName(backupFolder)!, VaultFolder);
        if (!Directory.Exists(sourceVault)) throw new InvalidOperationException($"Gesicherter Tresor nicht gefunden: {sourceVault}");
        await CopyVaultAsync(sourceVault, vault.Root, progress, ct, readOnly: true);

        // 2. Datenbank
        progress?.Report("Stelle Datenbank her ...");
        if (IsSqlite)
        {
            var target = Path.GetFullPath(new SqliteConnectionStringBuilder(ConnectionString).DataSource);
            if (File.Exists(target))
            {
                if (!force) throw new InvalidOperationException($"Es gibt schon eine Datenbank ({target}). Zum Ersetzen --force angeben.");
                SqliteConnection.ClearAllPools();
                File.Move(target, target + ".vor-wiederherstellung-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(dbFile, target);
        }
        else
        {
            var cs = new NpgsqlConnectionStringBuilder(ConnectionString);
            int tables;
            await using (var conn = new NpgsqlConnection(cs.ToString()))
            {
                await conn.OpenAsync(ct);
                await using var cmd = new NpgsqlCommand("select count(*) from information_schema.tables where table_schema = 'public'", conn);
                tables = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            }
            if (tables > 0 && !force) throw new InvalidOperationException($"Die Datenbank {cs.Database} ist nicht leer ({tables} Tabellen). Zum Ersetzen --force angeben.");
            string[] clean = tables > 0 ? ["--clean", "--if-exists"] : [];
            await RunPgToolAsync("pg_restore", cs, [.. clean, "--no-owner", "--exit-on-error", "--dbname=" + cs.Database, dbFile], ct);
        }

        // 3. Alles da und unversehrt?
        progress?.Report("Prüfe Tresor gegen Datenbank ...");
        var check = await VerifyAsync(full: true, ct);
        log.LogInformation("Wiederherstellung aus {Folder}: {Checked} Inhalte geprüft, {Missing} fehlen, {Corrupt} beschädigt",
            backupFolder, check.Checked, check.Missing.Count, check.Corrupt.Count);
        return check;
    }

    // ------------------------------------------------------------------ Pruefen

    /// <summary>Gibt es zu jedem Inhalt, den die Datenbank kennt, die Datei im Tresor (und stimmt ihr Hash mit <paramref name="full"/>)?</summary>
    public async Task<VaultCheckResult> VerifyAsync(bool full, CancellationToken ct)
    {
        var hashes = await KnownHashesAsync(ct);
        var missing = new List<string>();
        var corrupt = new List<string>();
        foreach (var hash in hashes)
        {
            var path = vault.PathOf(hash);
            if (!File.Exists(path)) missing.Add(hash);
            else if (full && Sha256(path) != hash) corrupt.Add(hash);
        }
        return new VaultCheckResult(hashes.Count, missing, corrupt);
    }

    // ------------------------------------------------------------------ Hilfen

    private async Task<List<string>> KnownHashesAsync(CancellationToken ct)
    {
        var blobs = await db.DocumentVersions.Select(v => v.BlobHash).ToListAsync(ct);
        var previews = await db.DocumentVersions.Where(v => v.PreviewHash != null).Select(v => v.PreviewHash!).ToListAsync(ct);
        var registered = await db.FileBlobs.Select(b => b.Hash).ToListAsync(ct);
        return blobs.Concat(previews).Concat(registered).Where(BlobHash.IsValid).Distinct().ToList();
    }

    private async Task<List<string>> MissingInAsync(string vaultRoot, CancellationToken ct) =>
        (await KnownHashesAsync(ct)).Where(h => !File.Exists(Path.Combine(vaultRoot, FileSystemBlobStore.RelativePath(h)))).ToList();

    private static async Task<(int Blobs, int Copied, long Bytes)> CopyVaultAsync(string from, string to, IProgress<string>? progress, CancellationToken ct,
        bool readOnly = false)
    {
        int blobs = 0, copied = 0;
        long bytes = 0;
        Directory.CreateDirectory(to);
        foreach (var source in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var hash = Path.GetFileName(source);
            if (!BlobHash.IsValid(hash)) continue;                     // .tmp und Fremdes ueberspringen
            blobs++;
            var target = Path.Combine(to, FileSystemBlobStore.RelativePath(hash));
            if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(source).Length) continue;

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = target + ".kopie";
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true))
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                await input.CopyToAsync(output, ct);
            }
            if (Sha256(temp) != hash)
            {
                File.Delete(temp);
                throw new InvalidOperationException($"Kopie von {hash} ist fehlerhaft (Quelle beschädigt oder Lesefehler): {source}");
            }
            if (File.Exists(target))
            {
                File.SetAttributes(target, FileAttributes.Normal);
                File.Delete(target);
            }
            File.Move(temp, target);
            if (readOnly) File.SetAttributes(target, FileAttributes.ReadOnly);
            copied++;
            bytes += new FileInfo(target).Length;
            if (copied % 200 == 0) progress?.Report($"  {copied} Inhalte kopiert ...");
        }
        return (blobs, copied, bytes);
    }

    private static void CleanUpOldBackups(string targetRoot, int keep)
    {
        if (keep < 1) return;
        var old = Directory.EnumerateDirectories(targetRoot)
            .Where(d => File.Exists(Path.Combine(d, ManifestFile)))
            .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)
            .Skip(keep);
        foreach (var dir in old) Directory.Delete(dir, recursive: true);   // nur Datenbankstaende; der Tresor bleibt immer
    }

    /// <summary>Entfernt das Datenbank-Passwort aus einer server.json (Sicherungen liegen oft auf einem NAS).</summary>
    public static string WithoutPassword(string serverJson)
    {
        var node = JsonNode.Parse(serverJson);
        if (node?["ConnectionStrings"]?["Pdm"] is JsonValue value && value.TryGetValue<string>(out var cs) && cs.Contains("Password", StringComparison.OrdinalIgnoreCase))
        {
            var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = cs };
            builder.Remove("Password");
            node["ConnectionStrings"]!["Pdm"] = builder.ConnectionString;
        }
        return node?.ToJsonString(Json) ?? serverJson;
    }

    private async Task RunPgToolAsync(string tool, NpgsqlConnectionStringBuilder cs, IEnumerable<string> args, CancellationToken ct)
    {
        var exe = PgTools.Find(tool, config["Pdm:Backup:PgBinDirectory"]);
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--host=" + cs.Host);
        psi.ArgumentList.Add("--port=" + cs.Port);
        psi.ArgumentList.Add("--username=" + cs.Username);
        psi.ArgumentList.Add("--no-password");
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (!string.IsNullOrEmpty(cs.Password)) psi.Environment["PGPASSWORD"] = cs.Password;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{tool} konnte nicht gestartet werden.");
        var stderr = p.StandardError.ReadToEndAsync(ct);
        await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0) throw new InvalidOperationException($"{tool} ist fehlgeschlagen (Code {p.ExitCode}): {(await stderr).Trim()}");
    }

    private static string ServerVersion => typeof(BackupService).Assembly.GetName().Version?.ToString(3) ?? "?";

    private static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}

/// <summary>Findet pg_dump/pg_restore: eingestellter Ordner, sonst die neueste PostgreSQL-Installation unter "Program Files".</summary>
public static class PgTools
{
    public static string Find(string tool, string? configuredBin)
    {
        if (!string.IsNullOrWhiteSpace(configuredBin))
        {
            var configured = Path.Combine(Environment.ExpandEnvironmentVariables(configuredBin), tool + ".exe");
            if (File.Exists(configured)) return configured;
        }
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PostgreSQL");
        var found = Directory.Exists(root)
            ? Directory.EnumerateDirectories(root)
                .Select(d => (Version: int.TryParse(Path.GetFileName(d).Split('.')[0], out var v) ? v : 0, Path: Path.Combine(d, "bin", tool + ".exe")))
                .Where(x => File.Exists(x.Path))
                .OrderByDescending(x => x.Version)
                .Select(x => x.Path)
                .FirstOrDefault()
            : null;
        return found ?? throw new InvalidOperationException(
            $"{tool}.exe nicht gefunden. PostgreSQL-Werkzeuge installieren oder Pdm:Backup:PgBinDirectory in server.json setzen.");
    }
}
