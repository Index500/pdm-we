using System;
using System.Collections.Generic;
using System.Linq;
using ISD.CAD.Base;
using ISD.CAD.Data;
using Pdm.Contracts;

namespace Pdm.HiCad;

/// <summary>Eine Stuecklistenposition der Szene (alle Vorkommen einer Positionsnummer zusammengefasst).</summary>
internal sealed record ScenePosition(string Position, bool Standard, ArticleKind Kind, string Name, string? Material, int Count);

/// <summary>
/// Teile der Szene fuer das PDM (Entscheidung 15, Stufe 1: Szene = Dokument, interne Teile = Artikel). Gelesen wird der
/// Teilebaum: stuecklistenrelevante Knoten mit Positionsnummer, je Position zusammengefasst. Normteile werden
/// Bibliotheksartikel (Schluessel = Normbezeichnung), alle anderen Szenenteile mit Sachnummer "Auftrag-Position".
/// Positionen ohne Nummer (0) und nicht stuecklistenrelevante Teile (z. B. Kugellager ohne Position) bleiben draussen.
/// </summary>
internal static class ScenePartReader
{
    /// <summary>Teileattribute mit der Benennung (HiCAD-Stueckliste), danach der Knotenname.</summary>
    private static readonly string[] NameAttributes = { "$BB", "$01" };

    /// <summary>
    /// Teileattribute mit dem Werkstoff (der Katalogwerkstoff am Teil ist nur eine Katalog-ID). Praxistest BV TAXI NAGEL:
    /// Stahlbauteile tragen "$07" = Werkstoff (S235JR) und "$08" = Werkstoffnummer (1.0038).
    /// </summary>
    private static readonly string[] MaterialAttributes = { "$07", "$WN", "$WERKSTOFF" };

    public static List<ScenePosition> Read(Scene scene, Action<string>? diagnose = null)
    {
        var found = new List<(string Pos, bool Standard, ArticleKind Kind, string Name, string? Material)>();
        var diagnosed = 0;
        void Walk(Node node, int depth)
        {
            if (depth > 30) return;
            try
            {
                var type = node.Type;
                if (type != NodeType.MainAssembly && Relevant(node) && Position(node) is { } pos)
                {
                    var attributes = SceneAccess.Attributes(node.AttributeSet);
                    var name = NameAttributes.Select(a => attributes.TryGetValue(a, out var v) ? v.Trim() : "").FirstOrDefault(v => v.Length > 0)
                               ?? node.Name ?? "Position " + pos;
                    var standard = node.IsStandardPart || type == NodeType.StandardPart;
                    var material = MaterialAttributes.Select(a => attributes.TryGetValue(a, out var v) ? v.Trim() : "").FirstOrDefault(v => v.Length > 0);
                    found.Add((pos, standard, type == NodeType.Assembly ? ArticleKind.Assembly : standard ? ArticleKind.StandardPart : ArticleKind.Part, name, material));
                    if (diagnose is not null && !standard && diagnosed++ < 3)
                        diagnose($"  Teil {pos} „{name}“ [{type}]: Werkstoff-Katalog {SafeMaterial(node)}; Attribute: "
                                 + string.Join(", ", attributes.Where(a => a.Value.Length is > 0 and < 60).Select(a => $"{a.Key}={a.Value}")));
                }
            }
            catch (Exception ex)
            {
                diagnose?.Invoke("  Knoten nicht lesbar: " + ex.Message);
            }
            try
            {
                foreach (Node child in node.SubNodes) Walk(child, depth + 1);
            }
            catch (Exception ex)
            {
                diagnose?.Invoke("  Unterknoten nicht lesbar: " + ex.Message);
            }
        }
        foreach (Node main in scene.MainNodes) Walk(main, 0);

        return found
            .GroupBy(f => (f.Pos, f.Standard))
            .Select(g =>
            {
                var first = g.First();
                return new ScenePosition(first.Pos, first.Standard, first.Kind, first.Name,
                    g.Select(x => x.Material).FirstOrDefault(m => !string.IsNullOrEmpty(m)), g.Count());
            })
            .OrderBy(p => int.TryParse(p.Position, out var n) ? n : int.MaxValue).ThenBy(p => p.Position, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Blechteile der Szene (Knotentyp Blech), fuer die DXF-Abwicklungen (E7f).</summary>
    public static int CountSheetMetal(Scene scene, Action<string>? log = null)
    {
        var count = 0;
        var types = new Dictionary<string, int>(StringComparer.Ordinal);
        void Walk(Node node, int depth)
        {
            if (depth > 30) return;
            try
            {
                var type = node.Type;
                types[type.ToString()] = types.TryGetValue(type.ToString(), out var n) ? n + 1 : 1;
                if (type is NodeType.SheetMetal or NodeType.SteelPlate) count++;   // Blech und Stahlbaublech (Brennteil)
            }
            catch (Exception) { }
            try { foreach (Node child in node.SubNodes) Walk(child, depth + 1); } catch (Exception) { }
        }
        try { foreach (Node main in scene.MainNodes) Walk(main, 0); } catch (Exception) { }
        log?.Invoke("  Knotentypen: " + string.Join(", ", types.Select(t => $"{t.Key}×{t.Value}")) + $" – Blechteile: {count}");
        return count;
    }

    private static bool Relevant(Node node)
    {
        try
        {
            if (node.BomRelevanceState is { } state) return state == BomRelevanceState.Relevant;
            return node.IsPartsListRelevant;
        }
        catch (Exception) { return false; }
    }

    private static string? Position(Node node)
    {
        try
        {
            var n = node.Properties?.ItemNumber ?? 0;
            return n > 0 ? n.ToString() : null;
        }
        catch (Exception) { return null; }
    }

    private static string SafeMaterial(Node node)
    {
        try
        {
            var m = node.Properties?.Material;
            return m is null || !m.Valid ? "–" : $"{m.StandardId}/{m.ItemId}";
        }
        catch (Exception) { return "?"; }
    }
}
