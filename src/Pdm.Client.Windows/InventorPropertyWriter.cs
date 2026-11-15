using System.Runtime.InteropServices;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>
/// Schreibt iProperties OHNE laufendes Inventor ueber den Apprentice Server (E6). Im Spike belegt: <c>PropertySets.FlushToFile</c>
/// aendert nur die Eigenschaften, die Datei wird nicht auf eine neuere Inventor-Version migriert.
/// Benutzerdefinierte Eigenschaften werden bei Bedarf angelegt; Standard-Eigenschaften (Design Tracking) gibt es immer.
/// Das Inventor-Add-in schreibt mit <see cref="Apply"/> direkt in das geoeffnete Dokument.
/// </summary>
public sealed class InventorPropertyWriter : IDisposable, IPropertyFileWriter
{
    public const string CustomSet = "Inventor User Defined Properties";

    private readonly StaWorker _sta = new("Pdm.ApprenticeWriter");
    private dynamic? _apprentice;

    public int Write(string path, IEnumerable<(string Set, string Name, string Value)> values)
    {
        var list = values.ToList();
        return _sta.Invoke(() =>
        {
            _apprentice ??= Activator.CreateInstance(Type.GetTypeFromProgID("Inventor.ApprenticeServer")
                                                      ?? throw new InvalidOperationException("Inventor Apprentice ist nicht installiert."))!;
            dynamic doc = _apprentice.Open(path);
            try
            {
                dynamic sets = doc.PropertySets;
                Apply(sets, list, System.IO.Path.GetFileName(path), onlyChanged: false);
                sets.FlushToFile();
                return list.Count;
            }
            finally
            {
                try { doc.Close(); } catch (COMException) { }
            }
        });
    }

    /// <summary>
    /// Werte in die Eigenschaftssaetze eines Dokuments schreiben (Apprentice oder laufendes Inventor). <paramref name="onlyChanged"/>:
    /// gleiche Werte (ohne Leerzeichen am Rand) nicht anfassen - so wird ein geoeffnetes Dokument nur geaendert, wenn noetig.
    /// Liefert die Zahl geschriebener Werte.
    /// </summary>
    public static int Apply(dynamic propertySets, IEnumerable<(string Set, string Name, string Value)> values, string fileName, bool onlyChanged = true)
    {
        var written = 0;
        foreach (var (set, name, value) in values)
        {
            dynamic propertySet;
            try { propertySet = propertySets.Item(set); }
            catch (COMException) { throw new InvalidOperationException($"Eigenschaftssatz „{set}“ fehlt in {fileName}."); }
            dynamic? property = null;
            try { property = propertySet.Item(name); } catch (COMException) { }
            if (property is not null)
            {
                if (onlyChanged && string.Equals(Text((object?)property.Value), value.Trim(), StringComparison.Ordinal)) continue;
                property.Value = value;
            }
            else if (set == CustomSet) propertySet.Add(value, name);
            else throw new InvalidOperationException($"Eigenschaft „{name}“ gibt es in „{set}“ nicht.");
            written++;
        }
        return written;
    }

    /// <summary>Werte aus dem Uebertragungsplan des Servers.</summary>
    public static IEnumerable<(string Set, string Name, string Value)> FromPlan(TransferPlan plan) =>
        plan.Values.Select(v => (v.PropertySet, v.Name, v.Value));

    private static string Text(object? value) => value switch
    {
        null => "",
        DateTime d => d.ToString("dd.MM.yyyy"),
        _ => (Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "").Trim(),
    };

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

/// <summary>iProperties in eine Datei schreiben (fuer Tests austauschbar).</summary>
public interface IPropertyFileWriter
{
    int Write(string path, IEnumerable<(string Set, string Name, string Value)> values);
}
