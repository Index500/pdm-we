using System.Security.Cryptography;
using Pdm.Contracts;

namespace Pdm.Client;

/// <summary>SHA-256 von Dateien, so wie der Tresor sie adressiert (64 Kleinbuchstaben-Hex).</summary>
public static class FileHash
{
    public static string Sha256(string path)
    {
        using var sha = SHA256.Create();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        return Hex(sha.ComputeHash(stream));
    }

    public static string Sha256(byte[] content)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(content));
    }

    private static string Hex(byte[] hash)
    {
        var sb = new System.Text.StringBuilder(64);
        foreach (var b in hash) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }
}

/// <summary>
/// Erzeugt ein Vorschaubild (PNG) fuer eine Datei. Windows-Vorschaubild im Explorer (Inventor),
/// HiCAD liefert es per SnapShot direkt (AddFile mit previewPng). null = keine Vorschau verfuegbar.
/// </summary>
public interface IPreviewProvider
{
    byte[]? TryCreatePng(string filePath);
}

/// <summary>
/// Stellt einen Check-in aus lokalen Dateien zusammen und fuehrt ihn aus (Konzept §6):
/// Hashes berechnen -> fehlende Inhalte hochladen -> EIN transaktionaler Check-in.
/// Die CAD-Add-ins liefern Dateien, Eigenschaften und Referenzen; alles Weitere passiert hier.
/// </summary>
public sealed class CheckInBuilder
{
    private readonly List<Entry> _entries = new();
    private readonly Dictionary<string, Entry> _byPath = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Lokaler Arbeitsbereich; Tresorordner werden relativ dazu gebildet.</summary>
    public string WorkspaceRoot { get; }

    /// <summary>Optional: erzeugt Vorschaubilder fuer Dateien ohne mitgeliefertes Bild.</summary>
    public IPreviewProvider? PreviewProvider { get; set; }

    public CheckInBuilder(string workspaceRoot)
    {
        WorkspaceRoot = Path.GetFullPath(workspaceRoot).TrimEnd('\\', '/');
    }

