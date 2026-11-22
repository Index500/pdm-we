using System.IO;
using System.Text.RegularExpressions;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>Ergebnis der Vorbereitung: Builder plus Hinweise fuer den Anwender.</summary>
public sealed record WorkspaceCheckInPlan(CheckInBuilder Builder, IReadOnlyList<string> Warnings);

/// <summary>Lage einer Datei im PDM (siehe <see cref="WorkspaceCheckIn.Locate"/>).</summary>
public sealed record WorkspaceLocation(string Root, string FolderPath, string OrderFolder, string FileName)
{
    /// <summary>Die Datei liegt im Wiederholteil-Ordner, gehoert also keinem Auftrag (siehe <see cref="RepeatParts"/>).</summary>
    public bool IsRepeatPart => RepeatParts.IsFolder(OrderFolder);
}

/// <summary>
/// Stellt einen Check-in aus ausgewaehlten Dateien im Arbeitsordner zusammen (Uebergangsloesung bis zu den Add-ins):
/// Inventor-Referenzen werden ueber Apprentice aufgeloest und mit eingecheckt (auch Zeichnung -> Modell),
/// Vorschaubilder kommen aus der Windows-Shell. Dateien ausserhalb des Arbeitsbereichs (z. B. Content Center)
/// werden nicht eingecheckt: In einer Baugruppe werden sie zu Bibliotheksteilen der Struktur (E9, Entscheidung 10),
/// sonst als Hinweis gemeldet.
/// </summary>
public static partial class WorkspaceCheckIn
{
    [GeneratedRegex(@"^\d{4,}(?:$|[\s_\-])")]
    private static partial Regex ProjectFolder();

