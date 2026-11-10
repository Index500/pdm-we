namespace Pdm.Contracts;

/// <summary>
/// Feste Orte einer Installation (Erweiterungsplan §9). Programme liegen unter "Program Files", alles Veraenderliche
/// (Einstellungen, Protokolle, Sicherungen vor Updates) unter ProgramData, damit Updates es nicht ueberschreiben.
/// Fuer Tests und Probeinstallationen laesst sich der Datenordner mit der Umgebungsvariable PDM_DATA_DIR umlenken.
/// </summary>
public static class PdmPaths
{
    public const string ProductName = "PDM W+E";

    /// <summary>Name des Windows-Dienstes.</summary>
    public const string ServiceName = "PdmWE";

    public const string ServiceDisplayName = "PDM W+E Server";

    public const int DefaultPort = 5189;

    public static string DataDirectory =>
        Environment.GetEnvironmentVariable("PDM_DATA_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductName);

    /// <summary>Einstellungen des Servers (Datenbank, Tresor, Port). Nur fuer Administratoren und den Dienst lesbar.</summary>
    public static string ServerConfigFile => Path.Combine(DataDirectory, "server.json");

    /// <summary>Einstellungen der Arbeitsplaetze (Serveradresse).</summary>
    public static string ClientConfigFile => Path.Combine(DataDirectory, "client.json");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");
}
