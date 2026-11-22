using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Pdm.Contracts;

/// <summary>
/// Wiederholteile (0.72.0): Bauteile, die in mehreren Auftraegen unveraendert verwendet werden - eine Fussplatte, eine
/// Konsole, ein Anschlussflansch. Sie werden EINMAL gefuehrt und behalten in jedem Auftrag dieselbe Datei, dieselbe
/// Dokumentnummer und denselben Artikel; kopiert wird nichts.
///
/// Dafuer liegen sie nicht in einem Auftragsordner, sondern im Wiederholteil-Ordner direkt im Arbeitsbereich
/// (neben den Auftragsordnern, z. B. „…\Konstruktion\Wiederholteile\“). Eine fuehrende Sortiernummer ist erlaubt
/// („00 - Wiederholteile“), damit der Ordner oben in der Liste stehen kann.
///
/// Folgen daraus, ueberall gleich:
/// - Sie gehoeren keinem Projekt (<c>ProjectId</c> bleibt leer); die Projektfelder einer Baugruppe erben sie nicht.
/// - Eine Baugruppe darf ueber den Auftrag hinweg auf sie verweisen - der Check-in nimmt sie mit, weil sie unter
///   demselben Arbeitsbereich liegen, und der Verwendungsnachweis zeigt alle Aufträge.
/// - „Kopieren mit neuer Nummer“ laesst sie in Ruhe: Die Kopie verwendet dasselbe Wiederholteil weiter.
/// - Eine Aenderung trifft alle Aufträge, die es verwenden. Deshalb warnen Add-in und Explorer vor dem Auschecken mit
///   der Liste dieser Aufträge; der uebliche Weg ist „Neuer Index“ statt stiller Aenderung.
///
/// Unterschied zu Norm- und Kaufteilen (Entscheidung 10, <see cref="LibraryParts"/>): Die liegen in der CAD-Bibliothek,
/// werden nie eingecheckt und haben nur einen Artikel. Ein Wiederholteil ist eine eigene Konstruktion von W+E mit
/// Dokument, Versionen, Index und Freigabe - nur eben ohne Auftrag.
/// </summary>
public static class RepeatParts
{
    /// <summary>Name des Ordners im Arbeitsbereich (ohne eine moegliche Sortiernummer davor).</summary>
    public const string FolderName = "Wiederholteile";

    private static readonly Regex FolderPattern =
        new(@"^(?:\d+[\s_\-]+)?" + FolderName + @"$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Ist das der Wiederholteil-Ordner? Geprueft wird ein einzelner Ordnername, nicht ein Pfad.</summary>
    public static bool IsFolder(string? folderName) =>
        !string.IsNullOrWhiteSpace(folderName) && FolderPattern.IsMatch(folderName!.Trim());

    /// <summary>
    /// Liegt dieser Tresorpfad im Wiederholteil-Ordner? Massgeblich ist wie ueberall der erste Ordner
    /// („Wiederholteile/01_Bauteile/Fussplatte.ipt“ ja, „25007/02_Bauteile“ nein).
    /// </summary>
    public static bool Contains(string? folderPath) => IsFolder(First(folderPath));

    /// <summary>Erster Ordner eines Tresorpfads („25007/02_Bauteile“ -> „25007“), leer wenn keiner.</summary>
    public static string First(string? folderPath) =>
        (folderPath ?? "").Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    /// <summary>
    /// Auftraege, die ein Wiederholteil verwenden: die ersten Ordner der Verwender, ohne Wiederholteile selbst
    /// (eine Baugruppe im Wiederholteil-Ordner ist kein Auftrag) und ohne Dubletten, in Reihenfolge.
    /// </summary>
    public static IReadOnlyList<string> Orders(IEnumerable<string?> folderPaths) =>
        folderPaths.Select(First).Where(f => f.Length > 0 && !IsFolder(f))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
}
