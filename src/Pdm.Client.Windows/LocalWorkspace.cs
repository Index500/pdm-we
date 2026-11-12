using System.IO;
using System.Text.Json;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>
/// Arbeitsbereiche dieses Rechners (Ordner "Aufträge" aus client.json, vom Setup eingetragen). Ueberschreibbar mit der
/// Umgebungsvariablen PDM_WORKSPACES (mehrere durch ";") - fuer Tests an Kopien, damit nie echte Auftraege beruehrt werden.
/// </summary>
public static class LocalWorkspace
{
    public const string OverrideVariable = "PDM_WORKSPACES";

    public static IReadOnlyList<string> Roots()
    {
        var env = Environment.GetEnvironmentVariable(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(env))
        {
            return env.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(Directory.Exists).ToList();
        }
        try
        {
            if (!File.Exists(PdmPaths.ClientConfigFile)) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(PdmPaths.ClientConfigFile));
            return doc.RootElement.TryGetProperty("Workspaces", out var w) && w.ValueKind == JsonValueKind.Array
                ? w.EnumerateArray().Select(e => e.GetString()).Where(s => !string.IsNullOrWhiteSpace(s) && Directory.Exists(s)).Select(s => s!).ToList()
                : [];
        }
        catch (Exception) { return []; }
    }

    /// <summary>Auftragsordner zur Projektnummer ("25031 - …"), bis zwei Ebenen unter den Arbeitsbereichen (z. B. Aufträge\2025).</summary>
    public static string? FindOrderFolder(string projectNumber, IReadOnlyList<string>? roots = null) =>
        Dirs(roots ?? Roots()).FirstOrDefault(d =>
        {
            var name = Path.GetFileName(d);
            return name.StartsWith(projectNumber, StringComparison.OrdinalIgnoreCase)
                   && (name.Length == projectNumber.Length || !char.IsDigit(name[projectNumber.Length]));
        });

    /// <summary>
    /// Lokale Datei zu einem PDM-Dokument: Der erste Ordner des Tresorpfads ist der Auftragsordner ("25031 - Autohaus …"),
    /// gesucht unter den Arbeitsbereichen. Ergebnis mit dem Arbeitsbereich (Ordner ueber dem Auftragsordner) fuer den Check-in.
    /// </summary>
    public static (string WorkspaceRoot, string Path)? FindFile(string folderPath, string fileName, IReadOnlyList<string>? roots = null)
    {
        var parts = folderPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        foreach (var order in Dirs(roots ?? Roots()).Where(d => string.Equals(Path.GetFileName(d), parts[0], StringComparison.OrdinalIgnoreCase)))
        {
            var root = Path.GetDirectoryName(order)!;
            var path = Path.Combine([root, .. parts, fileName]);
            if (File.Exists(path)) return (root, path);
        }
        return null;
    }

    private static IEnumerable<string> Dirs(IReadOnlyList<string> roots)
    {
        foreach (var root in roots)
        {
            foreach (var d in SafeDirs(root))
            {
                yield return d;
                foreach (var sub in SafeDirs(d)) yield return sub;
            }
        }
    }

    private static string[] SafeDirs(string root)
    {
        try { return Directory.GetDirectories(root); } catch (Exception) { return []; }
    }
}
