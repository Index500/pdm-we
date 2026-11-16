using System.IO;
using System.Runtime.InteropServices;

namespace Pdm.Client.Windows;

/// <summary>
/// Liest Inventor-Dateien aus dem laufenden Inventor (fuer das Add-in). Bereits geladene Dokumente - bei einer offenen
/// Baugruppe alle ihre Teile - werden direkt gelesen; andere unsichtbar geoeffnet und wieder geschlossen, ohne zu speichern.
/// Nur auf dem Inventor-Thread aufrufen.
/// </summary>
public sealed class RunningInventorSource(object inventorApplication) : IInventorFileSource
{
    private readonly dynamic _app = inventorApplication;

    public InventorFileInfo Read(string path)
    {
        path = Path.GetFullPath(path);
        if (FindOpen(path) is { } open) return InventorFileReader.FromDocument(open, path);
        dynamic doc = RunningInventorEditing.Silent<object>((object)_app, () => (object)_app.Documents.Open(path, false));
        try
        {
            return InventorFileReader.FromDocument(doc, path);
        }
        finally
        {
            try { doc.Close(true); } catch (COMException) { }
        }
    }

    private object? FindOpen(string path)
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
