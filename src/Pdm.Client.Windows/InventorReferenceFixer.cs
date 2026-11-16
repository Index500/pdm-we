using System.IO;
using System.Runtime.InteropServices;

namespace Pdm.Client.Windows;

/// <summary>Eine Datei im Arbeitsordner und die Dateien, die sie (laut PDM) referenziert.</summary>
public sealed record FixupFile(string Path, IReadOnlyList<string> Children);

/// <summary>Referenzen in einer CAD-Datei auf andere Dateien umbiegen (fuer Tests austauschbar).</summary>
public interface IReferenceReplacer
{
    /// <summary>
    /// Ersetzt in <paramref name="file"/> jede Referenz auf einen alten Pfad durch den zugehoerigen neuen und speichert
    /// (einmal fuer alle); liefert die Anzahl ersetzter Referenzen.
    /// </summary>
    int Replace(string file, IReadOnlyList<(string Old, string New)> map);
}

public static class ReferenceReplacerExtensions
{
    public static int Replace(this IReferenceReplacer replacer, string file, string oldPath, string newPath) => replacer.Replace(file, [(oldPath, newPath)]);
}

/// <summary>
/// Biegt in Arbeitskopien jede Inventor-Referenz auf genau die Datei um, die das PDM fuer diese Version vorsieht
/// ("wie gespeichert"). Ohne das wuerde Inventor beim Oeffnen die Originale im Auftragsordner finden - die koennen
/// neuer sein als die freigegebene Version, und die Ableitung zeigte dann einen falschen Stand.
/// Nur fuer Kopien gedacht: Die Dateien werden gespeichert (Apprentice, ohne Inventor-Lizenz).
/// </summary>
public sealed class InventorReferenceFixer : IDisposable, IReferenceReplacer
{
    private readonly StaWorker _sta = new("Pdm.ReferenceFixer");
    private dynamic? _apprentice;

