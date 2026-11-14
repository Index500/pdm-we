using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Pdm.Client;
using Pdm.Contracts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Pdm.Derivatives;

/// <summary>Dateien einer Ableitung: zusammenfassen, im Auftragsordner ablegen (Inventor-Worker und HiCAD-Plugin gleich).</summary>
public static class DerivativeFiles
{
    /// <summary>Mehrere Dateien (DWG je Blatt) als eine ZIP-Datei fuers PDM; liefert den Pfad der ZIP-Datei.</summary>
    public static string Zip(IReadOnlyList<string> files, string output, DerivativeFormat format)
    {
        var result = Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + "_" + format.ToString().ToUpperInvariant() + ".zip");
        if (File.Exists(result)) File.Delete(result);
        using var zip = ZipFile.Open(result, ZipArchiveMode.Create);
        foreach (var f in files) zip.CreateEntryFromFile(f, Path.GetFileName(f));
        return result;
    }

    /// <summary>PDFs (je Blatt) in dieser Reihenfolge zu einer Datei; liefert die Seitenzahl.</summary>
    public static int MergePdfs(IReadOnlyList<string> inputs, string output)
    {
        using var target = new PdfDocument();
        foreach (var input in inputs)
        {
            using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
            foreach (var page in source.Pages) target.AddPage(page);
        }
        var count = target.PageCount;
        target.Save(output);
        return count;
    }

    /// <summary>
    /// Kopie in den Auftragsordner (Entscheidung 5): neben die Quelldatei. Aeltere Indexstaende desselben Formats wandern
    /// in den Unterordner "Veraltet", damit im Ordner nur der gueltige Stand liegt. Nichts wird geloescht.
    /// </summary>
    public static IReadOnlyList<string> CopyToOrderFolder(JobWork work, IReadOnlyList<string> files, IEnumerable<string> workspaces)
    {
        var notes = new List<string>();
        var dir = FindOrderFolder(workspaces, work.FolderPath);
        if (dir is null)
        {
            notes.Add($"Kein Arbeitsbereich mit dem Ordner {work.FolderPath} eingerichtet - keine Kopie in den Auftragsordner.");
            return notes;
        }
        var baseName = Path.GetFileNameWithoutExtension(work.FileName);
        var ext = Path.GetExtension(work.TargetFileName);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var newHashes = new HashSet<string>(files.Select(FileHash.Sha256));
        var newNames = new HashSet<string>(files.Select(f => Path.GetFileName(f)), StringComparer.OrdinalIgnoreCase);
        foreach (var old in Directory.EnumerateFiles(dir, $"{baseName}_rev.*{ext}").ToList())
        {
            if (newHashes.Contains(FileHash.Sha256(old))) continue;
            var archive = Path.Combine(dir, "Veraltet");
            Directory.CreateDirectory(archive);
            var name = Path.GetFileName(old);
            var target = Path.Combine(archive, newNames.Contains(name)
                ? $"{Path.GetFileNameWithoutExtension(name)}_ersetzt-{stamp}{ext}"
                : name);
            if (File.Exists(target)) target = Path.Combine(archive, $"{Path.GetFileNameWithoutExtension(name)}_{stamp}{ext}");
            File.Move(old, target);
            notes.Add($"Veraltet verschoben: {name} → Veraltet\\{Path.GetFileName(target)}");
        }
        foreach (var file in files)
        {
            var copy = Path.Combine(dir, Path.GetFileName(file));
            File.Copy(file, copy, overwrite: true);
            notes.Add("Kopie im Auftragsordner: " + copy);
        }
        return notes;
    }

    /// <summary>
    /// Ordner der Quelldatei im Arbeitsbereich: direkt unter einem eingestellten Ordner oder eine Ebene tiefer
    /// (eingestellt „Aufträge“, gefunden „Aufträge\2025\25031 …“).
    /// </summary>
    public static string? FindOrderFolder(IEnumerable<string> workspaces, string folderPath)
    {
        var relative = folderPath.Replace('/', Path.DirectorySeparatorChar);
        foreach (var root in workspaces.Where(Directory.Exists))
        {
            var direct = Path.Combine(root, relative);
            if (Directory.Exists(direct)) return direct;
            foreach (var sub in Directory.EnumerateDirectories(root))
            {
                var nested = Path.Combine(sub, relative);
                if (Directory.Exists(nested)) return nested;
            }
        }
        return null;
    }

    public static void TryDelete(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
