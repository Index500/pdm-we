using Pdm.Contracts;

namespace Pdm.Client;

/// <summary>Stand einer Datei im Arbeitsbereich gegenueber dem PDM (E13).</summary>
public enum LocalState
{
    /// <summary>Datei entspricht der neuesten Version im PDM.</summary>
    Current,
    /// <summary>Lokal geaendert und noch nicht eingecheckt (lokal neuer als die neueste Version).</summary>
    LocallyChanged,
    /// <summary>Im PDM gibt es eine neuere Version als die lokale Datei.</summary>
    Outdated,
    /// <summary>Datei ist noch nicht im PDM.</summary>
    NotInPdm,
    /// <summary>Im PDM, aber lokal nicht vorhanden.</summary>
    MissingLocally,
}

public sealed record LocalFileState(string? Path, string FolderPath, string FileName, LocalState State, WorkspaceEntry? Pdm, DateTime? LocalWriteUtc, long? Size);

/// <summary>
/// Ansicht "Arbeitsbereich" (E13): vergleicht die Dateien eines Auftragsordners mit dem Stand im PDM. Gleiche Groesse und
/// gleicher Inhalt (SHA-256) = aktuell; sonst entscheidet der Zeitpunkt, ob lokal geaendert oder veraltet. Ordner
/// "OldVersions" (Inventor) und "Veraltet" (Ableitungen) sowie Office-Sperrdateien werden uebergangen.
/// </summary>
public static class WorkspaceScan
{
    /// <summary>Dateien, die standardmaessig verglichen werden (CAD, Ableitungen, Office).</summary>
    public static readonly string[] DefaultExtensions =
        [".ipt", ".iam", ".idw", ".ipn", ".dwg", ".sza", ".kra", ".pdf", ".stp", ".step", ".dxf", ".xlsx", ".docx"];

    private static readonly string[] SkipFolders = ["OldVersions", "Veraltet"];

    public static async Task<IReadOnlyList<LocalFileState>> ScanAsync(PdmClient client, string orderFolder, bool allFiles = false,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        orderFolder = Path.GetFullPath(orderFolder).TrimEnd('\\', '/');
        var root = Path.GetDirectoryName(orderFolder) ?? throw new ArgumentException("Auftragsordner ohne übergeordneten Ordner.", nameof(orderFolder));
        progress?.Report("Lade den Stand im PDM ...");
        var entries = await client.GetWorkspaceAsync(Path.GetFileName(orderFolder), ct).ConfigureAwait(false);
        var byKey = entries.ToDictionary(e => Key(e.FolderPath, e.FileName), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<LocalFileState>();

        foreach (var path in Files(orderFolder))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (name.StartsWith("~$", StringComparison.Ordinal) || name.EndsWith(".lck", StringComparison.OrdinalIgnoreCase)) continue;
            if (!allFiles && !DefaultExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) continue;
            var folder = Path.GetDirectoryName(path)!.Substring(root.Length).Trim('\\', '/').Replace('\\', '/');
            var info = new FileInfo(path);
            var key = Key(folder, name);
            if (!byKey.TryGetValue(key, out var entry))
            {
                // Ableitungskopien des Workers (25031_rev.001.pdf ...) sind im PDM als Ableitung gefuehrt, nicht als Dokument
                if (IsDerivativeCopy(name)) continue;
                result.Add(new LocalFileState(path, folder, name, LocalState.NotInPdm, null, info.LastWriteTimeUtc, info.Length));
                continue;
            }
            seen.Add(key);
            progress?.Report("Vergleiche " + name);
            result.Add(new LocalFileState(path, folder, name, Classify(info, entry), entry, info.LastWriteTimeUtc, info.Length));
        }

        // Fehlt lokal: nur wenn die Datei wirklich nicht da ist (nicht, weil ihr Dateityp nicht verglichen wurde)
        foreach (var e in entries.Where(e => !seen.Contains(Key(e.FolderPath, e.FileName))
                                             && !File.Exists(Path.Combine(root, e.FolderPath.Replace('/', Path.DirectorySeparatorChar), e.FileName))))
        {
            result.Add(new LocalFileState(null, e.FolderPath, e.FileName, LocalState.MissingLocally, e, null, null));
        }
        return result.OrderBy(r => r.State).ThenBy(r => r.FolderPath, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.FileName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Gleicher Inhalt = aktuell (Hash nur bei gleicher Groesse); sonst lokal neuer = geaendert, aelter = veraltet.</summary>
    public static LocalState Classify(FileInfo file, WorkspaceEntry entry)
    {
        if (file.Length == entry.Size && string.Equals(FileHash.Sha256(file.FullName), entry.BlobHash, StringComparison.OrdinalIgnoreCase))
        {
            return LocalState.Current;
        }
        return file.LastWriteTimeUtc > DateTime.SpecifyKind(entry.VersionCreatedAtUtc, DateTimeKind.Utc) ? LocalState.LocallyChanged : LocalState.Outdated;
    }

    public static bool IsDerivativeCopy(string fileName) =>
        fileName.IndexOf("_rev.", StringComparison.OrdinalIgnoreCase) >= 0 || fileName.IndexOf("_ENTWURF", StringComparison.OrdinalIgnoreCase) >= 0;

    private static string Key(string folder, string file) => folder.Trim('/').ToUpperInvariant() + "/" + file.ToUpperInvariant();

    private static IEnumerable<string> Files(string folder)
    {
        string[] files, dirs;
        try { files = Directory.GetFiles(folder); dirs = Directory.GetDirectories(folder); }
        catch (Exception) { yield break; }
        foreach (var f in files) yield return f;
        foreach (var d in dirs.Where(d => !SkipFolders.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)))
        {
            foreach (var f in Files(d)) yield return f;
        }
    }
}
