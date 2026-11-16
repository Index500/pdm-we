using System.IO;
using System.IO.Compression;
using ClosedXML.Excel;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>Was in den Export kommt.</summary>
public sealed record ExportOptions(bool Cad = true, bool Derivatives = true, bool Boms = true, bool Zip = false);

/// <summary>Ergebnis: Ordner bzw. ZIP-Datei, Anzahl Dateien, Hinweise (aus dem Plan und vom Arbeitsplatz).</summary>
public sealed record ExportResult(string Path, int Files, IReadOnlyList<string> Notes);

/// <summary>
/// Vollstaendiger Export eines Projekts in einen Ordner (oder eine ZIP-Datei):
/// <code>
/// 25031 - Werkstatt (freigegeben) 2026-11-16\
///   CAD\01_Baugruppe\25031.iam ...           Dateien wie im Auftragsordner, je Dokument die exportierte Version
///   Ableitungen\PDF\25031_rev.001.pdf ...     Ableitungen genau dieser Version, nach Format
///   Stuecklisten\Stueckliste 25031.xlsx       je oberster Baugruppe/Szene
///   Inhalt.xlsx                               jede Datei mit Nummer, Index, Version, Freigabe und SHA-256; Hinweise
/// </code>
/// Inhalte kommen aus dem Tresor und werden nach dem Laden gegen ihre Pruefsumme geprueft.
/// </summary>
public static class ProjectExport
{
    public static string FolderName(ExportPlan plan, DateTime date) =>
        Safe($"{plan.Project.Number} - {plan.Project.Name} ({(plan.Scope == ExportScope.Released ? "freigegeben" : "Arbeitsstand")}) {date:yyyy-MM-dd}");

