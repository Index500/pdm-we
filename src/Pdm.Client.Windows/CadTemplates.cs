using System.IO;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>Eine Vorlagendatei mit Herkunft (Anzeige im Dialog).</summary>
public sealed record TemplateFile(string Name, string Path, string Source);

/// <summary>
/// „Neu aus Vorlage“ im Explorer und im Inventor-Add-in: wo die Vorlagen liegen, aus welchem Nummernkreis der Dateiname
/// kommt und in welchen Unterordner des Auftrags die neue Datei gehoert.
/// </summary>
public static class CadTemplates
{
    /// <summary>Endungen, die Inventor oeffnen kann (Vorlagenliste im Add-in).</summary>
    public static readonly string[] InventorExtensions = [".ipt", ".iam", ".idw", ".dwg", ".ipn"];

    /// <summary>Unterordner der Auftraege, in dem die Zeichnungen liegen.</summary>
    public const string DrawingFolder = "06_Zeichnungen";

    /// <summary>
    /// Vorlagenordner in fester Reihenfolge: eigene Vorlagen (ProgramData\PDM W+E\Vorlagen), HiCAD-Musterdateien und die
    /// Vorlagen der neuesten Inventor-Installation. Fehlende Ordner werden uebergangen.
    /// </summary>
    /// <param name="extensions">Nur diese Endungen (klein, mit Punkt); null = alle.</param>
    public static IReadOnlyList<TemplateFile> Find(IReadOnlyCollection<string>? extensions = null)
    {
        var result = new List<TemplateFile>();
        void Add(string folder, string source, string pattern = "*.*", SearchOption option = SearchOption.TopDirectoryOnly)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                foreach (var f in Directory.GetFiles(folder, pattern, option).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
                {
                    if (Path.GetFileName(f).StartsWith("~$", StringComparison.Ordinal)) continue;
                    var extension = Path.GetExtension(f).ToLowerInvariant();
                    if (extensions is not null && !extensions.Contains(extension)) continue;
                    result.Add(new TemplateFile(Path.GetFileNameWithoutExtension(f) + extension, f, source));
                }
            }
            catch (Exception) { /* Ordner nicht lesbar: auslassen */ }
        }
        Add(Path.Combine(PdmPaths.DataDirectory, "Vorlagen"), "PDM W+E Vorlagen");
        Add(@"C:\HiCAD\HeliosMusterdateien", "HiCAD Musterdateien");
        var inventor = Directory.Exists(@"C:\Users\Public\Documents\Autodesk")
            ? Directory.GetDirectories(@"C:\Users\Public\Documents\Autodesk", "Inventor 20*").OrderByDescending(d => d).FirstOrDefault()
            : null;
        if (inventor is not null)
        {
            foreach (var pattern in new[] { "*.ipt", "*.iam", "*.idw" })
            {
                Add(Path.Combine(inventor, "Templates"), "Inventor-Vorlage (" + Path.GetFileName(inventor) + ")", pattern, SearchOption.AllDirectories);
            }
        }
        return result;
    }

    /// <summary>
    /// Nummernkreis fuer den Dateinamen der neuen Datei: fortlaufende Nummer EN-10001 fuer Inventor-Bauteile, Baugruppen
    /// und Zeichnungen, sonst die Projektnummer (25031_01). Eine Zeichnung zu einem bekannten Modell bekommt statt einer
    /// eigenen Nummer die des Modells (0.62.0, siehe <see cref="PartNumbers.ForDrawing"/>); der alte Kreis ZNG wird nicht
    /// mehr vergeben, bestehende Zeichnungen behalten ihre Nummer.
    /// </summary>
    /// <remarks>
    /// 0.70.0: Der Projektkreis laeuft unter dem Kurzzeichen des Projekts, wenn es eins hat - ein Projekt darf nach
    /// der Sache heissen („Schallschutzwand“), und „SCHALLSCHUTZWAND_01.sza“ waere kein brauchbarer Dateiname.
    /// </remarks>
    public static string NumberKey(ProjectInfo project, string fileNameOrPath) =>
        PartNumbers.IsNumbered(fileNameOrPath) ? PartNumbers.Key : ProjectSettings.ShortKey(project.Attributes) ?? project.Number;

    /// <summary>
    /// Vorschlag fuer den Unterordner im Auftragsordner, nach der Ablage der Auftraege: Zeichnungen nach „06_Zeichnungen“,
    /// Baugruppen und Bauteile in dessen Unterordner („01_Baugruppe“, „02_Bauteile“), sofern es sie gibt.
    /// </summary>
    /// <param name="flatIfMissing">
    /// 0.66.0: Im Ordner, in dem gerade gearbeitet wird, keine Ablage erfinden - hat er kein „06_Zeichnungen“, liegt die
    /// neue Datei direkt darin. Im Auftragsordner des Projekts bleibt es beim Vorschlag nach der Ablage der Auftraege.
    /// </param>
    public static string SuggestSubFolder(string orderFolder, string extension, bool flatIfMissing = false)
    {
        extension = extension.ToLowerInvariant();
        var wanted = extension switch { ".iam" => "baugruppe", ".ipt" => "bauteil", _ => null };
        if (!Directory.Exists(Path.Combine(orderFolder, DrawingFolder)) && flatIfMissing) return "";
        if (wanted is null || !Directory.Exists(Path.Combine(orderFolder, DrawingFolder))) return DrawingFolder;
        var folder = SubFolders(orderFolder)
            .FirstOrDefault(f => f.StartsWith(DrawingFolder + "/", StringComparison.OrdinalIgnoreCase)
                                 && f[(DrawingFolder.Length + 1)..].Contains(wanted, StringComparison.OrdinalIgnoreCase));
        return folder ?? DrawingFolder;
    }

    /// <summary>Eigenschaftssatz der Standard-iProperties (Bauteilnummer, Benennung).</summary>
    public const string DesignTracking = "Design Tracking Properties";

    /// <summary>
    /// iProperties einer neu angelegten Datei: Die <b>Bauteilnummer</b> (Part Number) ist immer der Dateiname, also die
    /// Nummer aus dem PDM - sie wird nicht von Hand vergeben. Die Benennung kommt dorthin, wo auch das PDM-Feld
    /// „Inhalt / Benennung“ hinschreibt (<paramref name="benennungTarget"/>, Standard BENENNUNG3), und zusaetzlich nach
    /// „Description“, solange dort nichts steht - daraus nimmt der Artikel beim Anlegen seine Benennung.
    /// </summary>
    public static IReadOnlyList<(string Set, string Name, string Value)> NewFileValues(
        string fileName, string? benennung, (string Set, string Name)? benennungTarget, string? currentDescription)
    {
        var list = new List<(string Set, string Name, string Value)>
        {
            (DesignTracking, LibraryParts.PartNumberProperty, Path.GetFileNameWithoutExtension(fileName)),
        };
        var text = (benennung ?? "").Trim();
        if (text.Length == 0) return list;
        if (benennungTarget is { } target) list.Add((target.Set, target.Name, text));
        if (string.IsNullOrWhiteSpace(currentDescription) && benennungTarget is not { Set: DesignTracking, Name: "Description" })
        {
            list.Add((DesignTracking, "Description", text));
        }
        return list;
    }

    /// <summary>
    /// Auftragsordner, die fuer eine neue Datei in Frage kommen (0.66.0, Entscheidung 19): zuerst der, in dem gerade
    /// gearbeitet wird, dann der Auftragsordner des gewaehlten Projekts. Beides darf derselbe sein oder fehlen - und es
    /// darf auseinanderfallen: Wer im Altprojekt konstruiert, legt die neue Datei dort ab und traegt am Dokument die
    /// Auftragsnummer des laufenden Auftrags ein.
    /// </summary>
    public static IReadOnlyList<string> TargetFolders(ProjectInfo project, string? workingFolder, IReadOnlyList<string>? roots = null)
    {
        var list = new List<string>();
        void Add(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (!list.Any(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase))) list.Add(full);
        }
        Add(workingFolder);
        Add(LocalWorkspace.FindOrderFolder(project.Number, roots));
        return list;
    }

    /// <summary>
    /// Werte aus dem Projekt fuer eine neu angelegte Datei (0.64.0): Projektnummer, Kunde und Projektbezeichnung stehen
    /// beim Anlegen schon fest, also gehoeren sie gleich in die Datei - sonst bleibt der Schriftkopf leer, bis jemand
    /// „Felder übernehmen“ drueckt. Geschrieben wird dorthin, wo auch das PDM-Feld hinschreibt; Felder ohne Ziel in
    /// Inventor und leere Werte (Projekt ohne Kunden) bleiben aussen vor.
    /// </summary>
    public static IReadOnlyList<(string Set, string Name, string Value)> ProjectValues(
        IReadOnlyList<FieldDefinitionInfo> definitions, ProjectInfo project)
    {
        var list = new List<(string Set, string Name, string Value)>();
        void Add(string key, string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || InventorTarget(definitions, key) is not { } t) return;
            list.Add((t.Set, t.Name, value.Trim()));
        }
        // Auftragsnummer (Entscheidung 19): aus dem Projekt vorbelegt - sein Attribut, sonst seine Nummer
        var order = project.Attributes?.GetValueOrDefault(ProjectSettings.OrderNumberKey);
        Add(FieldKeys.Auftragsnummer, string.IsNullOrWhiteSpace(order) ? project.Number : order);
        Add(FieldKeys.Projektnummer, project.Number);       // seit 0.65.0 ohne Ziel im CAD: faellt von selbst weg
        Add(FieldKeys.Kunde, project.Customer);
        Add(FieldKeys.Projektbezeichnung, project.Name);
        return list;
    }

    /// <summary>Ziel eines PDM-Feldes in Inventor ("Satz|Name") aus den Felddefinitionen des Servers.</summary>
    public static (string Set, string Name)? InventorTarget(IEnumerable<FieldDefinitionInfo> definitions, string key) =>
        definitions.FirstOrDefault(d => d.Key == key)?.InventorTarget?.Split('|', 2) is [var set, var name] ? (set, name) : null;

    /// <summary>Vorhandene Unterordner des Auftragsordners (zwei Ebenen tief, mit „/“) als Vorschlagsliste.</summary>
    public static IReadOnlyList<string> SubFolders(string orderFolder)
    {
        var result = new List<string>();
        try
        {
            foreach (var first in Directory.GetDirectories(orderFolder).OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase))
            {
                result.Add(Path.GetFileName(first));
                foreach (var second in Directory.GetDirectories(first).OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase))
                {
                    result.Add(Path.GetFileName(first) + "/" + Path.GetFileName(second));
                }
            }
        }
        catch (Exception) { /* Ordner nicht lesbar: ohne Vorschlaege */ }
        return result;
    }
}
