using System.IO;
using System.Runtime.InteropServices;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>Was ein PDM-Check-in ueber eine Inventor-Datei wissen muss.</summary>
public sealed record InventorFileInfo(
    string Path,
    DocumentKind Kind,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyList<InventorReference> References);

public sealed record InventorReference(string Path, bool Missing);

/// <summary>
/// Liest Inventor-Dateien OHNE laufendes Inventor ueber den Apprentice Server (im Spike belegt):
/// Dokumenttyp, PDM-relevante iProperties (inkl. benutzerdefinierter) und direkte Referenzen.
/// Rein lesend - es wird nichts gespeichert.
/// </summary>
public sealed class InventorFileReader : IDisposable
{
    private static readonly string[] DesignTracking =
        ["Part Number", "Description", "Project", "Designer", "Material", "Stock Number", "Engr Approved By", "Engr Date Approved", "Revision Number"];

    private readonly StaWorker _sta = new("Pdm.Apprentice");
    private dynamic? _apprentice;

    public static bool IsInventorFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".ipt" or ".iam" or ".idw" or ".ipn" or ".dwg";

    /// <summary>Ist der Apprentice Server installiert (Inventor bzw. Inventor View)?</summary>
    public static bool IsAvailable => Type.GetTypeFromProgID("Inventor.ApprenticeServer") is not null;

    public InventorFileInfo Read(string path) => _sta.Invoke(() => ReadCore(Path.GetFullPath(path)));

    private InventorFileInfo ReadCore(string path)
    {
        _apprentice ??= Activator.CreateInstance(Type.GetTypeFromProgID("Inventor.ApprenticeServer")
                                                  ?? throw new InvalidOperationException("Inventor Apprentice ist nicht installiert."))!;
        dynamic doc = _apprentice.Open(path);
        try
        {
            var kind = (int)doc.DocumentType switch
            {
                12290 => DocumentKind.Part,
                12291 => DocumentKind.Assembly,
                12292 => DocumentKind.Drawing,
                _ => DocumentKind.Other,
            };

            var props = new Dictionary<string, string>(StringComparer.Ordinal);
            dynamic sets = doc.PropertySets;
            dynamic design = sets.Item("Design Tracking Properties");
            foreach (var name in DesignTracking)
            {
                try
                {
                    var value = FormatValue(design.Item(name).Value);
                    if (value is not null) props[name] = value;
                }
                catch (COMException) { }
            }
            dynamic custom = sets.Item("Inventor User Defined Properties");
            for (var i = 1; i <= (int)custom.Count; i++)
            {
                try
                {
                    dynamic p = custom.Item(i);
                    var value = FormatValue(p.Value);
                    if (value is not null) props[(string)p.Name] = value;
                }
                catch (COMException) { }
            }

            var refs = new List<InventorReference>();
            dynamic descriptors = doc.File.ReferencedFileDescriptors;
            for (var i = 1; i <= (int)descriptors.Count; i++)
            {
                dynamic fd = descriptors.Item(i);
                refs.Add(new InventorReference((string)fd.FullFileName, (bool)fd.ReferenceMissing));
            }
            return new InventorFileInfo(path, kind, props, refs);
        }
        finally
        {
            try { doc.Close(); } catch (COMException) { }
        }
    }

    private static string? FormatValue(object? value) => value switch
    {
        null => null,
        DateTime d when d.Year <= 1601 => null,               // Inventor-"leer"-Datum
        DateTime d => d.ToString("dd.MM.yyyy"),
        string s when s.Trim().Length == 0 => null,
        string s => s.Trim(),
        _ when value.GetType().IsCOMObject => null,           // z. B. Thumbnail
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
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