    /// <summary>Fuegt eine Datei hinzu (mehrfaches Hinzufuegen derselben Datei ist erlaubt und wird zusammengefasst).</summary>
    public CheckInBuilder AddFile(string localPath, CadSystem cadSystem, DocumentKind kind, IReadOnlyDictionary<string, string>? properties = null,
        byte[]? previewPng = null, IReadOnlyList<SheetInfo>? sheets = null)
    {
        var full = Path.GetFullPath(localPath);
        if (!full.StartsWith(WorkspaceRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Datei liegt ausserhalb des Arbeitsbereichs {WorkspaceRoot}: {full}", nameof(localPath));
        }
        if (!File.Exists(full)) throw new FileNotFoundException("Datei nicht gefunden.", full);

        if (!_byPath.TryGetValue(full, out var entry))
        {
            entry = new Entry(full, cadSystem, kind);
            _entries.Add(entry);
            _byPath[full] = entry;
        }
        if (properties is not null) entry.Properties = properties;
        if (previewPng is not null) entry.Preview = previewPng;
        if (sheets is not null) entry.Sheets = sheets;
        return this;
    }

    /// <summary>Ist die Datei bereits im Check-in enthalten?</summary>
    public bool Contains(string localPath) => _byPath.ContainsKey(Path.GetFullPath(localPath));

    /// <summary>Alle Dateien dieses Check-ins (vollstaendige lokale Pfade).</summary>
    public IReadOnlyList<string> LocalPaths => _byPath.Keys.ToList();

    /// <summary>Haelt fest, dass <paramref name="parentPath"/> die Datei <paramref name="childPath"/> referenziert (beide muessen hinzugefuegt sein).</summary>
    public CheckInBuilder AddReference(string parentPath, string childPath)
    {
        var parent = Get(parentPath);
        var child = Get(childPath);
        if (!parent.References.Contains(child.FullPath)) parent.References.Add(child.FullPath);
        return this;
    }

    /// <summary>
    /// Strukturposition (E9): <paramref name="parentPath"/> enthaelt <paramref name="childPath"/> (beide hinzugefuegt).
    /// Mengen und Pos.-Nr. wie im CAD; mehrfacher Aufruf fuer dasselbe Kind ersetzt die Position.
    /// </summary>
    public CheckInBuilder AddStructure(string parentPath, string childPath, int occurrences, BomStructure bomStructure = BomStructure.Normal,
        string? itemNumber = null, decimal? quantity = null, string? totalQuantity = null)
    {
        var parent = Get(parentPath);
        var child = Get(childPath);
        parent.Structure.RemoveAll(p => p.Child == child.FullPath);
        parent.Structure.Add(new StructureEntry(child.FullPath, null, occurrences, bomStructure, itemNumber, quantity, totalQuantity));
        return this;
    }

    /// <summary>
    /// Strukturposition mit einem Bibliotheksteil (Normteil/Kaufteil, das nicht eingecheckt wird). <paramref name="within"/>:
    /// Position der Szenen-Baugruppe, in der es steckt (HiCAD, E7g); je Baugruppe einmal.
    /// </summary>
    public CheckInBuilder AddLibraryPart(string parentPath, LibraryPart part, int occurrences, BomStructure bomStructure = BomStructure.Purchased,
        string? itemNumber = null, decimal? quantity = null, string? totalQuantity = null, string? within = null)
    {
        var parent = Get(parentPath);
        parent.Structure.RemoveAll(p => p.Library is not null && p.Within == within
                                        && LibraryParts.NormalizeKey(p.Library.Key) == LibraryParts.NormalizeKey(part.Key));
        parent.Structure.Add(new StructureEntry(null, part, occurrences, bomStructure, itemNumber, quantity, totalQuantity, Within: within));
        return this;
    }

    /// <summary>
    /// Strukturposition mit einem Teil innerhalb einer HiCAD-Szene (Entscheidung 15); je Position und Baugruppe
    /// (<paramref name="within"/>, E7g) einmal.
    /// </summary>
    public CheckInBuilder AddScenePart(string parentPath, ScenePart part, int occurrences, BomStructure bomStructure = BomStructure.Normal,
        string? within = null)
    {
        var parent = Get(parentPath);
        parent.Structure.RemoveAll(p => p.Part is not null && p.Within == within && string.Equals(p.Part.Position, part.Position, StringComparison.Ordinal));
        parent.Structure.Add(new StructureEntry(null, null, occurrences, bomStructure, part.Position, occurrences, null, part, within));
        return this;
    }

    public int Count => _entries.Count;

    /// <summary>Berechnet Hashes und baut den Request (ohne Serverkontakt).</summary>
    public CheckInRequest BuildRequest(string? comment = null, bool keepLocked = false)
    {
        var files = new List<CheckInFile>(_entries.Count);
        foreach (var e in _entries)
        {
            e.Hash ??= FileHash.Sha256(e.FullPath);
            if (e.Preview is null && !e.PreviewTried && PreviewProvider is not null)
            {
                e.PreviewTried = true;
                try { e.Preview = PreviewProvider.TryCreatePng(e.FullPath); } catch { /* Vorschau ist optional */ }
            }
            if (e.Preview is not null) e.PreviewHash ??= FileHash.Sha256(e.Preview);
            var relative = e.FullPath.Substring(WorkspaceRoot.Length + 1);
            var folder = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
            files.Add(new CheckInFile(
                ClientId: e.FullPath,
                FolderPath: folder,
                FileName: Path.GetFileName(e.FullPath),
                CadSystem: e.CadSystem,
                Kind: e.Kind,
                BlobHash: e.Hash,
                Size: new FileInfo(e.FullPath).Length,
                Properties: e.Properties,
                References: e.References.Count == 0 ? null : e.References.ToList(),
                PreviewHash: e.PreviewHash,
                Sheets: e.Sheets is { Count: > 0 } ? e.Sheets : null,
                Structure: e.Structure.Count == 0 ? null : e.Structure.ToList()));
        }
        return new CheckInRequest(files, comment, keepLocked);
    }

    /// <summary>Kompletter Ablauf: Request bauen, fehlende Inhalte hochladen, einchecken.</summary>
    public async Task<CheckInSummary> ExecuteAsync(PdmClient client, string? comment = null, bool keepLocked = false,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var request = BuildRequest(comment, keepLocked);
        var allHashes = request.Files.Select(f => f.BlobHash).Concat(request.Files.Where(f => f.PreviewHash is not null).Select(f => f.PreviewHash!));
        var missing = new HashSet<string>(await client.GetMissingBlobsAsync(allHashes, ct).ConfigureAwait(false));
        var uploaded = 0;
        long uploadedBytes = 0;
        foreach (var file in request.Files.Where(f => missing.Remove(f.BlobHash)))
        {
            progress?.Report($"Lade hoch: {file.FileName}");
            await client.UploadBlobAsync(file.BlobHash, file.ClientId, ct).ConfigureAwait(false);
            uploaded++;
            uploadedBytes += file.Size;
        }
        foreach (var e in _entries.Where(e => e.PreviewHash is not null && missing.Remove(e.PreviewHash)))
        {
            await client.UploadBlobAsync(e.PreviewHash!, e.Preview!, ct).ConfigureAwait(false);
        }
        progress?.Report($"Checke {request.Files.Count} Dateien ein ...");
        var result = await client.CheckInAsync(request, ct).ConfigureAwait(false);
        return new CheckInSummary(result, uploaded, uploadedBytes);
    }

    private Entry Get(string path) =>
        _byPath.TryGetValue(Path.GetFullPath(path), out var e)
            ? e
            : throw new ArgumentException("Datei ist nicht im Check-in enthalten: " + path, nameof(path));

    private sealed class Entry(string fullPath, CadSystem cadSystem, DocumentKind kind)
    {
        public string FullPath { get; } = fullPath;
        public CadSystem CadSystem { get; } = cadSystem;
        public DocumentKind Kind { get; } = kind;
        public IReadOnlyDictionary<string, string>? Properties { get; set; }
        public List<string> References { get; } = new();
        public string? Hash { get; set; }
        public byte[]? Preview { get; set; }
        public bool PreviewTried { get; set; }
        public string? PreviewHash { get; set; }
        public IReadOnlyList<SheetInfo>? Sheets { get; set; }
        public List<StructureEntry> Structure { get; } = new();
    }
}

/// <summary>Ergebnis eines Check-ins inkl. Uebertragungsstatistik.</summary>
public sealed record CheckInSummary(CheckInResult Result, int UploadedFiles, long UploadedBytes)
{
    public int NewVersions => Result.Files.Count(f => f.NewVersion);
}
