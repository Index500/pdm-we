using System;

namespace Pdm.Contracts;

/// <summary>
/// Ziel eines Feldes in HiCAD (Erweiterung E7, Spike S1): <c>"Szene:_SZNATTRS05"</c> = Szenenattribut,
/// <c>"Blatt:_SZNATTRS04"</c> = Wert je Zeichnungsblatt (in der Datei als Blattattribut gespeichert, im Schriftkopf des
/// Blatts ueber die Map <c>SchrFe_ausAttr.dat</c>), <c>"Teil:$BB"</c> = Teileattribut (noch nicht uebertragen).
/// </summary>
public static class HiCadTarget
{
    public const string Scene = "Szene";

    public const string Sheet = "Blatt";

    public const string Part = "Teil";

    /// <summary>Zerlegt "Ebene:Attribut"; false bei leerem oder ungueltigem Ziel.</summary>
    public static bool TryParse(string? target, out string scope, out string attribute)
    {
        scope = attribute = "";
        if (string.IsNullOrWhiteSpace(target)) return false;
        var i = target!.IndexOf(':');
        if (i <= 0 || i == target.Length - 1) return false;
        scope = target.Substring(0, i).Trim();
        attribute = target.Substring(i + 1).Trim();
        return scope.Length > 0 && attribute.Length > 0;
    }

    /// <summary>Attribut eines Ziels mit der verlangten Ebene, sonst null.</summary>
    public static string? AttributeOf(string? target, string wantedScope) =>
        TryParse(target, out var scope, out var attribute) && string.Equals(scope, wantedScope, StringComparison.OrdinalIgnoreCase) ? attribute : null;

    /// <summary>
    /// <see cref="TransferValue.PropertySet"/> fuer HiCAD: "Szene" bzw. "Blatt:&lt;Blattname&gt;".
    /// </summary>
    public static string SheetSet(string sheetName) => Sheet + ":" + sheetName;
}

/// <summary>Schluessel von Blattfeldern: "&lt;Feld&gt;@&lt;Blattname&gt;", z. B. "planinhalt@1001".</summary>
public static class FieldKeys
{
    public const char SheetSeparator = '@';

    /// <summary>Inhalt / Benennung des Dokuments; zugleich die Benennung seines Artikels (0.64.0).</summary>
    public const string Benennung = "benennung";

    /// <summary>
    /// Auftragsnummer (Entscheidung 19): steht im Schriftkopf, wird je Dokument gepflegt und aus dem Projekt vorbelegt.
    /// Das Projekt selbst heisst kuenftig nach der Sache („Schallschutzwand“), nicht nach dem Auftrag.
    /// </summary>
    public const string Auftragsnummer = "auftragsnummer";

    /// <summary>Felder, die aus dem Projekt kommen - sie gehoeren in den Schriftkopf jeder neu angelegten Datei.</summary>
    public const string Projektnummer = "projektnummer";

    public const string Kunde = "kunde";

    public const string Projektbezeichnung = "projektbezeichnung";

    public static string ForSheet(string key, string sheet) => key + SheetSeparator + sheet;

    /// <summary>Zerlegt einen Schluessel; <paramref name="sheet"/> ist null bei Dokumentfeldern.</summary>
    public static string Split(string key, out string? sheet)
    {
        var i = key.IndexOf(SheetSeparator);
        if (i <= 0) { sheet = null; return key; }
        sheet = key.Substring(i + 1);
        return key.Substring(0, i);
    }
}

/// <summary>
/// Map fuer den Plankopf (<c>SchrFe_ausAttr.dat</c>) beim Ausfuellen durch das PDM-Plugin. HiCAD berechnet
/// <c>$MASSSTAB</c> beim Ausfuellen ueber die API aus dem Blattmassstab (BV TAXI NAGEL: 1:1), beim eigenen Ausfuellen
/// stand dort 1:75. Die Kopie liest den Massstab deshalb aus dem Szenenattribut <see cref="ScaleAttribute"/>, das das
/// Plugin je Blatt setzt (Probelauf 14.11.2026). Alle anderen Zeilen bleiben gleich - fehlende Zeilen wuerden die Felder leeren.
/// </summary>
public static class HiCadTitleBlockMap
{
    public const string ScaleAttribute = "PDM_MASSSTAB";

    public static string WithPdmScale(string mapText) =>
        System.Text.RegularExpressions.Regex.Replace(mapText, @"(?m)^(\s*1\s+s\s+)\$MASSSTAB(?=\s)", "${1}" + ScaleAttribute);
}
