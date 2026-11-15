using System.Globalization;
using System.IO;
using ClosedXML.Excel;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>Kopfdaten der Excel-Stueckliste (Projekt, Dokument, Ersteller).</summary>
public sealed record BomHead(string? OrderNumber, string? Customer, string? ProjectName, string CreatedBy, DateTime Date);

/// <summary>
/// Stueckliste als Excel (E14): fuellt eine Vorlage "Stueckliste_Vorlage.xlsx" (Auftragsordner, sonst
/// ProgramData\PDM W+E\Vorlagen) oder erzeugt eine schlichte Liste im Stil der W+E-Zeichnungsliste. Die Vorlage wird
/// nach Beschriftungen gefuellt, nicht nach festen Zellen: Kopfwerte rechts neben "Auftrag Nr.:", "Kunde:" ...,
/// Spalten ueber die Ueberschriftenzeile (die Zeile mit "Pos."). Die Vorlage selbst bleibt unveraendert.
/// </summary>
public static class BomExcel
{
    public const string TemplateName = "Stueckliste_Vorlage.xlsx";

    /// <summary>Spalten der Liste ohne Vorlage (Ueberschriften wie in der Vorlage erwartet).</summary>
    public static readonly string[] DefaultColumns =
        ["Ebene", "Pos.", "Menge", "Gesamt", "Benennung", "Sachnummer", "Werkstoff", "Normbezeichnung", "Artikel", "Teiletyp"];

    /// <summary>Vorlage im Auftragsordner (06_Zeichnungen, dann bis zwei Ebenen tief), sonst zentral; null = ohne Vorlage.</summary>
    public static string? FindTemplate(string? orderFolder)
    {
        if (orderFolder is not null && Directory.Exists(orderFolder))
        {
            var preferred = Path.Combine(orderFolder, "06_Zeichnungen", TemplateName);
            if (File.Exists(preferred)) return preferred;
            var any = SafeFiles(orderFolder, "St*ckliste*Vorlage*.xlsx", 2).FirstOrDefault();
            if (any is not null) return any;
        }
        var central = Path.Combine(PdmPaths.DataDirectory, "Vorlagen", TemplateName);
        return File.Exists(central) ? central : null;
    }

    /// <summary>Schreibt die Stueckliste nach <paramref name="target"/> (neue Datei).</summary>
    public static void Write(BomInfo bom, BomHead head, string? template, string target)
    {
        using var wb = template is null ? DefaultWorkbook(bom) : new XLWorkbook(template);
        var ws = wb.Worksheets.FirstOrDefault(w => w.Name.StartsWith("St", StringComparison.OrdinalIgnoreCase) && w.Name.Contains("liste", StringComparison.OrdinalIgnoreCase))
                 ?? wb.Worksheet(1);
        Fill(ws, bom, head);
        wb.SaveAs(target);
    }

    /// <summary>Fuellt ein Blatt mit Kopf und Zeilen (Kopf ueber Beschriftungen, Spalten ueber die Ueberschriftenzeile).</summary>
    public static void Fill(IXLWorksheet ws, BomInfo bom, BomHead head)
    {
        var headerRow = Enumerable.Range(1, 40).FirstOrDefault(r => Enumerable.Range(1, 30).Any(c => Key(ws.Cell(r, c).GetString()) is "pos" or "position"));
        if (headerRow == 0) throw new InvalidOperationException("In der Vorlage fehlt die Überschriftenzeile mit „Pos.“.");

        // Kopf: Wert in die Zelle rechts neben der Beschriftung (nur oberhalb der Tabelle)
        var values = new Dictionary<string, object?>
        {
            ["auftragnr"] = head.OrderNumber, ["auftrag"] = head.OrderNumber, ["projektnr"] = head.OrderNumber, ["projekt"] = head.OrderNumber,
            ["kunde"] = head.Customer,
            ["bezeichnung"] = head.ProjectName, ["anlage"] = head.ProjectName, ["projektbezeichnung"] = head.ProjectName,
            ["dokument"] = $"{bom.Assembly.Number}  {bom.Assembly.FileName}",
            ["version"] = $"Version {bom.Version}" + (bom.Assembly.Revision is { Length: > 0 } rev && rev != "-" ? $" · Index {rev}" : ""),
            ["datum"] = head.Date.Date,
            ["erstellt"] = head.CreatedBy,
            ["art"] = bom.Mode == BomMode.Structured ? "strukturiert (wie im CAD)" : "Teileliste (alle Ebenen)",
        };
        for (var r = 1; r < headerRow; r++)
        {
            foreach (var cell in ws.Row(r).CellsUsed().ToList())
            {
                var label = cell.GetString();
                if (!label.TrimEnd().EndsWith(':')) continue;
                if (!values.TryGetValue(Key(label), out var value) || value is null) continue;
                var target = cell.CellRight();
                if (value is DateTime d)
                {
                    target.Value = d;
                    target.Style.DateFormat.Format = "dd.MM.yyyy";
                }
                else target.Value = value.ToString();
            }
        }

        // Spalten ueber die Ueberschriften
        var columns = new Dictionary<int, Func<BomRow, XLCellValue>>();
        var lastHeaderColumn = ws.Row(headerRow).LastCellUsed()?.Address.ColumnNumber ?? 0;
        for (var c = 1; c <= lastHeaderColumn; c++)
        {
            if (Column(Key(ws.Cell(headerRow, c).GetString())) is { } get) columns[c] = get;
        }
        var nameColumn = columns.Keys.FirstOrDefault(c => Key(ws.Cell(headerRow, c).GetString()) is "benennung" or "bezeichnung");
        var posColumn = columns.Keys.FirstOrDefault(c => Key(ws.Cell(headerRow, c).GetString()) is "pos" or "position");
        var levelColumn = columns.Keys.FirstOrDefault(c => Key(ws.Cell(headerRow, c).GetString()) == "ebene");

        // alte Inhalte unter der Ueberschrift leeren (nur die belegten Spalten), dann schreiben
        var lastRow = Math.Max(ws.LastRowUsed()?.RowNumber() ?? headerRow, headerRow + bom.Rows.Count);
        for (var r = headerRow + 1; r <= lastRow; r++)
            foreach (var c in columns.Keys) ws.Cell(r, c).Clear(XLClearOptions.Contents);

        var row = headerRow + 1;
        foreach (var b in bom.Rows)
        {
            foreach (var (c, get) in columns) ws.Cell(row, c).Value = get(b);
            if (posColumn > 0) ws.Cell(row, posColumn).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
            if (levelColumn > 0) ws.Cell(row, levelColumn).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            if (b.Level > 0 && nameColumn > 0) ws.Cell(row, nameColumn).Style.Alignment.Indent = b.Level;
            if (b.Kind == ArticleKind.Assembly && bom.Mode == BomMode.Structured)
                foreach (var c in columns.Keys) ws.Cell(row, c).Style.Font.Bold = true;
            row++;
        }
    }

