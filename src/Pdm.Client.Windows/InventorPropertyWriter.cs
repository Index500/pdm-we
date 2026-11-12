using System.Runtime.InteropServices;

namespace Pdm.Client.Windows;

/// <summary>
/// Schreibt iProperties OHNE laufendes Inventor ueber den Apprentice Server (E6). Im Spike belegt: <c>PropertySets.FlushToFile</c>
/// aendert nur die Eigenschaften, die Datei wird nicht auf eine neuere Inventor-Version migriert.
/// Benutzerdefinierte Eigenschaften werden bei Bedarf angelegt; Standard-Eigenschaften (Design Tracking) gibt es immer.
/// </summary>
public sealed class InventorPropertyWriter : IDisposable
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
                foreach (var (set, name, value) in list)
                {
                    dynamic propertySet;
                    try { propertySet = sets.Item(set); }
                    catch (COMException) { throw new InvalidOperationException($"Eigenschaftssatz „{set}“ fehlt in {System.IO.Path.GetFileName(path)}."); }
                    dynamic? property = null;
                    try { property = propertySet.Item(name); } catch (COMException) { }
                    if (property is not null) property.Value = value;
                    else if (set == CustomSet) propertySet.Add(value, name);
                    else throw new InvalidOperationException($"Eigenschaft „{name}“ gibt es in „{set}“ nicht.");
                }
                sets.FlushToFile();
                return list.Count;
            }
            finally
            {
                try { doc.Close(); } catch (COMException) { }
            }
        });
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
