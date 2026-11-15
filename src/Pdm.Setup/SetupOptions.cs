using Pdm.Contracts;

namespace Pdm.Setup;

/// <summary>Installationsarten (Erweiterungsplan §9.1).</summary>
public enum SetupMode
{
    /// <summary>Server + Arbeitsplatz auf diesem Rechner (Entscheidung 11: vorerst der CAD-Rechner).</summary>
    Complete,
    /// <summary>Nur Explorer (weitere Rechner), verbindet sich mit einem vorhandenen Server.</summary>
    Workstation,
    /// <summary>Nur der Server (eigener Server-PC, spaeter).</summary>
    Server,
}

public enum DatabaseKind { Postgres, Sqlite }

/// <summary>Zugang zur vorhandenen PostgreSQL. Das Admin-Passwort wird nur zum Anlegen benutzt und nie gespeichert.</summary>
public sealed record PostgresOptions(string Host = "localhost", int Port = 5432, string AdminUser = "postgres", string AdminPassword = "",
    string Database = "pdm_we", string AppUser = "pdm_app");

public sealed record SetupOptions
{
    public SetupMode Mode { get; init; } = SetupMode.Complete;

    public string InstallDirectory { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), PdmPaths.ProductName);

    public string DataDirectory { get; init; } = PdmPaths.DataDirectory;

    public string VaultDirectory { get; init; } = @"C:\PDM\Tresor";

    public int Port { get; init; } = PdmPaths.DefaultPort;

    /// <summary>Server, mit dem sich ein reiner Arbeitsplatz verbindet (z. B. http://pdm-server:5189/).</summary>
    public string ServerUrl { get; init; } = "";

    public DatabaseKind Database { get; init; } = DatabaseKind.Postgres;

    public PostgresOptions Postgres { get; init; } = new();

    /// <summary>Ziel der taeglichen Sicherung (leer = keine). Besser NAS oder externe Platte als derselbe Rechner.</summary>
    public string BackupTarget { get; init; } = "";

    public string BackupTime { get; init; } = "21:00";

    /// <summary>Worker fuer Ableitungen (braucht Inventor auf diesem Rechner, Entscheidung 8: der CAD-Rechner).</summary>
    public bool InstallWorker { get; init; } = InventorInstalled;

    /// <summary>Ordner mit den Auftragsordnern (z. B. „…\Aufträge“): Dorthin kopiert der Worker freigegebene PDF/DWG/STEP/DXF.</summary>
    public string OrderFolder { get; init; } = "";

    public static bool InventorInstalled => Type.GetTypeFromProgID("Inventor.Application") is not null;

    /// <summary>Probeinstallation: nur Dateien und Einstellungen, kein Dienst, keine Firewall, keine Registry (fuer Tests, ohne Adminrechte).</summary>
    public bool Sandbox { get; init; }

    public bool HasServer => Mode is SetupMode.Complete or SetupMode.Server;

    public bool HasExplorer => Mode is SetupMode.Complete or SetupMode.Workstation;

    public bool HasWorker => HasExplorer && InstallWorker;

    public string WorkerProgramDirectory => Path.Combine(InstallDirectory, "Worker");

    public string WorkerExe => Path.Combine(WorkerProgramDirectory, "PdmWorker.exe");

    public string ServerProgramDirectory => Path.Combine(InstallDirectory, "Server");

    public string ExplorerProgramDirectory => Path.Combine(InstallDirectory, "Explorer");

    /// <summary>PDM-Add-in fuer Inventor 2025 (nur an Arbeitsplaetzen mit Inventor).</summary>
    public string InventorProgramDirectory => Path.Combine(InstallDirectory, "Inventor");

    public string ServerExe => Path.Combine(ServerProgramDirectory, "PdmServer.exe");

    /// <summary>
    /// Server-Programmordner vollstaendig (Startdatei und Programm)? Ein abgebrochenes Update kann die exe stehen lassen und
    /// die dll entfernen (14.11.2026: altes Setup 0.5.0 versehentlich gestartet) - dann laeuft die Sicherung damit nicht.
    /// </summary>
    public bool ServerProgramComplete => File.Exists(ServerExe) && File.Exists(Path.Combine(ServerProgramDirectory, "PdmServer.dll"));

    public string ExplorerExe => Path.Combine(ExplorerProgramDirectory, "PdmExplorer.exe");

    public string ServerConfigFile => Path.Combine(DataDirectory, "server.json");

    public string ClientConfigFile => Path.Combine(DataDirectory, "client.json");

    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    public string UninstallScript => Path.Combine(InstallDirectory, "Deinstallieren.ps1");

    /// <summary>Adresse, unter der dieser Rechner den eigenen Server erreicht.</summary>
    public string LocalServerUrl => $"http://localhost:{Port}/";

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(InstallDirectory)) errors.Add("Programmordner fehlt.");
        if (string.IsNullOrWhiteSpace(DataDirectory)) errors.Add("Datenordner fehlt.");
        if (HasServer)
        {
            if (string.IsNullOrWhiteSpace(VaultDirectory)) errors.Add("Tresor-Ordner fehlt.");
            if (Port is < 1024 or > 65535) errors.Add("Port muss zwischen 1024 und 65535 liegen.");
            if (Database == DatabaseKind.Postgres)
            {
                if (!Names.IsValid(Postgres.Database)) errors.Add("Datenbankname: nur Kleinbuchstaben, Ziffern und _.");
                if (!Names.IsValid(Postgres.AppUser)) errors.Add("Datenbankbenutzer: nur Kleinbuchstaben, Ziffern und _.");
                if (string.IsNullOrEmpty(Postgres.AdminPassword) && !Sandbox) errors.Add("Passwort des PostgreSQL-Administrators fehlt.");
            }
            if (!string.IsNullOrWhiteSpace(BackupTarget) && !TimeOnly.TryParse(BackupTime, out _)) errors.Add("Uhrzeit der Sicherung ungültig (z. B. 21:00).");
        }
        if (Mode == SetupMode.Workstation && !Uri.TryCreate(ServerUrl, UriKind.Absolute, out _)) errors.Add("Serveradresse fehlt oder ist ungültig (z. B. http://pdm-server:5189/).");
        return errors;
    }
}

internal static class Names
{
    public static bool IsValid(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 63 && (char.IsAsciiLetterLower(name[0]) || name[0] == '_')
        && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');
}
