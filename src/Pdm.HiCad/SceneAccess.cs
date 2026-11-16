using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ISD.CAD.Contexts;
using ISD.CAD.Data;
using ISD.CAD.Steel.Drawings;
using ISD.CAD.Views;
using Pdm.Contracts;

namespace Pdm.HiCad;

/// <summary>Zeichnungsblatt der Szene (E7): Blatt der HiCAD-Szene mit Namen fuer das PDM ("1001" bzw. die Blattnummer).</summary>
internal sealed class SceneSheet(DrawingSheet sheet, string name, int index)
{
    public DrawingSheet Sheet { get; } = sheet;

    public string Name { get; } = name;

    /// <summary>Reihenfolge ab 1.</summary>
    public int Index { get; } = index;
}

/// <summary>
/// Zugriff auf die offene HiCAD-Szene (nur auf dem HiCAD-Thread aufrufen). Ergebnisse aus Spike S1:
/// Blattattribute wirken direkt und werden in der SZA gespeichert; <see cref="TitleBlock.Fillout(string, Node, DrawingSheet)"/>
/// fuellt nur den Schriftkopf des angegebenen Blatts, liest dabei aber SZENENattribute - Blattwerte werden dafuer kurz als
/// Szenenattribute gesetzt und danach zurueckgestellt.
/// </summary>
internal static class SceneAccess
{
    /// <summary>Szenenattribute, die nicht ins PDM gehoeren (temporaere Pfade, lange Listen).</summary>
    private static bool Skip(string name, string value) =>
        name.StartsWith("~", StringComparison.Ordinal) || name.Equals("mtd_dm", StringComparison.OrdinalIgnoreCase)
        || value.IndexOf('\n') >= 0 || value.Length > 512;

    public static Scene? ActiveScene(UnconstrainedContext ctx)
    {
        try { return ctx.ActiveScene; } catch (Exception) { return null; }
    }

    /// <summary>Aktives Zeichnungsblatt oder null.</summary>
    public static DrawingSheet? ActiveSheet(Scene scene)
    {
        try { return scene.ActiveDrawingSheet; } catch (Exception) { return null; }
    }

    /// <summary>Pfad der Szene in der Schreibweise des Dateisystems (HiCAD liefert GROSSBUCHSTABEN).</summary>
    public static string? FilePath(Scene scene)
    {
        var name = scene.Name;
        if (string.IsNullOrWhiteSpace(name) || !File.Exists(name)) return null;
        return TrueCase(Path.GetFullPath(name));
    }

    /// <summary>Zeichnungsblaetter: Blattbereiche der Szene, benannt nach dem Blattnamen, sonst nach der Blattnummer.</summary>
    public static IReadOnlyList<SceneSheet> Sheets(Scene scene)
    {
        var result = new List<SceneSheet>();
        var i = 0;
        foreach (var sheet in scene.DrawingSheets.Where(s => s.IsSheetArea).OrderBy(s => s.Number))
        {
            var name = string.IsNullOrWhiteSpace(sheet.Name) ? sheet.Number.ToString() : sheet.Name.Trim();
            result.Add(new SceneSheet(sheet, name, ++i));
        }
        return result;
    }

