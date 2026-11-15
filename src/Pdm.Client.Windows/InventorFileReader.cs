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
    IReadOnlyList<SheetInfo>? Sheets = null,
    IReadOnlyList<InventorStructureEntry>? Structure = null);

public sealed record InventorReference(string Path, bool Missing);

/// <summary>
/// Liest Inventor-Dateien fuer den Check-in: im Explorer ueber Apprentice (<see cref="InventorFileReader"/>), im
/// Inventor-Add-in direkt aus dem laufenden Inventor (Apprentice darf nicht im Inventor-Prozess laufen).
/// </summary>
public interface IInventorFileSource
{
    InventorFileInfo Read(string path);
}

/// <summary>
/// Position einer Baugruppe je Kind-Datei (E9): Vorkommen (ohne unterdrueckte) und - falls die strukturierte Stueckliste
/// aktiviert ist - Pos.-Nr., Menge und Gesamtmenge daraus. Occurrences = 0: nur in der Stueckliste (aus Phantom hochgezogen).
/// </summary>
public sealed record InventorStructureEntry(string Path, int Occurrences, BomStructure BomStructure, string? ItemNumber = null,
    decimal? Quantity = null, string? TotalQuantity = null);

/// <summary>
/// Liest Inventor-Dateien OHNE laufendes Inventor ueber den Apprentice Server (im Spike belegt):
/// Dokumenttyp, PDM-relevante iProperties (inkl. benutzerdefinierter), direkte Referenzen und bei Zeichnungen die Blaetter.
/// Rein lesend - es wird nichts gespeichert.
/// </summary>
public sealed class InventorFileReader : IInventorFileSource, IDisposable
{
    private static readonly string[] DesignTracking =
        ["Part Number", "Description", "Project", "Designer", "Material", "Stock Number", "Engr Approved By", "Engr Date Approved", "Revision Number"];

