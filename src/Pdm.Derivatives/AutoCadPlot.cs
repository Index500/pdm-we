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
    public static string Script(string pdfPath, string plotStyle = ".", double unitsPerMm = 1.0)
    {
        var sb = new StringBuilder();
        sb.AppendLine("(command \"_.ZOOM\" \"_E\")");
        sb.AppendLine("(setq mn (getvar \"EXTMIN\") mx (getvar \"EXTMAX\") w (- (car mx) (car mn)) h (- (cadr mx) (cadr mn)))");
        sb.AppendLine("(setq k " + unitsPerMm.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) + " w (/ w k) h (/ h k))");
        sb.AppendLine("(setq big (max w h) small (min w h) land (>= w h))");
        sb.AppendLine("(setq paper (cond " +
                      "((and (<= big 298) (<= small 211)) \"ISO full bleed A4 (297.00 x 210.00 MM)\") " +
                      "((and (<= big 421) (<= small 298)) \"ISO full bleed A3 (420.00 x 297.00 MM)\") " +
                      "((and (<= big 595) (<= small 421)) \"ISO full bleed A2 (594.00 x 420.00 MM)\") " +
                      "((and (<= big 842) (<= small 595)) \"ISO full bleed A1 (841.00 x 594.00 MM)\") " +
                      "(T \"ISO full bleed A0 (841.00 x 1189.00 MM)\")))");   // A0 gibt es nur hochkant benannt; Lage ueber _L/_P
        var pdf = pdfPath.Replace("\\", "/");
        sb.AppendLine($"(command \"_.-PLOT\" \"_Y\" \"Model\" \"DWG To PDF.pc3\" paper \"_M\" (if land \"_L\" \"_P\") \"_N\" \"_E\" \"_F\" \"_C\" \"_Y\" \"{plotStyle}\" \"_Y\" \"_A\" \"{pdf}\" \"_N\" \"_Y\")");
        sb.AppendLine("(princ (strcat \"PDM-Papier: \" paper))");
        sb.AppendLine("_.QUIT _Y");
        return sb.ToString();
    }

    /// <summary>Wandelt eine DWG in eine PDF. Liefert das Protokoll der Kernkonsole (fuer Fehlermeldungen).</summary>
    public static string DwgToPdf(string accoreconsole, string dwgPath, string pdfPath, TimeSpan timeout, string plotStyle = ".", double unitsPerMm = 1.0)
    {
        if (File.Exists(pdfPath)) File.Delete(pdfPath);
        var script = Path.Combine(Path.GetDirectoryName(pdfPath)!, Path.GetFileNameWithoutExtension(pdfPath) + "_plot.scr");
        File.WriteAllText(script, Script(pdfPath, plotStyle, unitsPerMm), Encoding.Default);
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
        return log;
    }
}
