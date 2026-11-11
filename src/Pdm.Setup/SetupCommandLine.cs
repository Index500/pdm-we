using System.IO;

namespace Pdm.Setup;

/// <summary>
/// Aufruf ohne Oberflaeche, z. B. fuer Tests und Verteilung:
/// <code>
/// PDM-WE-Setup.exe /quiet /mode=workstation /server=http://pdm-server:5189/ /log=C:\Temp\setup.log
/// PDM-WE-Setup.exe /quiet /mode=complete /db=postgres /pgpasswordenv=PG_ADMIN /vault=D:\PDM\Tresor /backup=\\nas\pdm
/// PDM-WE-Setup.exe /quiet /sandbox=C:\Temp\Probe        Probeinstallation ohne Systemeingriffe und ohne Adminrechte
/// </code>
/// Das PostgreSQL-Admin-Passwort steht nie in der Kommandozeile, sondern in einer Umgebungsvariable (/pgpasswordenv=NAME).
/// </summary>
public sealed record SetupCommandLine(SetupOptions Options, bool Quiet, string? PayloadFile, string? LogFile)
{
    public static SetupCommandLine Parse(IEnumerable<string> args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in args)
        {
            var a = raw.TrimStart('/', '-');
            var eq = a.IndexOf('=');
            map[eq < 0 ? a : a[..eq]] = eq < 0 ? "" : a[(eq + 1)..].Trim('"');
        }
        string? Get(string key) => map.TryGetValue(key, out var v) && v.Length > 0 ? v : null;

        var o = new SetupOptions();
        if (Get("sandbox") is { } sandbox)
        {
            sandbox = Path.GetFullPath(sandbox);
            o = o with
            {
                Sandbox = true,
                InstallDirectory = Path.Combine(sandbox, "Programme"),
                DataDirectory = Path.Combine(sandbox, "Daten"),
                VaultDirectory = Path.Combine(sandbox, "Tresor"),
                Database = DatabaseKind.Sqlite,
            };
        }
        if (Get("mode") is { } mode)
        {
            o = o with
            {
                Mode = mode.ToLowerInvariant() switch
                {
                    "complete" or "alles" => SetupMode.Complete,
                    "workstation" or "arbeitsplatz" => SetupMode.Workstation,
                    "server" => SetupMode.Server,
                    _ => throw new ArgumentException("Unbekannte Installationsart: " + mode),
                },
            };
        }
        if (Get("db") is { } db) o = o with { Database = db.Equals("sqlite", StringComparison.OrdinalIgnoreCase) ? DatabaseKind.Sqlite : DatabaseKind.Postgres };
        var pg = o.Postgres;
        if (Get("pghost") is { } h) pg = pg with { Host = h };
        if (Get("pgport") is { } pp && int.TryParse(pp, out var pport)) pg = pg with { Port = pport };
        if (Get("pguser") is { } u) pg = pg with { AdminUser = u };
        if (Get("pgdatabase") is { } d) pg = pg with { Database = d };
        if (Get("pgpasswordenv") is { } env) pg = pg with { AdminPassword = Environment.GetEnvironmentVariable(env) ?? "" };
        o = o with { Postgres = pg };
        if (Get("vault") is { } vault) o = o with { VaultDirectory = vault };
        if (Get("port") is { } port && int.TryParse(port, out var p)) o = o with { Port = p };
        if (Get("server") is { } server) o = o with { ServerUrl = server };
        if (Get("installdir") is { } dir) o = o with { InstallDirectory = dir };
        if (Get("backup") is { } backup) o = o with { BackupTarget = backup };
        if (Get("backuptime") is { } time) o = o with { BackupTime = time };
        if (Get("worker") is { } worker) o = o with { InstallWorker = worker.Equals("yes", StringComparison.OrdinalIgnoreCase) || worker.Equals("ja", StringComparison.OrdinalIgnoreCase) };
        if (Get("orders") is { } orders) o = o with { OrderFolder = orders };

        return new SetupCommandLine(o, map.ContainsKey("quiet"), Get("payload"), Get("log"));
    }
}
