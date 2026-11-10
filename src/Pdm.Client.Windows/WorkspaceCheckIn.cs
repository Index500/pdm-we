using System.IO;
using System.Text.RegularExpressions;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>Ergebnis der Vorbereitung: Builder plus Hinweise fuer den Anwender.</summary>
public sealed record WorkspaceCheckInPlan(CheckInBuilder Builder, IReadOnlyList<string> Warnings);

/// <summary>
/// Stellt einen Check-in aus ausgewaehlten Dateien im Arbeitsordner zusammen (Uebergangsloesung bis zu den Add-ins):
/// Inventor-Referenzen werden ueber Apprentice aufgeloest und mit eingecheckt (auch Zeichnung -> Modell),
/// Vorschaubilder kommen aus der Windows-Shell. Dateien ausserhalb des Arbeitsbereichs (z. B. Content Center)
/// werden nicht eingecheckt, sondern als Hinweis gemeldet.
/// </summary>
public static partial class WorkspaceCheckIn
{
    [GeneratedRegex(@"^\d{4,}(?:$|[\s_\-])")]
    private static partial Regex ProjectFolder();

    /// <summary>
    /// Arbeitsbereich zu einer Datei: das Verzeichnis UEBER dem Auftragsordner ("25031 - Autohaus Günster ...").
    /// So entsteht im Tresor "25031 - .../06_Zeichnungen/01_Baugruppe" und das Projekt wird automatisch zugeordnet.
    /// </summary>
    public static string? FindWorkspaceRoot(string filePath)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        for (var d = dir; d?.Parent is not null; d = d.Parent)
        {
            if (ProjectFolder().IsMatch(d.Name)) return d.Parent.FullName;
        }
        return null;
    }

    public static WorkspaceCheckInPlan Prepare(string workspaceRoot, IEnumerable<string> files, IProgress<string>? progress = null)
    {
        var root = Path.GetFullPath(workspaceRoot).TrimEnd('\\', '/');
        var builder = new CheckInBuilder(root) { PreviewProvider = new ShellPreviewProvider() };
        var warnings = new List<string>();
        var queue = new Queue<string>(files.Select(Path.GetFullPath));
        var references = new List<(string Parent, string Child)>();
        using var reader = InventorFileReader.IsAvailable ? new InventorFileReader() : null;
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
                foreach (var r in info.References)
                {
                    if (r.Missing) { warnings.Add($"{Path.GetFileName(path)}: Referenz fehlt: {r.Path}"); continue; }
                    var child = Path.GetFullPath(r.Path);
                    if (!child.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        warnings.Add($"{Path.GetFileName(path)}: Referenz außerhalb des Arbeitsbereichs nicht verknüpft: {child}");
                        continue;
                    }
                    references.Add((path, child));
                    queue.Enqueue(child);
                }
            }
            else
            {
                var cad = ext is ".sza" or ".kra" ? CadSystem.HiCad : InventorFileReader.IsInventorFile(path) ? CadSystem.Inventor : CadSystem.None;
                builder.AddFile(path, cad, KindFromExtension(ext));
            }
        }

        foreach (var (parent, child) in references.Where(r => builder.Contains(r.Child)))
        {
            builder.AddReference(parent, child);
        }
        return new WorkspaceCheckInPlan(builder, warnings);
    }

    private static DocumentKind KindFromExtension(string ext) => ext switch
    {
        ".ipt" or ".kra" => DocumentKind.Part,
        ".iam" => DocumentKind.Assembly,
        ".idw" or ".dwg" => DocumentKind.Drawing,
        ".sza" => DocumentKind.Scene,
        ".pdf" or ".stp" or ".step" or ".dxf" => DocumentKind.Derived,
        _ => DocumentKind.Other,
    };
}
