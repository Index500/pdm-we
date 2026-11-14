using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Pdm.Contracts;

/// <summary>Eigenschaften, die die PDM-Clients beim Lesen der CAD-Dateien zusaetzlich setzen (Praefix "PDM:").</summary>
public static class PdmPropertyNames
{
    /// <summary>Untertyp, z. B. "SheetMetal" (Blech, E4).</summary>
    public const string SubType = "PDM:SubType";

    /// <summary>Anzahl der Blechteile in einer HiCAD-Szene (E7f): ab 1 gibt es DXF-Abwicklungen.</summary>
    public const string SheetMetalCount = "PDM:SheetMetalCount";

    /// <summary>Stuecklistenstruktur des Bauteils bzw. der Baugruppe (<see cref="Contracts.BomStructure"/>), E9.</summary>
    public const string BomStructure = "PDM:BomStructure";

    /// <summary>Content-Center-Familie, z. B. "DIN EN 14399-4" (Normteil bzw. Normprofil), E9.</summary>
    public const string ContentFamily = "PDM:ContentFamily";
}

/// <summary>
/// Regel fuer Normteile und Kaufteile (Entscheidung 10), gleich in Client und Server:
/// Stuecklistenstruktur "Kaufteil" mit Content-Center-Familie = Normteil, ohne = Kaufteil. Solche Teile werden EINMAL als
/// Artikel gefuehrt und ueber die Normbezeichnung bzw. Sachnummer in allen Auftraegen wiedererkannt.
/// Ein Content-Center-Profil, das zugeschnitten und gefertigt wird (Stuecklistenstruktur "Normal"), bleibt ein eigenes Teil.
/// </summary>
public static class LibraryParts
{
    /// <summary>Eigenschaften fuer die Benennung, in dieser Reihenfolge (Inventor-iProperties, Vorlagen von W+E).</summary>
    public static readonly string[] NameProperties = ["Description", "BENENNUNG3", "Title"];

    public const string PartNumberProperty = "Part Number";

    /// <summary>
    /// Bibliotheksteil aus den Dateieigenschaften, sonst null. <paramref name="always"/>: auch ohne "Kaufteil" (Datei liegt
    /// ausserhalb des Auftrags und wird nicht eingecheckt) - dann Normteil bei Content-Center-Familie, sonst "Sonstiges".
    /// </summary>
    public static LibraryPart? FromProperties(string fileName, IReadOnlyDictionary<string, string>? properties, bool always = false, string? sourcePath = null)
    {
        properties ??= new Dictionary<string, string>();
        var purchased = properties.TryGetValue(PdmPropertyNames.BomStructure, out var s) && string.Equals(s, nameof(BomStructure.Purchased), StringComparison.OrdinalIgnoreCase);
        if (!purchased && !always) return null;
        var family = Value(properties, PdmPropertyNames.ContentFamily);
        var partNumber = Value(properties, PartNumberProperty) ?? Path.GetFileNameWithoutExtension(fileName);
        var name = NameProperties.Select(p => Value(properties, p)).FirstOrDefault(v => v is not null) ?? partNumber;
        var kind = family is not null ? ArticleKind.StandardPart : purchased ? ArticleKind.Purchased : ArticleKind.Other;
        return new LibraryPart(partNumber, kind, name, family is null ? null : partNumber, partNumber, sourcePath);
    }

    /// <summary>Schluessel zum Wiedererkennen: Leerraum zusammengefasst, gross geschrieben.</summary>
    public static string NormalizeKey(string? key) =>
        key is null ? "" : Regex.Replace(key.Trim(), @"\s+", " ").ToUpperInvariant();

    private static string? Value(IReadOnlyDictionary<string, string> p, string key) =>
        p.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
}

/// <summary>Deutsche Bezeichnungen der Beziehungsarten (E10), gleich in Server und Explorer.</summary>
public static class RelationTypes
{
    public static string Text(RelationType type) => type switch
    {
        RelationType.Reference => "Referenz",
        RelationType.Drawing => "Zeichnung",
        RelationType.Derivative => "Ableitung",
        RelationType.Construction => "Bauteil-Konstruktion",
        RelationType.Structure => "Struktur",
        RelationType.Datasheet => "Datenblatt",
        RelationType.TestReport => "Prüfbericht",
        RelationType.Certificate => "Zeugnis / Zertifikat",
        RelationType.Calculation => "Berechnung",
        _ => "Sonstiges",
    };
}