    public static async Task<ExportResult> RunAsync(PdmClient client, ExportPlan plan, string targetDirectory, ExportOptions options,
        IProgress<string>? progress = null, Func<string, Task>? beforePack = null, CancellationToken ct = default)
    {
        var root = Path.Combine(targetDirectory, FolderName(plan, DateTime.Now));
        var zipPath = root + ".zip";
        if (Directory.Exists(root) || (options.Zip && File.Exists(zipPath)))
        {
            throw new InvalidOperationException($"{(options.Zip ? zipPath : root)} gibt es schon – bitte einen anderen Zielordner wählen oder den alten Export wegräumen.");
        }
        Directory.CreateDirectory(root);
        var notes = new List<string>(plan.Notes);
        var rows = new List<object?[]>();
        var count = 0;
        try
        {
            var i = 0;
            foreach (var f in plan.Files)
            {
                i++;
                if (options.Cad)
                {
                    progress?.Report($"Lade {f.FileName} ({i}/{plan.Files.Count}) ...");
                    var rel = Path.Combine("CAD", Relative(f.FolderPath), Safe(f.FileName));
                    await DownloadAsync(client, f.BlobHash, Path.Combine(root, rel), ct).ConfigureAwait(false);
                    rows.Add(Row(f, rel, "CAD", f.BlobHash, f.Size));
                    count++;
                }
                if (options.Derivatives)
                {
                    foreach (var d in f.Derivatives)
                    {
                        var rel = Path.Combine("Ableitungen", d.Format.ToString().ToUpperInvariant(), Safe(d.FileName));
                        if (File.Exists(Path.Combine(root, rel))) rel = Path.Combine("Ableitungen", d.Format.ToString().ToUpperInvariant(), Safe(f.Document.Number + "_" + d.FileName));
                        await DownloadAsync(client, d.BlobHash, Path.Combine(root, rel), ct).ConfigureAwait(false);
                        rows.Add(Row(f, rel, d.Format.ToString().ToUpperInvariant(), d.BlobHash, d.Size));
                        count++;
                    }
                }
            }

            if (options.Boms)
            {
                var head = new BomHead(plan.Project.Number, plan.Project.Customer, plan.Project.Name, Environment.UserName, DateTime.Now);
                foreach (var top in plan.Files.Where(f => f.IsTop))
                {
                    progress?.Report($"Stückliste {top.FileName} ...");
                    var bom = await client.GetBomAsync(top.Document.Id).ConfigureAwait(false);
                    if (bom.Rows.Count == 0) continue;
                    if (bom.Version != top.Version)
                    {
                        notes.Add($"Stückliste {top.Document.Number} {top.FileName}: zeigt die neueste Version {bom.Version}, exportiert ist Version {top.Version}");
                    }
                    var rel = Path.Combine("Stücklisten", Safe($"Stückliste {Path.GetFileNameWithoutExtension(top.FileName)}.xlsx"));
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, rel))!);
                    BomExcel.Write(bom, head, null, Path.Combine(root, rel));
                    rows.Add(Row(top, rel, "Stückliste", FileHash.Sha256(Path.Combine(root, rel)), new FileInfo(Path.Combine(root, rel)).Length));
                    count++;
                }
            }

            if (beforePack is not null) await beforePack(root).ConfigureAwait(false);     // z. B. Zeichnungsliste mit der Vorlage des Explorers

            progress?.Report("Schreibe Inhalt.xlsx ...");
            WriteIndex(Path.Combine(root, "Inhalt.xlsx"), plan, rows, notes);

            if (!options.Zip) return new ExportResult(root, count, notes);
            progress?.Report("Packe ZIP ...");
            ZipFile.CreateFromDirectory(root, zipPath, CompressionLevel.Optimal, includeBaseDirectory: true);
            Directory.Delete(root, recursive: true);
            return new ExportResult(zipPath, count, notes);
        }
        catch
        {
            try { Directory.Delete(root, recursive: true); } catch (Exception) { }
            try { if (options.Zip) File.Delete(zipPath); } catch (Exception) { }
            throw;
        }
    }

    private static async Task DownloadAsync(PdmClient client, string hash, string path, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await client.DownloadBlobAsync(hash, path, ct).ConfigureAwait(false);
        if (!string.Equals(FileHash.Sha256(path), hash, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"{Path.GetFileName(path)}: Inhalt beschädigt (Prüfsumme stimmt nicht).");
        }
        File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
    }

    private static object?[] Row(ExportFile f, string path, string what, string hash, long size) =>
    [
        f.Document.Number, path, what, f.Revision ?? "", f.Version, StateText(f.Document.State),
        f.ReleasedAtUtc?.ToLocalTime().ToString("dd.MM.yyyy"), f.ReleasedBy is { } by ? by[(by.LastIndexOf('\\') + 1)..] : "",
        f.CheckedInAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm"), size, hash,
    ];

    private static void WriteIndex(string path, ExportPlan plan, List<object?[]> rows, List<string> notes)
    {
        using var book = new XLWorkbook();
        var sheet = book.Worksheets.Add("Inhalt");
        sheet.Cell(1, 1).Value = $"{plan.Project.Number} {plan.Project.Name}" + (plan.Project.Customer is { } c ? $" · {c}" : "");
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 13;
        sheet.Cell(2, 1).Value = $"Export {(plan.Scope == ExportScope.Released ? "der freigegebenen Stände" : "der neuesten Stände")} am {DateTime.Now:dd.MM.yyyy HH:mm} von {Environment.UserName}";
        string[] headers = ["Nummer", "Datei", "Art", "Index", "Version", "Status", "Freigegeben am", "von", "Eingecheckt", "Größe (Byte)", "SHA-256"];
        for (var c2 = 0; c2 < headers.Length; c2++) sheet.Cell(4, c2 + 1).Value = headers[c2];
        var r = 5;
        foreach (var row in rows)
        {
            for (var c2 = 0; c2 < row.Length; c2++)
            {
                var cell = sheet.Cell(r, c2 + 1);
                switch (row[c2])
                {
                    case null: break;
                    case int n: cell.Value = n; break;
                    case long l: cell.Value = l; break;
                    default: cell.Value = row[c2]!.ToString(); break;
                }
            }
            r++;
        }
        sheet.Range(4, 1, Math.Max(4, r - 1), headers.Length).SetAutoFilter();
        sheet.Row(4).Style.Font.Bold = true;
        sheet.Row(4).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF4");
        sheet.SheetView.FreezeRows(4);
        sheet.Columns(1, headers.Length - 1).AdjustToContents(4, Math.Min(r, 400), 8, 70);
        sheet.Column(headers.Length).Width = 66;

        var hints = book.Worksheets.Add("Hinweise");
        hints.Cell(1, 1).Value = notes.Count == 0 ? "Keine Hinweise – alle Stände passen zusammen." : "Hinweise";
        hints.Cell(1, 1).Style.Font.Bold = true;
        for (var n = 0; n < notes.Count; n++) hints.Cell(n + 2, 1).Value = notes[n];
        hints.Column(1).Width = 140;
        book.SaveAs(path);
    }

    /// <summary>Ordner ohne den Auftragsordner vorn ("25031 - Werkstatt/01_Baugruppe" -> "01_Baugruppe").</summary>
    private static string Relative(string folderPath)
    {
        var parts = folderPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return Path.Combine(parts.Skip(1).Select(Safe).ToArray());
    }

    private static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
    }

    private static string StateText(LifecycleState s) => s switch
    {
        LifecycleState.InWork => "In Arbeit",
        LifecycleState.InReview => "In Prüfung",
        LifecycleState.Released => "Freigegeben",
        LifecycleState.Obsolete => "Ungültig",
        _ => s.ToString(),
    };
}