    /// <summary>Eigenschaft fuer den Untertyp (gleicher Schluessel wie im Server).</summary>
    public const string SubTypeProperty = PdmPropertyNames.SubType;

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
            return FromDocument(doc, path);
        }
        finally
        {
            try { doc.Close(); } catch (COMException) { }
        }
    }

    /// <summary>
    /// Liest ein geoeffnetes Dokument (Apprentice oder laufendes Inventor - die Objektmodelle sind hier gleich). Schliesst es
    /// nicht.
    /// </summary>
    public static InventorFileInfo FromDocument(dynamic doc, string path)
    {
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

            // Stuecklistenstruktur und Content Center (E9): Normteile/Kaufteile werden Bibliotheksartikel
            if (kind is DocumentKind.Part or DocumentKind.Assembly)
            {
                if (Try<int?>(() => (int)doc.ComponentDefinition.BOMStructure) is { } bom && MapBom(bom) is { } structure)
                {
                    props[PdmPropertyNames.BomStructure] = structure.ToString();
                }
                if (Try<string>(() => FormatValue((object?)sets.Item("Content Library Component Properties").Item("Family").Value)) is { } family)
                {
                    props[PdmPropertyNames.ContentFamily] = family;
                }
            }

            var refs = new List<InventorReference>();
            dynamic descriptors = doc.File.ReferencedFileDescriptors;
            for (var i = 1; i <= (int)descriptors.Count; i++)
            {
                dynamic fd = descriptors.Item(i);
                refs.Add(new InventorReference((string)fd.FullFileName, (bool)fd.ReferenceMissing));
            }
            return new InventorFileInfo(path, kind, props, refs, kind == DocumentKind.Drawing ? ReadSheets(doc) : null,
                kind == DocumentKind.Assembly ? ReadStructure(doc) : null);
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

    /// <summary>Inventor BOMStructureEnum -> PDM (Standard/Variiert = keine Aussage).</summary>
    public static BomStructure? MapBom(int value) => value switch
    {
        51970 => BomStructure.Normal,
        51971 => BomStructure.Phantom,
        51972 => BomStructure.Reference,
        51973 => BomStructure.Purchased,
        51974 => BomStructure.Inseparable,
        _ => null,
    };

    /// <summary>
    /// Struktur einer Baugruppe: Vorkommen je Kind-Datei (wie im Spike an 25005 belegt), ergaenzt um die strukturierte
    /// Stueckliste (ViewType kStructuredBOMViewType = 62466), sofern sie in der Datei aktiviert ist. Rein lesend - die
    /// Stueckliste wird NICHT aktiviert, sonst muesste die Datei veraendert werden.
    /// </summary>
    private static List<InventorStructureEntry> ReadStructure(dynamic doc)
    {
        var order = new List<string>();
        var entries = new Dictionary<string, (int Occ, BomStructure Bom, string? Item, decimal? Qty, string? Total)>(StringComparer.OrdinalIgnoreCase);
        var inv = System.Globalization.CultureInfo.InvariantCulture;

        int count = Try<int?>(() => (int)doc.ComponentDefinition.Occurrences.Count) ?? 0;
        for (var i = 1; i <= count; i++)
        {
            dynamic? o = Try<object>(() => doc.ComponentDefinition.Occurrences.Item(i));
            if (o is null || Try<bool?>(() => (bool)o.Suppressed) == true) continue;
            var file = Try<string>(() => (string)o.ReferencedDocumentDescriptor.ReferencedFileDescriptor.FullFileName)
                       ?? Try<string>(() => (string)o.ReferencedDocumentDescriptor.FullDocumentName);
            if (string.IsNullOrWhiteSpace(file)) continue;
            var bom = (Try<int?>(() => (int)o.BOMStructure) is { } b ? MapBom(b) : null) ?? BomStructure.Normal;
            if (entries.TryGetValue(file!, out var e)) entries[file!] = e with { Occ = e.Occ + 1 };
            else { order.Add(file!); entries[file!] = (1, bom, null, null, null); }
        }

        if (Try<bool?>(() => (bool)doc.ComponentDefinition.BOM.StructuredViewEnabled) == true)
        {
            int views = Try<int?>(() => (int)doc.ComponentDefinition.BOM.BOMViews.Count) ?? 0;
            for (var v = 1; v <= views; v++)
            {
                dynamic? view = Try<object>(() => doc.ComponentDefinition.BOM.BOMViews.Item(v));
                if (view is null || Try<int?>(() => (int)view.ViewType) != 62466) continue;
                int rows = Try<int?>(() => (int)view.BOMRows.Count) ?? 0;
                for (var r = 1; r <= rows; r++)
                {
                    dynamic? row = Try<object>(() => view.BOMRows.Item(r));
                    if (row is null) continue;
                    var file = Try<string>(() => (string)row.ComponentDefinitions.Item(1).Document.FullFileName);
                    if (string.IsNullOrWhiteSpace(file)) continue;
                    var item = Try<string>(() => FormatValue((object?)row.ItemNumber));
                    var qtyText = Try<string>(() => FormatValue((object?)row.ItemQuantity));
                    decimal? qty = decimal.TryParse(qtyText, System.Globalization.NumberStyles.Number, inv, out var q) ? q : null;
                    var total = Try<string>(() => FormatValue((object?)row.TotalQuantity));
                    if (total is not null && !total.Any(char.IsLetter)) total = null;      // nur mit Einheit interessant ("234.000 mm")
                    var bom = (Try<int?>(() => (int)row.BOMStructure) is { } b ? MapBom(b) : null) ?? BomStructure.Normal;
                    if (entries.TryGetValue(file!, out var e)) entries[file!] = e with { Item = item, Qty = qty, Total = total };
                    else { order.Add(file!); entries[file!] = (0, bom, item, qty, total); }
                }
                break;
            }
        }
        return order.Select(f => entries[f]).Zip(order, (e, f) => new InventorStructureEntry(f, e.Occ, e.Bom, e.Item, e.Qty, e.Total)).ToList();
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