    /// <summary>
    /// Arbeitsbereich zu einer Datei: das Verzeichnis UEBER dem Auftragsordner ("25031 - Autohaus Günster ...").
    /// So entsteht im Tresor "25031 - .../06_Zeichnungen/01_Baugruppe" und das Projekt wird automatisch zugeordnet.
    /// Ebenso zaehlt der Wiederholteil-Ordner ("Wiederholteile", 0.72.0): Was darin liegt, gehoert keinem Auftrag und
    /// wird von allen verwendet (siehe <see cref="RepeatParts"/>).
    /// </summary>
    public static string? FindWorkspaceRoot(string filePath)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        DirectoryInfo? repeat = null;
        for (var d = dir; d?.Parent is not null; d = d.Parent)
        {
            if (ProjectFolder().IsMatch(d.Name)) return d.Parent.FullName;
            // Der Wiederholteil-Ordner zaehlt nur, wenn er nicht selbst in einem Auftrag liegt: deshalb erst merken
            // und weiter nach oben suchen. So bleibt "25007\Wiederholteile" ein Unterordner des Auftrags 25007.
            repeat ??= RepeatParts.IsFolder(d.Name) ? d : null;
        }
        return repeat?.Parent?.FullName;
    }

    /// <summary>
    /// Lage einer Datei im PDM: Arbeitsbereich (wie <see cref="FindWorkspaceRoot"/>), Tresorordner ("25007/01_Baugruppe")
    /// und Auftragsordner ("25007"; bei Wiederholteilen "Wiederholteile"). null, wenn die Datei weder in einem
    /// Auftragsordner noch im Wiederholteil-Ordner liegt.
    /// </summary>
    public static WorkspaceLocation? Locate(string filePath)
    {
        var full = Path.GetFullPath(filePath);
        if (FindWorkspaceRoot(full) is not { } root) return null;
        var relative = Path.GetRelativePath(root, Path.GetDirectoryName(full)!).Replace('\\', '/');
        return new WorkspaceLocation(root, relative, relative.Split('/')[0], Path.GetFileName(full));
    }

    /// <param name="source">Leser fuer Inventor-Dateien; null = Apprentice (Explorer). Das Add-in gibt das laufende Inventor mit.</param>
    /// <param name="previews">Vorschaubilder; null = Windows-Shell.</param>
    public static WorkspaceCheckInPlan Prepare(string workspaceRoot, IEnumerable<string> files, IProgress<string>? progress = null,
        IInventorFileSource? source = null, IPreviewProvider? previews = null)
    {
        using var own = source is null && InventorFileReader.IsAvailable ? new InventorFileReader() : null;
        return PrepareCore(workspaceRoot, files, progress, source ?? own, previews ?? new ShellPreviewProvider());
    }

    /// <summary>
    /// Zeichnungen zu den Modellen eines Check-ins (0.56.0). Referenzen zeigen nur von der Zeichnung zum Modell, deshalb nimmt
    /// <see cref="Prepare"/> beim Einchecken einer Baugruppe keine Zeichnungen mit. Gesucht wird in den Auftragsordnern der Modelle:
    /// jede .idw, die direkt auf eines der Modelle verweist und noch nicht im Check-in ist. Unlesbare Zeichnungen werden uebergangen.
    /// </summary>
    /// <param name="skip">Zeichnungen, die nicht angeboten werden sollen (z. B. unveraendert schon im PDM).</param>
    public static IReadOnlyList<string> FindDrawings(string workspaceRoot, IEnumerable<string> files, IProgress<string>? progress = null,
        IInventorFileSource? source = null, Func<string, bool>? skip = null)
    {
        using var own = source is null && InventorFileReader.IsAvailable ? new InventorFileReader() : null;
        if ((source ?? own) is not { } reader) return [];
        var root = Path.GetFullPath(workspaceRoot).TrimEnd('\\', '/');
        var selected = new HashSet<string>(files.Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        var models = selected.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ipt" or ".iam"
                                         && f.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var orderFolders = models.Select(m => Path.GetRelativePath(root, m).Split(Path.DirectorySeparatorChar)[0])
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(o => Path.Combine(root, o)).Where(Directory.Exists);

        var result = new List<string>();
        foreach (var folder in orderFolders)
        {
            foreach (var drawing in Directory.EnumerateFiles(folder, "*.idw", SearchOption.AllDirectories))
            {
                var parts = Path.GetRelativePath(folder, drawing).Split(Path.DirectorySeparatorChar);
                if (parts.Any(p => p.Equals("OldVersions", StringComparison.OrdinalIgnoreCase) || p.Equals("Veraltet", StringComparison.OrdinalIgnoreCase))) continue;
                if (selected.Contains(drawing) || skip?.Invoke(drawing) == true) continue;
                progress?.Report("Suche Zeichnungen: " + Path.GetFileName(drawing));
                try
                {
                    if (reader.Read(drawing).References.Any(r => !r.Missing && models.Contains(Path.GetFullPath(r.Path)))) result.Add(drawing);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { /* unlesbar: nicht anbieten */ }
            }
        }
        return result.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static WorkspaceCheckInPlan PrepareCore(string workspaceRoot, IEnumerable<string> files, IProgress<string>? progress,
        IInventorFileSource? reader, IPreviewProvider previews)
    {
        var root = Path.GetFullPath(workspaceRoot).TrimEnd('\\', '/');
        var builder = new CheckInBuilder(root) { PreviewProvider = previews };
        var warnings = new List<string>();
        var queue = new Queue<string>(files.Select(Path.GetFullPath));
        var references = new List<(string Parent, string Child)>();
        var structures = new List<(string Parent, InventorStructureEntry Entry)>();
        var outside = new List<(string Parent, string Child)>();
        var library = new Dictionary<string, LibraryPart?>(StringComparer.OrdinalIgnoreCase);
        if (reader is null) warnings.Add("Inventor Apprentice nicht gefunden: Referenzen werden nicht erkannt.");

        while (queue.Count > 0)
        {
            var path = queue.Dequeue();
            if (builder.Contains(path)) continue;
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"Nicht eingecheckt (außerhalb des Arbeitsbereichs): {path}");
                continue;
            }
            if (!File.Exists(path))
            {
                warnings.Add($"Datei fehlt: {path}");
                continue;
            }

            progress?.Report("Lese " + Path.GetFileName(path));
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (reader is not null && InventorFileReader.IsInventorFile(path) && ext != ".dwg")
            {
                InventorFileInfo info;
                try
                {
                    info = reader.Read(path);
                }
                catch (Exception ex)
                {
                    warnings.Add($"Inventor-Datei nicht lesbar ({ex.Message}): {path}");
                    builder.AddFile(path, CadSystem.Inventor, KindFromExtension(ext));
                    continue;
                }
                builder.AddFile(path, CadSystem.Inventor, info.Kind, info.Properties, sheets: info.Sheets);
                if (info.Structure is not null) structures.AddRange(info.Structure.Select(e => (path, e)));
                foreach (var r in info.References)
                {
                    if (r.Missing) { warnings.Add($"{Path.GetFileName(path)}: Referenz fehlt: {r.Path}"); continue; }
                    // Begleitdateien der Simulation (AIP\FEA) sind keine Konstruktion: nicht einchecken, nicht
                    // verknuepfen, nicht bemaengeln - Inventor verwaltet sie selbst (0.68.0)
                    if (DocumentCopy.IsSimulationFile(r.Path)) continue;
                    var child = Path.GetFullPath(r.Path);
                    if (!child.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        outside.Add((path, child));
                        continue;
                    }
                    references.Add((path, child));
                    queue.Enqueue(child);
                }
            }
            else
            {
                var cad = ext is ".sza" or ".kra" ? CadSystem.HiCad : InventorFileReader.IsInventorFile(path) ? CadSystem.Inventor : CadSystem.None;
                builder.AddFile(path, cad, KindFromExtension(ext, Path.GetFileNameWithoutExtension(path)));
            }
        }

        foreach (var (parent, child) in references.Where(r => builder.Contains(r.Child)))
        {
            builder.AddReference(parent, child);
        }

        // Struktur (E9): Kinder im Arbeitsbereich als Datei, ausserhalb (Content Center, Bibliothek) als Bibliotheksteil
        var asLibrary = new HashSet<(string, string)>();
        foreach (var (parent, e) in structures)
        {
            var child = Path.GetFullPath(e.Path);
            if (builder.Contains(child))
            {
                builder.AddStructure(parent, child, e.Occurrences, e.BomStructure, e.ItemNumber, e.Quantity, e.TotalQuantity);
                continue;
            }
            if (child.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(child)) continue;
            if (!library.TryGetValue(child, out var part))
            {
                progress?.Report("Lese Bibliotheksteil " + Path.GetFileName(child));
                part = ReadLibraryPart(reader, child);
                library[child] = part;
            }
            if (part is null) continue;
            builder.AddLibraryPart(parent, part, e.Occurrences, e.BomStructure, e.ItemNumber, e.Quantity, e.TotalQuantity);
            asLibrary.Add((parent, child));
        }
        foreach (var (parent, child) in outside.Where(o => !asLibrary.Contains(o)))
        {
            warnings.Add($"{Path.GetFileName(parent)}: Referenz außerhalb des Arbeitsbereichs nicht verknüpft: {child}");
        }
        return new WorkspaceCheckInPlan(builder, warnings);
    }

    /// <summary>Datei ausserhalb des Arbeitsbereichs als Bibliotheksteil lesen (nur lesen, nie einchecken).</summary>
    private static LibraryPart? ReadLibraryPart(IInventorFileSource? reader, string path)
    {
        try
        {
            var props = reader?.Read(path).Properties;
            return LibraryParts.FromProperties(Path.GetFileName(path), props, always: true, sourcePath: path);
        }
        catch (Exception)
        {
            return LibraryParts.FromProperties(Path.GetFileName(path), null, always: true, sourcePath: path);
        }
    }

    /// <summary>
    /// Art aus der Endung. PDF/STEP/DXF sind nur dann Ableitungen, wenn der Name dem Muster der Ableitungen folgt
    /// ("_rev.001", "_ENTWURF"); ein Datenblatt-PDF ist ein sonstiges Dokument.
    /// </summary>
    public static DocumentKind KindFromExtension(string ext, string? name = null) => ext switch
    {
        ".pdf" or ".stp" or ".step" or ".dxf" when name is not null && !IsDerivativeName(name) => DocumentKind.Other,
        ".ipt" or ".kra" => DocumentKind.Part,
        ".iam" => DocumentKind.Assembly,
        ".idw" or ".dwg" => DocumentKind.Drawing,
        ".sza" => DocumentKind.Scene,
        ".pdf" or ".stp" or ".step" or ".dxf" => DocumentKind.Derived,
        _ => DocumentKind.Other,
    };

    private static bool IsDerivativeName(string name) =>
        name.Contains("_rev.", StringComparison.OrdinalIgnoreCase) || name.Contains("_ENTWURF", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_Blatt_", StringComparison.OrdinalIgnoreCase);
}
