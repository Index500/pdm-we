using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pdm.Derivatives;

/// <summary>Eine von HiCAD gemeldete Abwicklung (je Blech-Instanz eine Datei).</summary>
public sealed record FlatPatternSheet(string Source, int ItemNumber, string Name, int Count, double Thickness, double Length, double Width, string? Material);

/// <summary>Ausgewaehlte Abwicklung mit dem Dateinamen-Zusatz ("Pos122" bzw. "Pos122_2").</summary>
public sealed record FlatPatternChoice(FlatPatternSheet Sheet, string Suffix, bool Deviating);

/// <summary>
/// Auswahl der DXF-Abwicklungen (E7f, Probelauf 14.11.2026): HiCAD schreibt je Blech-INSTANZ eine eigene Datei (BV TAXI
/// NAGEL: 115 Dateien fuer 41 Positionen; die Dateien einer Position unterscheiden sich nur in der Lage). Eine Position
/// steht in HiCAD fuer gleiche Teile, also bleibt je Position EINE Datei. Weicht eine weitere Datei derselben Position in
/// Dicke oder Platinenmass ab, bleibt sie mit Zusatz "_2" erhalten und wird als abweichend gemeldet.
/// Bleche ohne Position (0) werden nicht zusammengefasst.
/// </summary>
public static class FlatPatterns
{
    public static List<FlatPatternChoice> Select(IEnumerable<FlatPatternSheet> sheets)
    {
        var result = new List<FlatPatternChoice>();
        var byPosition = new Dictionary<int, List<FlatPatternChoice>>();
        var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reported in sheets)
        {
            if (!seenSources.Add(reported.Source)) continue;               // dieselbe Datei mehrfach gemeldet
            // weitere Instanzen meldet HiCAD mit Position 0 und 0 Stueck, die Position steht aber im Dateinamen ("0xBl 15_Pos--102.dxf")
            var s = reported.ItemNumber > 0 || PositionFromName(reported.Source) is not { } fromName ? reported : reported with { ItemNumber = fromName };
            if (s.ItemNumber <= 0)
            {
                result.Add(new FlatPatternChoice(s, "", false));
                continue;
            }
            if (!byPosition.TryGetValue(s.ItemNumber, out var kept)) byPosition[s.ItemNumber] = kept = new List<FlatPatternChoice>();
            if (kept.Any(k => Same(k.Sheet, s))) continue;                 // weitere Instanz derselben Position
            var suffix = "Pos" + s.ItemNumber.ToString(CultureInfo.InvariantCulture) + (kept.Count == 0 ? "" : "_" + (kept.Count + 1));
            var choice = new FlatPatternChoice(s, suffix, kept.Count > 0);
            kept.Add(choice);
            result.Add(choice);
        }
        return result;
    }

    /// <summary>Position aus dem HiCAD-Dateinamen der Abwicklung ("1xBl 20_Pos--107(1).dxf" -> 107), sonst null.</summary>
    public static int? PositionFromName(string path)
    {
        var m = System.Text.RegularExpressions.Regex.Match(System.IO.Path.GetFileNameWithoutExtension(path), @"_Pos-*(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
    }

    /// <summary>Gleiche Dicke (0,05 mm) und gleiches Platinenmass (1 mm, Laenge/Breite in beliebiger Lage).</summary>
    public static bool Same(FlatPatternSheet a, FlatPatternSheet b)
    {
        if (Math.Abs(a.Thickness - b.Thickness) > 0.05) return false;
        var (a1, a2) = (Math.Max(a.Length, a.Width), Math.Min(a.Length, a.Width));
        var (b1, b2) = (Math.Max(b.Length, b.Width), Math.Min(b.Length, b.Width));
        return Math.Abs(a1 - b1) <= 1 && Math.Abs(a2 - b2) <= 1;
    }
}
