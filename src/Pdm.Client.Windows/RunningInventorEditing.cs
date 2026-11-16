using System.IO;
using System.Runtime.InteropServices;

namespace Pdm.Client.Windows;

/// <summary>
/// Referenzen umbiegen und iProperties schreiben im laufenden Inventor (fuer das Add-in - Apprentice darf dort nicht laufen).
/// Ist die Datei schon geladen, wird dieses Dokument geaendert und gespeichert; sonst wird sie unsichtbar geoeffnet,
/// geaendert, gespeichert und wieder geschlossen. Nur auf dem Inventor-Thread aufrufen.
/// </summary>
public sealed class RunningInventorEditing(object inventorApplication) : IReferenceReplacer, IPropertyFileWriter
{
    private readonly dynamic _app = inventorApplication;

    public int Replace(string file, IReadOnlyList<(string Old, string New)> map) => Edit(file, doc =>
    {
        var (matched, replaced) = InventorReferenceFixer.ReplaceIn((object)doc, map);
        if (replaced > 0)
        {
            // gleich aktualisieren, sonst fragt Inventor beim naechsten Oeffnen „Baugruppe aktualisieren?“
            try { doc.Update(); } catch (COMException) { }
        }
        return (matched, replaced > 0);
    });

    public int Write(string path, IEnumerable<(string Set, string Name, string Value)> values)
    {
        var list = values.ToList();
        return Edit(path, doc =>
        {
            InventorPropertyWriter.Apply(doc.PropertySets, list, Path.GetFileName(path), onlyChanged: false);
            return (list.Count, list.Count > 0);
        });
    }

    private int Edit(string path, Func<dynamic, (int Count, bool Save)> work)
    {
        path = Path.GetFullPath(path);
        var open = Find(path);
        dynamic doc = open ?? Silent<object>((object)_app, () => (object)_app.Documents.Open(path, false));
        try
        {
            (int count, bool save) = work((object)doc);
            if (save) Silent<int>((object)_app, () => { doc.Save(); return 0; });
            return count;
        }
        finally
        {
            if (open is null)
            {
                try { doc.Close(true); } catch (COMException) { }
            }
        }
    }

    /// <summary>
    /// Ohne Rueckfragen (SilentOperation): Beim unsichtbaren Oeffnen einer Kopie sucht Inventor sonst die noch nicht umgebogenen
    /// Referenzen mit dem Dialog „Verknüpfung auflösen“ (Probelauf 16.11.2026) - Apprentice fragt nie.
    /// </summary>
    public static T Silent<T>(object application, Func<T> work)
    {
        dynamic app = application;
        bool before = false;
        try { before = app.SilentOperation; app.SilentOperation = true; } catch (COMException) { }
        try { return work(); }
        finally
        {
            try { app.SilentOperation = before; } catch (COMException) { }
        }
    }

    private object? Find(string path)
    {
        dynamic docs = _app.Documents;
        int count = docs.Count;
        for (var i = 1; i <= count; i++)
        {
            dynamic doc = docs.Item(i);
            string? name = null;
            try { name = (string)doc.FullFileName; } catch (COMException) { }
            if (name is not null && string.Equals(Path.GetFullPath(name), path, StringComparison.OrdinalIgnoreCase)) return doc;
        }
        return null;
    }
}
