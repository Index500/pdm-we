using ClosedXML.Excel;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>
/// Trefferliste als Excel: Stammdaten je Dokument und alle PDM-Felder (PDM-Wert, sonst Wert in der Datei).
/// Kopfzeile fixiert, Autofilter, Spaltenbreiten passend.
/// </summary>
public static class DocumentListExcel
{
    public static void Write(string path, IReadOnlyList<DocumentSummary> docs, IReadOnlyList<FieldDefinitionInfo> fields,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, string>> values, string title)
    {
        // nur Felder, die in der Liste vorkommen (Klassenfelder sonst leer), Reihenfolge wie in der Maske
        var used = fields.Where(f => f.Level != FieldLevel.Sheet && values.Values.Any(v => v.ContainsKey(f.Key)))
            .OrderBy(f => f.ClassId is null ? 0 : 1).ThenBy(f => f.SortOrder).ToList();
        using var book = new XLWorkbook();
        var sheet = book.Worksheets.Add("Dokumente");
        string[] fixedHeaders = ["Nummer", "Datei", "Ordner", "Projekt", "Art", "CAD", "Status", "Index", "Version", "Ausgecheckt von", "Artikel", "Klasse"];
        var headers = fixedHeaders.Concat(used.Select(f => f.Label)).ToList();
        for (var c = 0; c < headers.Count; c++) sheet.Cell(1, c + 1).Value = headers[c];

        var row = 2;
        foreach (var d in docs)
        {
            object?[] cells =
            [
                d.Number, d.FileName, d.FolderPath, d.ProjectNumber, DocumentKindConverter.Text(d.Kind), d.CadSystem.ToString(),
                StateText(d.State), d.Revision == "-" ? "" : d.Revision, d.LatestVersion, d.LockedBy, d.ArticleNumber, d.ClassName,
            ];
            for (var c = 0; c < cells.Length; c++) Set(sheet.Cell(row, c + 1), cells[c]);
            var v = values.GetValueOrDefault(d.Id);
            for (var i = 0; i < used.Count; i++) Set(sheet.Cell(row, fixedHeaders.Length + i + 1), v?.GetValueOrDefault(used[i].Key));
            row++;
        }

        var range = sheet.Range(1, 1, Math.Max(1, row - 1), headers.Count);
        range.SetAutoFilter();
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF4");
        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents(1, Math.Min(row, 300), 8, 60);
        book.Properties.Title = title;
        book.SaveAs(path);
    }

    private static void Set(IXLCell cell, object? value)
    {
        switch (value)
        {
            case null: return;
            case int i: cell.Value = i; break;
            default: cell.Value = value.ToString(); break;
        }
    }

    private static string StateText(LifecycleState s) => s switch
    {
        LifecycleState.InWork => "In Arbeit",
        LifecycleState.InReview => "In Prüfung",
        LifecycleState.Released => "Freigegeben",
        LifecycleState.Obsolete => "Ungültig",
        _ => s.ToString(),
    };
}
