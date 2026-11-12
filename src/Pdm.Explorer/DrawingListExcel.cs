using System.IO;
using System.Text.Json;
using ClosedXML.Excel;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>
/// Zeichnungsliste je Projekt als Excel (E5): fuellt die Vorlage von W+E ("Zeichnungsliste_Vorlage.xlsx", Blatt
/// "Status in Arbeit": Zeichnungs Nr. | Index vom | Benennung | Freigabe TB | Pausdatum | ersetzt Aend.Index vom |
/// Fertigstellung | Bemerkungen). Die Vorlage selbst wird nie veraendert, es entsteht immer eine neue Datei.
/// </summary>
public static class DrawingListExcel
{
    public const string TemplateName = "Zeichnungsliste_Vorlage.xlsx";

    /// <summary>
    /// Vorlage suchen: im Auftragsordner des Projekts (wie heute), sonst unter ProgramData\PDM W+E\Vorlagen; null = ohne Vorlage.
    /// </summary>
    public static string? FindTemplate(string? orderFolder)
    {
        if (orderFolder is not null && Directory.Exists(orderFolder))
        {
            var preferred = Path.Combine(orderFolder, "06_Zeichnungen", TemplateName);
            if (File.Exists(preferred)) return preferred;
            var any = SafeFiles(orderFolder, "Zeichnungsliste*Vorlage*.xlsx", 2).FirstOrDefault();
            if (any is not null) return any;
        }
        var central = Path.Combine(PdmPaths.DataDirectory, "Vorlagen", TemplateName);
        return File.Exists(central) ? central : null;
    }

    /// <summary>Auftragsordner zum Projekt: in den Arbeitsbereichen aus client.json (z. B. "...\Aufträge") bis zwei Ebenen tief.</summary>
    public static string? FindOrderFolder(string projectNumber)
    {
        foreach (var root in Workspaces())
        {
            foreach (var dir in SafeDirs(root, 2))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith(projectNumber, StringComparison.OrdinalIgnoreCase)
                    && (name.Length == projectNumber.Length || !char.IsDigit(name[projectNumber.Length])))
                {
                    return dir;
                }
            }
        }
        return null;
    }

    private static IEnumerable<string> Workspaces()
    {
        try
        {
            if (!File.Exists(PdmPaths.ClientConfigFile)) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(PdmPaths.ClientConfigFile));
            return doc.RootElement.TryGetProperty("Workspaces", out var w) && w.ValueKind == JsonValueKind.Array
                ? w.EnumerateArray().Select(e => e.GetString()).Where(s => !string.IsNullOrWhiteSpace(s) && Directory.Exists(s)).Select(s => s!).ToList()
                : [];
        }
        catch (Exception) { return []; }
    }

    private static IEnumerable<string> SafeDirs(string root, int depth)
    {
        string[] dirs;
        try { dirs = Directory.GetDirectories(root); } catch (Exception) { yield break; }
        foreach (var d in dirs)
        {
            yield return d;
            if (depth > 1) foreach (var sub in SafeDirs(d, depth - 1)) yield return sub;
        }
    }

    private static IEnumerable<string> SafeFiles(string root, string pattern, int depth)
    {
        string[] files;
        try { files = Directory.GetFiles(root, pattern); } catch (Exception) { files = []; }
        foreach (var f in files) yield return f;
        if (depth > 0) foreach (var d in SafeDirs(root, 1)) foreach (var f in SafeFiles(d, pattern, depth - 1)) yield return f;
    }

    // ------------------------------------------------------------------ Fuellen

    public static void Write(DrawingListInfo list, string? template, string target)
    {
        using var wb = template is null ? Blank() : new XLWorkbook(template);
        var ws = wb.Worksheets.FirstOrDefault(w => w.Name.StartsWith("Status", StringComparison.OrdinalIgnoreCase)) ?? wb.Worksheet(1);

        // Kopf (Positionen wie in der Vorlage)
        ws.Cell("F1").Value = list.Project.Number;
        ws.Cell("H1").Value = list.Project.Customer ?? "";
        ws.Cell("F3").Value = list.Project.Name;
        ws.Cell("E4").Value = DateTime.Today;
        ws.Cell("E4").Style.DateFormat.Format = "dd.MM.yyyy";

        // Kopfzeile der Tabelle suchen ("Zeichnungs Nr."), darunter die Zeilen
        var header = Enumerable.Range(1, 20).FirstOrDefault(r => ws.Cell(r, 1).GetString().Trim().StartsWith("Zeichnungs", StringComparison.OrdinalIgnoreCase));
        var first = (header == 0 ? 5 : header) + 1;
        var last = Math.Max(ws.LastRowUsed()?.RowNumber() ?? first, first + list.Rows.Count);
        for (var r = first; r <= last; r++)
        {
            for (var c = 1; c <= 8; c++) ws.Cell(r, c).Clear(XLClearOptions.Contents);
        }

        var row = first;
        foreach (var d in list.Rows)
        {
            ws.Cell(row, 1).Value = d.DrawingNumber;
            ws.Cell(row, 2).Value = d.Revision == "-" ? "–" : $"{d.Revision} vom {Date(d.ReleasedAtUtc)}";
            ws.Cell(row, 3).Value = d.Title;
            ws.Cell(row, 4).Value = d.ReleasedAtUtc is null ? "" : $"{Date(d.ReleasedAtUtc)} {d.ReleasedBy}".Trim();
            if (d.LastIssuedAtUtc is { } issued)
            {
                ws.Cell(row, 5).Value = DateTime.SpecifyKind(issued, DateTimeKind.Utc).ToLocalTime().Date;
                ws.Cell(row, 5).Style.DateFormat.Format = "dd.MM.yyyy";
            }
            ws.Cell(row, 6).Value = d.PreviousRevision is null ? "" : $"{d.PreviousRevision} vom {Date(d.PreviousReleasedAtUtc)}";
            ws.Cell(row, 8).Value = d.Remarks ?? "";
            row++;
        }
        wb.SaveAs(target);
    }

    private static string Date(DateTime? utc) =>
        utc is { } d ? DateTime.SpecifyKind(d, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy") : "";

    /// <summary>Ohne Vorlage: gleiche Spalten, schlicht formatiert.</summary>
    private static XLWorkbook Blank()
    {
        var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Status in Arbeit");
        ws.Cell("C1").Value = "Zeichnungsliste";
        ws.Cell("C1").Style.Font.Bold = true;
        ws.Cell("C1").Style.Font.FontSize = 16;
        ws.Cell("E1").Value = "Auftrag Nr.:";
        ws.Cell("G1").Value = "Kunde:";
        ws.Cell("E3").Value = "Bezeichnung:";
        ws.Cell("D4").Value = "Datum:";
        string[] headers = ["Zeichnungs Nr.", "Index vom", "Benennung der Zeichnung", "Freigabe TB", "Pausdatum", "ersetzt Änd.Index vom", "Fertigstellung", "Bemerkungen"];
        for (var i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(5, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#F2EFE8");
            cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }
        double[] widths = [16, 18, 40, 20, 12, 20, 14, 40];
        for (var i = 0; i < widths.Length; i++) ws.Column(i + 1).Width = widths[i];
        return wb;
    }
}