    /// <summary>Liefert Hinweise zu Referenzen, die nicht im PDM-Satz enthalten sind (z. B. Normteile aus der Bibliothek).</summary>
    public IReadOnlyList<string> Fix(IEnumerable<FixupFile> files) => _sta.Invoke(() =>
    {
        _apprentice ??= Activator.CreateInstance(Type.GetTypeFromProgID("Inventor.ApprenticeServer")
                                                  ?? throw new InvalidOperationException("Inventor Apprentice ist nicht installiert."))!;
        var notes = new List<string>();
        foreach (var file in files.Where(f => f.Children.Count > 0))
        {
            dynamic doc = _apprentice.Open(file.Path);
            try
            {
                var changed = 0;
                dynamic descriptors = doc.File.ReferencedFileDescriptors;
                for (var i = 1; i <= (int)descriptors.Count; i++)
                {
                    dynamic fd = descriptors.Item(i);
                    var current = (string)fd.FullFileName;
                    var target = Match(current, file.Children);
                    if (target is null)
                    {
                        notes.Add($"{System.IO.Path.GetFileName(file.Path)}: Referenz nicht im PDM, bleibt unverändert: {current}");
                        continue;
                    }
                    if (string.Equals(System.IO.Path.GetFullPath(current), System.IO.Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) continue;
                    fd.ReplaceReference(target);
                    changed++;
                }
                if (changed > 0)
                {
                    dynamic save = _apprentice.FileSaveAs;
                    save.AddFileToSave(doc, doc.FullFileName);
                    save.ExecuteSave();
                }
            }
            finally
            {
                try { doc.Close(); } catch (COMException) { }
            }
        }
        return (IReadOnlyList<string>)notes;
    });

    /// <summary>
    /// Nach Umbenennen/Verschieben/Kopieren: in einer Baugruppe/Zeichnung Referenzen von alten auf neue Pfade umbiegen und
    /// speichern. Erkannt wird der alte Pfad genau oder - wenn Inventor ihn anders aufloest - am eindeutigen Dateinamen.
    /// Die neuen Dateien muessen schon da sein (Inventor prueft beim Ersetzen, dass es dieselbe bzw. eine Kopie der Datei ist).
    /// </summary>
    public int Replace(string file, IReadOnlyList<(string Old, string New)> map) => _sta.Invoke(() =>
    {
        _apprentice ??= Activator.CreateInstance(Type.GetTypeFromProgID("Inventor.ApprenticeServer")
                                                  ?? throw new InvalidOperationException("Inventor Apprentice ist nicht installiert."))!;
        dynamic doc = _apprentice.Open(file);
        try
        {
            (int changed, int replaced) = ReplaceIn((object)doc, map);
            if (replaced > 0)
            {
                dynamic save = _apprentice.FileSaveAs;
                save.AddFileToSave(doc, doc.FullFileName);
                save.ExecuteSave();
            }
            return changed;
        }
        finally
        {
            try { doc.Close(); } catch (COMException) { }
        }
    });

    /// <summary>
    /// Kern fuer Apprentice und laufendes Inventor: in einem geoeffneten Dokument (<c>doc.File.ReferencedFileDescriptors</c>)
    /// die Referenzen umbiegen. Liefert die gefundenen und die tatsaechlich ersetzten Referenzen; gespeichert wird nicht.
    /// </summary>
    public static (int Matched, int Replaced) ReplaceIn(object document, IReadOnlyList<(string Old, string New)> map)
    {
        dynamic doc = document;
        dynamic descriptors = doc.File.ReferencedFileDescriptors;
        var all = new List<(dynamic Fd, string Full, string Name)>();
        for (var i = 1; i <= (int)descriptors.Count; i++)
        {
            dynamic fd = descriptors.Item(i);
            var current = (string)fd.FullFileName;
            all.Add((fd, SafeFull(current), System.IO.Path.GetFileName(current)));
        }
        var changed = 0;
        var replaced = 0;
        foreach (var (oldPath, newPath) in map)
        {
            var oldFull = SafeFull(oldPath);
            var oldName = System.IO.Path.GetFileName(oldPath);
            var exact = all.Where(a => string.Equals(a.Full, oldFull, StringComparison.OrdinalIgnoreCase)).ToList();
            var byName = all.Where(a => string.Equals(a.Name, oldName, StringComparison.OrdinalIgnoreCase)).ToList();
            // gleicher Name in einem anderen Ordner ist eine andere Datei - nur wenn der genaue Pfad nicht vorkommt, zaehlt der eindeutige Name
            var targets = exact.Count > 0 ? exact : byName.Count == 1 ? byName : [];
            foreach (var t in targets)
            {
                changed++;
                if (string.Equals(t.Full, SafeFull(newPath), StringComparison.OrdinalIgnoreCase)) continue;   // zeigt schon richtig
                t.Fd.ReplaceReference(newPath);
                replaced++;
            }
        }
        return (changed, replaced);
    }

    private static string SafeFull(string path)
    {
        try { return System.IO.Path.GetFullPath(path); } catch (Exception) { return path; }
    }

    /// <summary>Gleicher Dateiname; bei mehreren Kandidaten der mit dem laengsten passenden Ordner-Ende.</summary>
    public static string? Match(string referenced, IReadOnlyList<string> candidates)
    {
        var name = System.IO.Path.GetFileName(referenced);
        var same = candidates.Where(c => string.Equals(System.IO.Path.GetFileName(c), name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (same.Count <= 1) return same.FirstOrDefault();
        var refParts = Split(referenced);
        return same.OrderByDescending(c => CommonSuffix(refParts, Split(c))).First();
    }

    private static string[] Split(string path) => path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

    private static int CommonSuffix(string[] a, string[] b)
    {
        var n = 0;
        while (n < a.Length && n < b.Length && string.Equals(a[^(n + 1)], b[^(n + 1)], StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    public void Dispose()
    {
        _sta.Invoke(() =>
        {
            try { _apprentice?.Close(); } catch (COMException) { }
            _apprentice = null;
            return 0;
        });
        _sta.Dispose();
    }
}
