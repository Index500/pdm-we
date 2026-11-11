using System.IO;
using System.Runtime.InteropServices;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>Was ein PDM-Check-in ueber eine Inventor-Datei wissen muss.</summary>
public sealed record InventorFileInfo(
    string Path,
    DocumentKind Kind,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyList<InventorReference> References,
    IReadOnlyList<SheetInfo>? Sheets = null);

public sealed record InventorReference(string Path, bool Missing);

/// <summary>
/// Liest Inventor-Dateien OHNE laufendes Inventor ueber den Apprentice Server (im Spike belegt):
/// Dokumenttyp, PDM-relevante iProperties (inkl. benutzerdefinierter), direkte Referenzen und bei Zeichnungen die Blaetter.
/// Rein lesend - es wird nichts gespeichert.
/// </summary>
public sealed class InventorFileReader : IDisposable
{
    private static readonly string[] DesignTracking =
        ["Part Number", "Description", "Project", "Designer", "Material", "Stock Number", "Engr Approved By", "Engr Date Approved", "Revision Number"];

    /// <summary>Eigenschaft fuer den Untertyp (gleicher Schluessel wie im Server).</summary>
    public const string SubTypeProperty = "PDM:SubType";

    /// <summary>Inventor ObjectTypeEnum.kSheetMetalComponentDefinitionObject.</summary>
    public const int SheetMetalDefinitionType = 150995200;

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

            // Blechteil? (kSheetMetalComponentDefinitionObject) - steuert die DXF-Abwicklung bei Freigabe (E4)
            if (kind == DocumentKind.Part && Try<int?>(() => (int)doc.ComponentDefinition.Type) == SheetMetalDefinitionType)
            {
                props[SubTypeProperty] = "SheetMetal";
            }

            var refs = new List<InventorReference>();
            dynamic descriptors = doc.File.ReferencedFileDescriptors;
            for (var i = 1; i <= (int)descriptors.Count; i++)
            {
                dynamic fd = descriptors.Item(i);
                refs.Add(new InventorReference((string)fd.FullFileName, (bool)fd.ReferenceMissing));
            }
            return new InventorFileInfo(path, kind, props, refs, kind == DocumentKind.Drawing ? ReadSheets(doc) : null);
        }
        finally
        {
            try { doc.Close(); } catch (COMException) { }
        }
    }

    /// <summary>Blaetter einer Zeichnung: Name ("Blatt:1"), Format aus der Groesse, Ausrichtung, Massstab der ersten Ansicht.</summary>
    private static List<SheetInfo> ReadSheets(dynamic doc)
    {
        // Blaetter sind Zusatzinformation: Apprentice setzt nicht alles um (z. B. Ansichtsmassstab -> E_NOTIMPL,
        // in .NET NotImplementedException). Jeder Wert einzeln, ein Fehler darf das Einchecken nie verhindern.
        var result = new List<SheetInfo>();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        int count;
        dynamic sheets;
        try { sheets = doc.Sheets; count = (int)sheets.Count; } catch (Exception) { return result; }
        for (var i = 1; i <= count; i++)
        {
            dynamic sheet;
            try { sheet = sheets.Item(i); } catch (Exception) { continue; }
            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            var size = Try<(double W, double H)?>(() => ((double)sheet.Width * 10, (double)sheet.Height * 10));   // Inventor-Laengen in cm
            if (size is { } s)
            {
                attrs["Breite"] = Math.Round(s.W).ToString(inv);
                attrs["Hoehe"] = Math.Round(s.H).ToString(inv);
                attrs["Ausrichtung"] = s.W >= s.H ? "Quer" : "Hoch";
                if (SheetFormat(s.W, s.H) is { } format) attrs["Format"] = format;
            }
            var views = Try<int?>(() => (int)sheet.DrawingViews.Count);
            if (views > 0)
            {
                attrs["Ansichten"] = views.Value.ToString(inv);
                string? scale = Try<string>(() => FormatValue((object?)sheet.DrawingViews.Item(1).ScaleString))
                            ?? Try<string>(() => ScaleText((double)sheet.DrawingViews.Item(1).Scale));
                if (scale is not null) attrs["Massstab"] = scale;
            }
            string name = Try<string>(() => FormatValue((object?)sheet.Name)) ?? $"Blatt:{i}";
            result.Add(new SheetInfo(i, name, attrs));
        }
        return result;
    }

    private static T? Try<T>(Func<T?> read)
    {
        try { return read(); }
        catch (Exception) { return default; }
    }

    /// <summary>Massstab als Text: 0.1 -> "1:10", 2 -> "2:1".</summary>
    public static string? ScaleText(double scale)
    {
        if (scale <= 0 || double.IsNaN(scale)) return null;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return scale >= 1 ? $"{Math.Round(scale, 2).ToString(inv)}:1" : $"1:{Math.Round(1 / scale, 2).ToString(inv)}";
    }

    /// <summary>DIN-Format aus den Abmessungen in mm (+/- 2 mm), sonst null.</summary>
    public static string? SheetFormat(double widthMm, double heightMm)
    {
        var (a, b) = widthMm >= heightMm ? (widthMm, heightMm) : (heightMm, widthMm);
        (string Name, double Long, double Short)[] formats = [("A0", 1189, 841), ("A1", 841, 594), ("A2", 594, 420), ("A3", 420, 297), ("A4", 297, 210)];
        foreach (var f in formats)
        {
            if (Math.Abs(a - f.Long) <= 2 && Math.Abs(b - f.Short) <= 2) return f.Name;
        }
        return null;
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
