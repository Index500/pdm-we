using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Pdm.Derivatives;

/// <summary>
/// DWG -> PDF ohne Fenster mit der AutoCAD-Kernkonsole (accoreconsole.exe, Spike S1): HiCAD hat keinen 2D-PDF-Export in
/// der API. Ein Skript waehlt das Papier nach der Zeichnungsgroesse (ISO A4 bis A0, quer oder hoch) und plottet auf
/// "DWG To PDF.pc3". Schluesselwoerter mit "_" sind sprachneutral (deutsches AutoCAD).
/// </summary>
public static class AutoCadPlot
{
    /// <summary>accoreconsole.exe: PDM_ACCORECONSOLE, sonst das neueste AutoCAD, sonst DWG TrueView; null = keins.</summary>
    public static string? Find()
    {
        var env = Environment.GetEnvironmentVariable("PDM_ACCORECONSOLE");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        var autodesk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk");
        if (!Directory.Exists(autodesk)) return null;
        string? Newest(string pattern) => Directory.GetDirectories(autodesk, pattern)
            .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
            .Select(d => Path.Combine(d, "accoreconsole.exe")).FirstOrDefault(File.Exists);
        return Newest("AutoCAD 20*") ?? Newest("DWG TrueView 20*");
    }

    /// <summary>Plotskript (AutoLISP + -PLOT). <paramref name="plotStyle"/>: "." = Farben wie gezeichnet, z. B. "monochrome.ctb".</summary>
    /// <paramref name="unitsPerMm"/>: Zeichnungseinheiten je mm Papier (HiCAD exportiert ein A3-Blatt im Maßstab 1:2 mit 840 x 594).
    /// <paramref name="logo"/>: Logo fuer den Plankopf; das Skript meldet dann nur, ob der Plankopf da ist ("PDM-Plankopf: ja"),
    /// gesetzt wird das Logo danach in die PDF (<see cref="PdfStamp.Logo"/>).
    public static string Script(string pdfPath, string plotStyle = ".", double unitsPerMm = 1.0, PlotLogo? logo = null)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("(command \"_.ZOOM\" \"_E\")");
        sb.AppendLine("(setq mn (getvar \"EXTMIN\") mx (getvar \"EXTMAX\") w (- (car mx) (car mn)) h (- (cadr mx) (cadr mn)))");
        sb.AppendLine("(setq k " + unitsPerMm.ToString("0.######", inv) + ")");
        sb.AppendLine("(setq w (/ w k) h (/ h k))");
        if (logo is not null) sb.Append(TitleBlockLisp(logo.Marker));
        if (plotStyle == ".") sb.Append(YellowToBlackLisp);
        sb.AppendLine("(setq big (max w h) small (min w h) land (>= w h))");
        sb.AppendLine("(setq paper (cond " +
                      "((and (<= big 298) (<= small 211)) \"ISO full bleed A4 (297.00 x 210.00 MM)\") " +
                      "((and (<= big 421) (<= small 298)) \"ISO full bleed A3 (420.00 x 297.00 MM)\") " +
                      "((and (<= big 595) (<= small 421)) \"ISO full bleed A2 (594.00 x 420.00 MM)\") " +
                      "((and (<= big 842) (<= small 595)) \"ISO full bleed A1 (841.00 x 594.00 MM)\") " +
                      "(T \"ISO full bleed A0 (841.00 x 1189.00 MM)\")))");   // A0 gibt es nur hochkant benannt; Lage ueber _L/_P
        var pdf = pdfPath.Replace("\\", "/");
        sb.AppendLine($"(command \"_.-PLOT\" \"_Y\" \"Model\" \"DWG To PDF.pc3\" paper \"_M\" (if land \"_L\" \"_P\") \"_N\" \"_W\" (list (car mn) (cadr mn)) (list (car mx) (cadr mx)) \"_F\" \"_C\" \"_Y\" \"{plotStyle}\" \"_Y\" \"_A\" \"{pdf}\" \"_N\" \"_Y\")");
        sb.AppendLine("(princ (strcat \"PDM-Papier: \" paper))");
        sb.AppendLine("(princ (strcat \"\nPDM-Blatt: \" (rtos w 2 3) \" x \" (rtos h 2 3)))");
        sb.AppendLine("_.QUIT _Y");
        return sb.ToString();
    }

    /// <summary>
    /// Farbige PDF: Gelb (AutoCAD-Farbe 2, in HiCAD Text und Masse auf schwarzem Grund) wird wie im HiCAD-Druck schwarz
    /// (Farbe 7) - auf weissem Papier waere Gelb kaum lesbar. Ebenen und Elemente (Modellbereich und Bloecke), nur in der
    /// Arbeitskopie der DWG. Ausgabe "PDM-Gelb: n".
    /// </summary>
    public const string YellowToBlackLisp =
        "(setq pdm-n 0)\n"
        + "(defun pdm-ent7 (e / d) (setq d (entget e)) (if (= (cdr (assoc 62 d)) 2) (progn (entmod (subst '(62 . 7) (assoc 62 d) d)) (setq pdm-n (1+ pdm-n)))))\n"
        + "(setq pdm-b (tblnext \"LAYER\" T))\n"
        + "(while pdm-b (if (= (abs (cdr (assoc 62 pdm-b))) 2) (progn (setq pdm-d (entget (tblobjname \"LAYER\" (cdr (assoc 2 pdm-b)))))\n"
        + "  (entmod (subst (cons 62 (if (minusp (cdr (assoc 62 pdm-d))) -7 7)) (assoc 62 pdm-d) pdm-d)) (setq pdm-n (1+ pdm-n)))) (setq pdm-b (tblnext \"LAYER\")))\n"
        + "(setq pdm-b (tblnext \"BLOCK\" T))\n"
        + "(while pdm-b (setq pdm-e (cdr (assoc -2 pdm-b))) (while pdm-e (pdm-ent7 pdm-e) (setq pdm-e (entnext pdm-e))) (setq pdm-b (tblnext \"BLOCK\")))\n"
        + "(if (setq pdm-s (ssget \"_X\" '((62 . 2)))) (progn (setq pdm-i 0) (repeat (sslength pdm-s) (pdm-ent7 (ssname pdm-s pdm-i)) (setq pdm-i (1+ pdm-i)))))\n"
        + "(princ (strcat \"\\nPDM-Gelb: \" (itoa pdm-n)))\n";

    /// <summary>
    /// Steht der Plankopf-Text (<paramref name="marker"/>) in der Zeichnung - im Modellbereich oder in einer
    /// Blockdefinition (HiCAD exportiert Blatt und Plankopf als Bloecke)? Ausgabe "PDM-Plankopf: ja|nein".
    /// </summary>
    public static string TitleBlockLisp(string marker) =>
        "(defun pdm-text-p (m / b e d f)\n"
        + "  (setq f (ssget \"_X\" (list '(0 . \"TEXT,MTEXT\") (cons 1 m))) b (tblnext \"BLOCK\" T))\n"
        + "  (while (and b (not f)) (setq e (cdr (assoc -2 b)))\n"
        + "    (while (and e (not f)) (setq d (entget e))\n"
        + "      (if (and (member (cdr (assoc 0 d)) '(\"TEXT\" \"MTEXT\")) (wcmatch (cdr (assoc 1 d)) m)) (setq f T))\n"
        + "      (setq e (entnext e)))\n"
        + "    (setq b (tblnext \"BLOCK\")))\n"
        + "  f)\n"
        + $"(princ (if (pdm-text-p \"*{marker.Replace("\"", "")}*\") \"\nPDM-Plankopf: ja\" \"\nPDM-Plankopf: nein\"))\n";

    /// <summary>"PDM-Blatt: 1189 x 841" aus dem Protokoll (Blatt in mm Papier), sonst null.</summary>
    public static (double Width, double Height)? SheetSize(string log)
    {
        var m = System.Text.RegularExpressions.Regex.Match(log, @"PDM-Blatt: ([0-9.]+) x ([0-9.]+)");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, inv, out var w)
                         && double.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, inv, out var h) && w > 0 && h > 0
            ? (w, h)
            : null;
    }

    /// <summary>
    /// Wandelt eine DWG in eine PDF. Liefert das Protokoll der Kernkonsole (fuer Fehlermeldungen). Mit <paramref name="logo"/>
    /// kommt das Logo in den W+E-Plankopf (nur wenn er in der Zeichnung steht; Zeile "PDM-Logo: gesetzt" im Protokoll).
    /// </summary>
    public static string DwgToPdf(string accoreconsole, string dwgPath, string pdfPath, TimeSpan timeout, string plotStyle = ".", double unitsPerMm = 1.0,
        PlotLogo? logo = null)
    {
        if (File.Exists(pdfPath)) File.Delete(pdfPath);
        var script = Path.Combine(Path.GetDirectoryName(pdfPath)!, Path.GetFileNameWithoutExtension(pdfPath) + "_plot.scr");
        File.WriteAllText(script, Script(pdfPath, plotStyle, unitsPerMm, logo), Encoding.Default);
        var start = new ProcessStartInfo(accoreconsole, $"/i \"{dwgPath}\" /s \"{script}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(pdfPath)!,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("AutoCAD-Kernkonsole startet nicht.");
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data.Replace("\0", "")); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data.Replace("\0", "")); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit((int)timeout.TotalMilliseconds))
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
            throw new TimeoutException($"AutoCAD-Kernkonsole: {Path.GetFileName(dwgPath)} nach {timeout.TotalMinutes:0} min abgebrochen.");
        }
        process.WaitForExit();
        var log = output.ToString();
        if (!File.Exists(pdfPath) || new FileInfo(pdfPath).Length == 0)
        {
            throw new InvalidOperationException($"Keine PDF aus {Path.GetFileName(dwgPath)} entstanden. Ende des Protokolls: " +
                                                (log.Length > 600 ? log.Substring(log.Length - 600) : log));
        }
        try { File.Delete(script); } catch (IOException) { }
        if (logo is not null && log.Contains("PDM-Plankopf: ja") && SheetSize(log) is { } sheet && File.Exists(logo.File))
        {
            PdfStamp.Logo(pdfPath, logo, sheet.Width, sheet.Height);
            log += Environment.NewLine + "PDM-Logo: gesetzt";
        }
        return log;
    }
}

/// <summary>
/// Logo im Plankopf fuer PDFs aus HiCAD (Probelauf 14.11.2026: HiCAD laesst das Bitmap-Logo beim DWG-Export weg; es wird
/// nach dem Plotten mit PdfSharp in die PDF gesetzt - ein AutoCAD-Bild plottete in der HiCAD-Sitzung einen Rahmen mit).
/// <see cref="Right"/>: linke Bildkante in mm vor dem rechten Blattrand, <see cref="Bottom"/>: Unterkante in mm ueber dem
/// unteren Blattrand, <see cref="Width"/>: Bildbreite in mm, jeweils auf dem Blatt (Blatt-mm, ohne Massstab). Gesetzt wird es nur, wenn <see cref="Marker"/> als
/// Text in der Zeichnung steht. Standard = W+E-Plankopf, vermessen an der HiCAD-PDF "BV Taxi Nagel_Blatt_2_rev.3.pdf".
/// </summary>
public sealed record PlotLogo(string File, double Right = 125.43, double Bottom = 22.11, double Width = 36.88, string Marker = "Planinhalt/Bauabschnitt");
