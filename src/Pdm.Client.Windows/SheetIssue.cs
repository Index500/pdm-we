namespace Pdm.Client.Windows;

/// <summary>Ausgabe je Blatt (0.53.0): welche Blaetter hinausgingen, im Umlauf-Vermerk festhalten.</summary>
public static class SheetIssue
{
    /// <summary>
    /// Notiz fuer den Umlauf: "Blatt 2" bzw. "Blätter 1, 3 (einzeln)", dahinter die Notiz des Anwenders.
    /// Ohne Blattauswahl (Gesamt-PDF) bleibt die Notiz unveraendert.
    /// </summary>
    public static string? Note(IReadOnlyCollection<int>? sheets, string? note)
    {
        if (sheets is not { Count: > 0 }) return note;
        var list = string.Join(", ", sheets.Distinct().Order());
        var text = sheets.Distinct().Count() == 1 ? $"Blatt {list} (einzeln)" : $"Blätter {list} (einzeln)";
        return string.IsNullOrWhiteSpace(note) ? text : $"{text} · {note.Trim()}";
    }

    /// <summary>Anzeige im Dialog: "Blatt 2 – Grundriss", wenn der Blattname mehr als die Nummer ist.</summary>
    public static string Label(int number, string? sheetName) =>
        sheetName is { Length: > 0 } n && n != number.ToString() ? $"Blatt {number} – {n}" : $"Blatt {number}";
}