    public static Dictionary<string, string> Attributes(AttributeSet? set, bool forPdm = false)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (set is null) return d;
        foreach (Attrib a in set)
        {
            string? v;
            try { v = a.Value?.ToString(); } catch (Exception) { v = null; }
            if (v is null || string.IsNullOrEmpty(a.Name)) continue;
            if (forPdm && Skip(a.Name, v)) continue;
            d[a.Name] = v;
        }
        return d;
    }

    /// <summary>Blattwert: Blattattribut, sonst das Szenenattribut (das bisher im Schriftkopf steht).</summary>
    public static string? SheetValue(Scene scene, SceneSheet sheet, string attribute) =>
        Get(sheet.Sheet.AttributeSet, attribute) ?? Get(scene.AttributeSet, attribute);

    public static string? Get(AttributeSet set, string attribute)
    {
        var a = set.Find(attribute);
        if (a is null) return null;
        try { return a.Value?.ToString(); } catch (Exception) { return null; }
    }

    public static void Set(AttributeSet set, string attribute, string value) => set.SetValue<string>(attribute, value);

    /// <summary>
    /// Fuellt die Schriftkoepfe aller Zeichnungsblaetter neu. <paramref name="sheetAttributes"/>: Attribute mit Blattwert
    /// (z. B. _SZNATTRS04 Planinhalt); sie stehen waehrend des Ausfuellens des Blatts als Szenenattribut. Danach behalten die
    /// Szenenattribute die Werte des AKTIVEN Blatts (Praxistest E7: HiCAD fuellt den Plankopf beim Speichern erneut aus den
    /// Szenenattributen - sonst stuende nach dem Speichern wieder der alte Wert drin). Liefert die Zahl der Blaetter.
    /// </summary>
    public static int FillTitleBlocks(Scene scene, IReadOnlyCollection<string> sheetAttributes, string mapFile)
    {
        if (!File.Exists(mapFile)) throw new FileNotFoundException("Map für den Schriftkopf nicht gefunden.", mapFile);
        var sceneSet = scene.AttributeSet;
        var backup = sheetAttributes.ToDictionary(a => a, a => Get(sceneSet, a), StringComparer.OrdinalIgnoreCase);
        var scaleBackup = Get(sceneSet, ScaleAttribute);
        var sheets = Sheets(scene);
        DrawingSheet? activeSheet = null;
        try { activeSheet = scene.ActiveDrawingSheet; } catch (Exception) { /* ohne aktives Blatt: letztes Blatt */ }
        var keep = sheets.FirstOrDefault(s => activeSheet is not null && s.Sheet.Id == activeSheet.Id) ?? sheets.LastOrDefault();
        var count = 0;
        try
        {
            // aktives Blatt zuletzt, damit sein Schriftkopf und die Szenenattribute zusammenpassen
            foreach (var sheet in sheets.Where(s => s != keep).Concat(keep is null ? Enumerable.Empty<SceneSheet>() : new[] { keep }))
            {
                foreach (var attribute in sheetAttributes)
                {
                    var own = Get(sheet.Sheet.AttributeSet, attribute);
                    var value = own ?? backup[attribute];
                    if (value is not null) Set(sceneSet, attribute, value);
                    else if (sceneSet.Contains(attribute)) sceneSet.Remove(attribute);
                }
                // Massstab wie beim Ausfuellen in HiCAD (Probelauf 14.11.2026: ueber die API kam sonst der Blattmassstab 1:1)
                if (MainScale(sheet) is { } scale)
                {
                    Set(sceneSet, ScaleAttribute, scale);
                    PluginLog.Info($"  Blatt {sheet.Name}: Maßstab {scale}");
                }
                try
                {
                    TitleBlock.Fillout(mapFile, null, sheet.Sheet);
                    count++;
                }
                catch (Exception ex)
                {
                    PluginLog.Error("Schriftkopf Blatt " + sheet.Name, ex);
                }
            }
        }
        finally
        {
            foreach (var kv in backup)
            {
                var value = (keep is null ? null : Get(keep.Sheet.AttributeSet, kv.Key)) ?? kv.Value;
                if (value is null) { if (sceneSet.Contains(kv.Key)) sceneSet.Remove(kv.Key); }
                else Set(sceneSet, kv.Key, value);
            }
            if (scaleBackup is null) { if (sceneSet.Contains(ScaleAttribute)) sceneSet.Remove(ScaleAttribute); }
            else Set(sceneSet, ScaleAttribute, scaleBackup);
        }
        return count;
    }

    /// <summary>Attribut des Massstabs fuer die PDM-Map (dort statt "$MASSSTAB", den HiCAD ueber die API aus dem Blattmassstab nimmt).</summary>
    public const string ScaleAttribute = HiCadTitleBlockMap.ScaleAttribute;

    /// <summary>
    /// Hauptmassstab eines Blatts: der haeufigste Massstab seiner Ansichten ("1:75"), null ohne Ansichten. BV TAXI NAGEL:
    /// Blatt 2 = fuenf Ansichten 1:75, eine 1:100 -> 1:75 (so stand es im von HiCAD gedruckten Plan).
    /// </summary>
    public static string? MainScale(SceneSheet sheet)
    {
        var scales = new List<double>();
        try
        {
            foreach (View view in sheet.Sheet.Views)
            {
                try
                {
                    double s = view.Scale;
                    if (s > 0) scales.Add(s);
                }
                catch (Exception) { /* Ansicht ohne Massstab */ }
            }
        }
        catch (Exception ex)
        {
            PluginLog.Error("Ansichten Blatt " + sheet.Name, ex);
        }
        if (scales.Count == 0) return null;
        var main = scales.GroupBy(s => Math.Round(s, 6)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        PluginLog.Info($"  Blatt {sheet.Name}: Ansichtsmaßstäbe {string.Join(", ", scales.Select(s => s.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)))}");
        return FormatScale(main);
    }

    /// <summary>Massstabsfaktor als Text: 0.0133 -> "1:75", 2 -> "2:1", 1 -> "1:1".</summary>
    public static string FormatScale(double factor) =>
        factor >= 1
            ? $"{Math.Round(factor):0}:1"
            : $"1:{Math.Round(1 / factor):0}";

    /// <summary>Kantenlaenge der Vorschau in Pixel (Seitenverhaeltnis bleibt).</summary>
    public const int PreviewSize = 512;

    /// <summary>
    /// Vorschau der aktiven Szene fuer das PDM (PNG, weisser Grund): HiCAD-SnapShot der aktuellen Ansicht. Der
    /// Windows-Vorschau-Handler von HiCAD liefert fuer Szenen ohne eingebettetes Bild ein Werbebild und bleibt deshalb aus
    /// (ShellPreviewProvider). Null, wenn HiCAD kein Bild liefert - die Vorschau ist optional.
    /// </summary>
    public static byte[]? Preview()
    {
        try
        {
            var snap = new SnapShot
            {
                Background = SnapShot.BackgroundOption.UserColor,
                BackgroundColor = new ISD.CAD.Base.MaterialColor(System.Drawing.Color.White),
            };
            using var image = snap.Create(new System.Drawing.Size(PreviewSize, PreviewSize), true);
            if (image is null) return null;
            using var ms = new MemoryStream();
            image.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            PluginLog.Info($"  Vorschau: {image.Width} x {image.Height} Pixel, {ms.Length / 1024} KB");
            return ms.ToArray();
        }
        catch (Exception ex)
        {
            PluginLog.Error("Vorschau", ex);
            return null;
        }
    }

    /// <summary>Blaetter fuer den Check-in (Name, Reihenfolge, Blattattribute).</summary>
    public static List<SheetInfo> SheetInfos(Scene scene) =>
        Sheets(scene).Select(s => new SheetInfo(s.Index, s.Name, Attributes(s.Sheet.AttributeSet, forPdm: true))).ToList();

    private static string TrueCase(string path)
    {
        try
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(path)!);
            var file = dir.GetFiles(Path.GetFileName(path)).FirstOrDefault();
            var parts = new Stack<string>();
            for (var d = file?.Directory ?? dir; d is not null; d = d.Parent)
            {
                var parent = d.Parent;
                if (parent is null) { parts.Push(d.FullName.ToUpperInvariant()); break; }
                parts.Push(parent.GetDirectories(d.Name).FirstOrDefault()?.Name ?? d.Name);
            }
            return Path.Combine(parts.Concat(new[] { file?.Name ?? Path.GetFileName(path) }).ToArray());
        }
        catch (Exception)
        {
            return path;
        }
    }
}