    /// <summary>Spalte zu einer Ueberschrift (normalisiert), null = nicht befuellen.</summary>
    private static Func<BomRow, XLCellValue>? Column(string key) => key switch
    {
        "ebene" => b => b.Level + 1,
        "pos" or "position" or "posnr" => b => Number(b.Position),
        "menge" or "anzahl" or "stk" or "stueck" or "stück" => b => (double)b.Quantity,
        "gesamt" or "gesamtmenge" or "laenge" or "länge" => b => b.TotalQuantity ?? "",
        "benennung" or "bezeichnung" => b => b.Name,
        "sachnummer" or "sachnr" or "teilenummer" or "zeichnungsnr" => b => b.PartNumber ?? "",
        "werkstoff" or "material" => b => b.Material ?? "",
        "normbezeichnung" or "norm" => b => b.StandardDesignation ?? "",
        "artikel" or "artikelnr" => b => b.ArticleNumber ?? "",
        "teiletyp" or "typ" => b => b.Kind is { } k ? KindText(k) : "",
        "dokument" => b => b.DocumentNumber ?? "",
        "index" => b => b.Revision ?? "",
        _ => null,
    };

    /// <summary>Position als Zahl, wenn sie eine ist (Excel sortiert dann richtig), sonst als Text.</summary>
    private static XLCellValue Number(string position) =>
        int.TryParse(position, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : position;

    public static string KindText(ArticleKind k) => k switch
    {
        ArticleKind.Product => "Produkt",
        ArticleKind.Assembly => "Baugruppe",
        ArticleKind.Part => "Teil",
        ArticleKind.StandardPart => "Normteil",
        ArticleKind.Purchased => "Kaufteil",
        _ => "Sonstiges",
    };

    /// <summary>"Auftrag Nr.:" -> "auftragnr", "Pos." -> "pos" (klein, ohne Leer- und Satzzeichen).</summary>
    public static string Key(string text) =>
        new string(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Ohne Vorlage: Kopf wie die Zeichnungsliste (Titel, Auftrag, Kunde, Bezeichnung ...), darunter die Tabelle.</summary>
    private static XLWorkbook DefaultWorkbook(BomInfo bom)
    {
        var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Stückliste");
        ws.Cell("A1").Value = bom.Mode == BomMode.Structured ? "Stückliste" : "Teileliste";
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 16;
        // Beschriftung links, Wert direkt rechts daneben (laeuft in leere Nachbarzellen weiter)
        string[] labels = ["A2:Auftrag Nr.:", "A3:Bezeichnung:", "A4:Erstellt:", "C4:Datum:", "E2:Kunde:", "E3:Dokument:", "E4:Version:", "H2:Art:"];
        foreach (var l in labels)
        {
            var i = l.IndexOf(':');
            ws.Cell(l[..i]).Value = l[(i + 1)..];
            ws.Cell(l[..i]).Style.Font.Bold = true;
            ws.Cell(l[..i]).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        }
        const int header = 6;
        for (var i = 0; i < DefaultColumns.Length; i++)
        {
            var cell = ws.Cell(header, i + 1);
            cell.Value = DefaultColumns[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#DCE6F1");
            cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }
        double[] widths = [13, 8, 9, 12, 36, 16, 14, 26, 11, 12];
        for (var i = 0; i < widths.Length; i++) ws.Column(i + 1).Width = widths[i];
        ws.SheetView.FreezeRows(header);
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.SetRowsToRepeatAtTop(header, header);
        return wb;
    }

    private static IEnumerable<string> SafeFiles(string root, string pattern, int depth)
    {
        string[] files;
        try { files = Directory.GetFiles(root, pattern); } catch (Exception) { files = []; }
        foreach (var f in files) yield return f;
        if (depth <= 0) yield break;
        string[] dirs;
        try { dirs = Directory.GetDirectories(root); } catch (Exception) { yield break; }
        foreach (var d in dirs) foreach (var f in SafeFiles(d, pattern, depth - 1)) yield return f;
    }
}
