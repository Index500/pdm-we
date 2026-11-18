using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ISD.CAD.Contexts;
using ISD.CAD.Data;
using ISD.CAD.IO;
using Pdm.Client;
using Pdm.Contracts;
using Pdm.Derivatives;

namespace Pdm.HiCad;

/// <summary>
/// Ableitungen aus HiCAD-Szenen (E7): HiCAD hat keinen Hintergrundbetrieb und laesst nur eine Instanz zu, also erzeugt das
/// Plugin sie in der laufenden HiCAD-Sitzung. Je Auftrag: Dateien "wie gespeichert" aus dem Tresor holen, die Szene
/// schreibgeschuetzt in einem eigenen Szenen-Slot laden, exportieren (DWG/DXF je Blatt, STEP), den Slot schliessen und zur
/// Szene des Anwenders zurueck. PDF: DWG je Blatt -> AutoCAD-Kernkonsole -> zusammenfuehren -> Stempel (wie beim Worker).
/// E7c: auf Knopfdruck oder automatisch im Leerlauf (PdmPanel). Waehrend des Exports sind HiCAD-Meldungsfenster aus
/// (sonst wartet die Skalierungs-Warnung je Blatt auf eine Antwort), und ein Waechter schickt Esc, wenn HiCAD ohne
/// Eingabe haengt (beobachtet, wenn keine Szene offen ist; siehe UserIdle.EscapeWhenStuck).
/// </summary>
internal sealed class HiCadJobRunner(UnconstrainedContext context, PdmClient client)
{
    /// <summary>Preview (Version 0.48.0): Vorschaubild fuer Szenen nachholen, die vor 0.26.0 ohne Bild eingecheckt wurden.</summary>
    public static readonly DerivativeFormat[] Formats = { DerivativeFormat.Pdf, DerivativeFormat.Dwg, DerivativeFormat.Step, DerivativeFormat.Dxf, DerivativeFormat.Preview };

    public static readonly TimeSpan PlotTimeout = TimeSpan.FromMinutes(5);

    private static string WorkRoot => Path.Combine(PluginLog.Dir, "auftraege");

    public string WorkerName { get; } = "HiCAD-" + Environment.MachineName;

    /// <summary>Wartende Auftraege fuer HiCAD-Szenen (nach Dateiendung, die Auftragsliste kennt das CAD-System nicht).</summary>
    public async Task<int> CountWaitingAsync()
    {
        var jobs = await client.GetJobsAsync(openOnly: true);
        return jobs.Count(j => j.Status == JobStatus.Queued && j.FileName.EndsWith(".sza", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Alle wartenden HiCAD-Auftraege abarbeiten; liefert je Auftrag eine Zeile fuer die Anzeige.</summary>
    public async Task<List<string>> RunAllAsync(Action<string> progress, Func<bool>? keepGoing = null)
    {
        var done = new List<string>();
        while ((keepGoing?.Invoke() ?? true) && await client.ClaimJobAsync(WorkerName, Formats, cadSystems: new[] { CadSystem.HiCad }) is { } work)
        {
            progress($"{work.DocumentNumber} {work.FileName}: {work.Format} ...");
            done.Add(await RunOneAsync(work, progress));
        }
        return done;
    }

    private async Task<string> RunOneAsync(JobWork work, Action<string> progress)
    {
        PluginLog.Info($"Auftrag {work.JobId}: {work.DocumentNumber} {work.FileName} V{work.Version} -> {work.Format} ({work.TargetFileName})");
        var folder = Path.Combine(WorkRoot, work.JobId.ToString("N"));
        var ok = false;
        try
        {
            var notes = new List<string>();
            var root = await DownloadAsync(work, folder);
            var output = Path.Combine(folder, "ergebnis", work.TargetFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);

            var files = ExportInOwnSlot(root, work.Format, output, notes);
            if (work.Format == DerivativeFormat.Pdf)
            {
                files = new List<string> { await PlotPdfAsync(files, output, work, notes, progress) };
            }
            if (work.Format == DerivativeFormat.Dwg) files = await AddLogoToDwgsAsync(files, notes, progress);
            if (work.Format == DerivativeFormat.Preview) return await CompletePreviewAsync(work, files, notes);
            var result = files.Count > 1 ? DerivativeFiles.Zip(files, output, work.Format) : files[0];
            if (files.Count > 1)
                notes.Insert(0, work.Format == DerivativeFormat.Dxf
                    ? $"{files.Count} Abwicklungen (je Position eine DXF)"
                    : $"{files.Count(f => !f.EndsWith(AutoCadPlot.DwgLogoFileName, StringComparison.OrdinalIgnoreCase))} Blätter: {string.Join(", ", files.Select(Path.GetFileName).Where(n => n != AutoCadPlot.DwgLogoFileName))}");
            var hash = FileHash.Sha256(result);
            var size = new FileInfo(result).Length;
            if ((await client.GetMissingBlobsAsync(new[] { hash })).Count > 0) await client.UploadBlobAsync(hash, result);
            // 0.51.0: bei mehreren Blaettern zusaetzlich je Blatt eine PDF (im PDM als ZIP, im Auftragsordner einzeln)
            var extras = new List<JobExtra>();
            if (work.Format == DerivativeFormat.Pdf && DerivativeFiles.SplitPdf(result) is { Count: > 0 } sheetPdfs)
            {
                var zip = DerivativeFiles.ZipSheets(result, sheetPdfs);
                var zipHash = FileHash.Sha256(zip);
                if ((await client.GetMissingBlobsAsync(new[] { zipHash })).Count > 0) await client.UploadBlobAsync(zipHash, zip);
                extras.Add(new JobExtra(DerivativeFormat.PdfSheets, zipHash, new FileInfo(zip).Length, Path.GetFileName(zip)));
                files.AddRange(sheetPdfs);
                notes.Add($"PDF je Blatt: {sheetPdfs.Count} Dateien");
            }
            // 0.55.0: leichte 3D-Ansicht (STL) neben dem STEP - nur im PDM, nicht im Auftragsordner
            if (work.Format == DerivativeFormat.Step && File.Exists(MeshPath(result)))
            {
                var mesh = MeshPath(result);
                var meshHash = FileHash.Sha256(mesh);
                if ((await client.GetMissingBlobsAsync(new[] { meshHash })).Count > 0) await client.UploadBlobAsync(meshHash, mesh);
                var meshSize = new FileInfo(mesh).Length;
                extras.Add(new JobExtra(DerivativeFormat.Mesh, meshHash, meshSize, Path.GetFileName(mesh)));
                notes.Add($"3D-Ansicht: {Path.GetFileName(mesh)} ({meshSize / 1024 / 1024.0:0.0} MB)");
            }
            var copy = work.Released && ClientSettings.CopyToOrderFolder() && work.CopyToOrderFolder;
            if (copy) notes.Add(DerivativeFiles.OrderFolderNote(work, ClientSettings.WorkspaceRoots()));
            await client.CompleteJobAsync(work.JobId, new JobResult(hash, size, Path.GetFileName(result), "HiCAD " + HiCadVersion(),
                notes.Count == 0 ? null : string.Join(Environment.NewLine, notes), Extras: extras.Count == 0 ? null : extras));
            foreach (var n in notes) PluginLog.Info("  " + n);
            // erst nach dem Abschluss in den Auftragsordner (ein gescheiterter Abschluss hinterlaesst dort nichts)
            if (copy)
            {
                try
                {
                    foreach (var n in DerivativeFiles.CopyToOrderFolder(work, files, ClientSettings.WorkspaceRoots())) PluginLog.Info("  " + n);
                }
                catch (Exception ex)
                {
                    PluginLog.Error("Kopie in den Auftragsordner", ex);
                    ok = true;
                    return $"✓ {work.DocumentNumber} {work.Format}: {Path.GetFileName(result)} – Kopie in den Auftragsordner fehlgeschlagen: {ex.Message}";
                }
            }
            PluginLog.Info($"  fertig: {Path.GetFileName(result)} ({size / 1024.0:0} KB)");
            ok = true;
            return $"✓ {work.DocumentNumber} {work.Format}: {Path.GetFileName(result)}";
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Auftrag {work.JobId}", ex);
            try { await client.FailJobAsync(work.JobId, new JobFailure(ex.Message, Retry: false)); }
            catch (Exception report) { PluginLog.Error("Fehler melden", report); }
            return $"✗ {work.DocumentNumber} {work.Format}: {ex.Message}";
        }
        finally
        {
            // bei Fehlern bleibt der Arbeitsordner zur Auswertung stehen (wird beim naechsten Lauf desselben Auftrags ersetzt)
            if (ok) DerivativeFiles.TryDelete(folder);
        }
    }

    /// <summary>
    /// Vorschau-Auftrag abschliessen: erstes Bild = Szene (wie beim Einchecken), weitere = je Blatt ("_Blatt3.png" -> Blatt 3).
    /// Kein Auftragsordner, keine Ableitung - der Server haengt die Bilder an Version und Blaetter.
    /// </summary>
    private async Task<string> CompletePreviewAsync(JobWork work, List<string> files, List<string> notes)
    {
        var sheets = new List<SheetPreview>();
        foreach (var file in files)
        {
            var hash = FileHash.Sha256(file);
            if ((await client.GetMissingBlobsAsync(new[] { hash })).Count > 0) await client.UploadBlobAsync(hash, file);
            var name = Path.GetFileNameWithoutExtension(file);
            var at = name.LastIndexOf("_Blatt", StringComparison.Ordinal);
            if (file != files[0] && at >= 0 && int.TryParse(name.Substring(at + 6), out var index)) sheets.Add(new SheetPreview(index, hash));
        }
        var main = files[0];
        await client.CompleteJobAsync(work.JobId, new JobResult(FileHash.Sha256(main), new FileInfo(main).Length, Path.GetFileName(main),
            "HiCAD " + HiCadVersion(), notes.Count == 0 ? null : string.Join(Environment.NewLine, notes), sheets.Count == 0 ? null : sheets));
        foreach (var n in notes) PluginLog.Info("  " + n);
        PluginLog.Info($"  fertig: Vorschau{(sheets.Count > 0 ? $" und {sheets.Count} Blattbilder" : "")}");
        DerivativeFiles.TryDelete(Path.Combine(WorkRoot, work.JobId.ToString("N")));
        return $"✓ {work.DocumentNumber} Vorschau" + (sheets.Count > 0 ? $" ({sheets.Count} Blätter)" : "");
    }

    /// <summary>Datei der leichten 3D-Ansicht neben dem STEP (0.55.0): "Name_3D.stl".</summary>
    private static string MeshPath(string stepFile) => Path.Combine(Path.GetDirectoryName(stepFile)!, Path.GetFileNameWithoutExtension(stepFile) + "_3D.stl");

    /// <summary>Dateien in den Arbeitsordner laden (gleiche Ordnerstruktur wie im Tresor); liefert die Szene.</summary>
    private async Task<string> DownloadAsync(JobWork work, string folder)
    {
        DerivativeFiles.TryDelete(folder);
        string? root = null;
        foreach (var f in work.Files)
        {
            var path = Path.Combine(folder, "dateien", f.FolderPath.Replace('/', Path.DirectorySeparatorChar), f.FileName);
            await client.DownloadBlobAsync(f.BlobHash, path);
            if (!string.Equals(FileHash.Sha256(path), f.BlobHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Download von {f.FileName} ist beschädigt.");
            if (f.IsRoot) root = path;
        }
        return root ?? throw new InvalidOperationException("Auftrag ohne Szene.");
    }

    /// <summary>
    /// Szene in einem eigenen Slot schreibgeschuetzt laden, exportieren, Slot schliessen, zurueck zur Szene des Anwenders.
    /// PDF: hier nur die DWGs je Blatt (geplottet wird danach ausserhalb von HiCAD).
    /// </summary>
    private List<string> ExportInOwnSlot(string sceneFile, DerivativeFormat format, string output, List<string> notes)
    {
        var previous = SceneAccess.ActiveScene(context);
        Scene? scene = null;
        using var watch = UserIdle.EscapeWhenStuck(PluginLog.Info);
        // Meldungsfenster (z. B. "Ansichten gegenüber dem Hauptmaßstab skaliert") aus, sonst wartet die Automatik auf eine Antwort
        var messagesOff = false;
        try { context.Configuration.DeactivateMessages(); messagesOff = true; } catch (Exception ex) { PluginLog.Error("Meldungen aus", ex); }
        try
        {
            PluginLog.Info($"  Szene laden (vorher aktiv: {previous?.Name ?? "keine"}) ...");
            context.NewSceneSlot("PDM-Ableitung");
            scene = context.Load(sceneFile, true);
            PluginLog.Info("  Szene geladen, exportiere " + format);
            if (format == DerivativeFormat.Preview)
            {
                // dasselbe Bild wie beim Einchecken: SnapShot der Ansicht, mit der die Szene gespeichert wurde
                var png = SceneAccess.Preview() ?? throw new InvalidOperationException("HiCAD hat kein Vorschaubild geliefert.");
                File.WriteAllBytes(output, png);
                var images = new List<string> { output };
                // 0.50.0: bei mehreren Blaettern ein Bild je Blatt (nur hier im eigenen Slot - die Szene des Anwenders bleibt unberuehrt)
                var sceneSheets = SceneAccess.Sheets(scene);
                if (sceneSheets.Count > 1)
                {
                    var active = SceneAccess.ActiveSheet(scene);
                    foreach (var sheet in sceneSheets)
                    {
                        try
                        {
                            sheet.Sheet.Activate();
                            if (SceneAccess.Preview() is not { } sheetPng) { notes.Add($"Blatt {sheet.Name}: kein Bild."); continue; }
                            var file = Path.Combine(Path.GetDirectoryName(output)!, $"{Path.GetFileNameWithoutExtension(output)}_Blatt{sheet.Index}.png");
                            File.WriteAllBytes(file, sheetPng);
                            images.Add(file);
                        }
                        catch (Exception ex)
                        {
                            PluginLog.Error("Blattbild " + sheet.Name, ex);
                            notes.Add($"Blatt {sheet.Name}: {ex.Message}");
                        }
                    }
                    try { active?.Activate(); } catch (Exception) { /* Slot wird ohnehin geschlossen */ }
                    notes.Insert(0, $"{images.Count - 1} Blattbilder");
                }
                return images;
            }
            if (format == DerivativeFormat.Step)
            {
                FileIO.Save(output, new StepExportSettings());
                // 0.55.0: leichte 3D-Ansicht als STL daneben (BV TAXI NAGEL: STEP 586 MB, STL 67 MB); scheitert sie, bleibt das STEP gueltig
                try
                {
                    FileIO.Save(MeshPath(output), new STLExportSettings { FileMode = STLExportSettings.ExportFileMode.SingleFile });
                    if (File.Exists(MeshPath(output))) PluginLog.Info($"  3D-Ansicht: {new FileInfo(MeshPath(output)).Length / 1024 / 1024} MB STL");
                }
                catch (Exception ex) { PluginLog.Error("3D-Ansicht (STL)", ex); }
                return Exists(new List<string> { output });
            }
            if (format == DerivativeFormat.Dxf) return ExportFlatPatterns(output, notes);
            var files = new List<string>();
            var dir = Path.GetDirectoryName(output)!;
            var baseName = Path.GetFileNameWithoutExtension(output);
            var sheets = SceneAccess.Sheets(scene);
            foreach (var sheet in sheets)
            {
                // DWG je Blatt; fuer die PDF in einen Unterordner (nur Zwischenstand)
                var name = sheets.Count == 1 ? baseName : $"{baseName}_Blatt{Safe(sheet.Name)}";
                var target = format == DerivativeFormat.Pdf
                    ? Path.Combine(dir, "dwg", $"{sheet.Index:00}_{Safe(sheet.Name)}.dwg")
                    : Path.Combine(dir, name + ".dwg");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var scale = SheetScale(scene, sheet);
                FileIO.Save(target, new DXFDWGSettings { DrawingSheet = sheet.Sheet });
                if (!File.Exists(target)) { notes.Add($"Blatt {sheet.Name}: keine DWG entstanden (leer?)."); continue; }
                files.Add(target);
                _scales[target] = scale;      // PDF: Papier; DWG: Lage des Logos
                PluginLog.Info($"  Blatt {sheet.Name}: {Path.GetFileName(target)} ({new FileInfo(target).Length / 1024} KB, Maßstab {scale})");
            }
            return Exists(files);
        }
        finally
        {
            try { scene?.Close(); } catch (Exception ex) { PluginLog.Error("Szene schließen", ex); }
            try { previous?.Activate(); } catch (Exception ex) { PluginLog.Error("Szene aktivieren", ex); }
            if (messagesOff)
            {
                try { context.Configuration.ActivateMessages(); } catch (Exception ex) { PluginLog.Error("Meldungen an", ex); }
            }
        }
    }

    /// <summary>
    /// DXF-Abwicklungen (E7f): alle Blechteile der Szene, je Position eine DXF (komplette Platine mit Biegelinien),
    /// benannt "Ziel_Pos1000.dxf". HiCAD schreibt in ein Verzeichnis und meldet je Blech Position, Stueckzahl, Werkstoff
    /// und Dicke - das kommt in den Hinweis des Auftrags.
    /// </summary>
    private static List<string> ExportFlatPatterns(string output, List<string> notes)
    {
        var dir = Path.Combine(Path.GetDirectoryName(output)!, "dxf-roh");
        Directory.CreateDirectory(dir);
        var settings = new DXFSheetDevelopment3DSettings(null, DXFSheetDevelopment3DSettings.ExportMode.Complete, false) { AllowInvalidItemNumbers = true };
        FileIO.Save(dir, settings);
        var baseName = Path.GetFileNameWithoutExtension(output);
        var files = new List<string>();
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sheets = new List<FlatPatternSheet>();
        foreach (var d in settings.ResultingSheetDescriptions ?? new List<DXFSheetDescription>())
        {
            var source = string.IsNullOrEmpty(d.Filename) ? null : Path.IsPathRooted(d.Filename) ? d.Filename : Path.Combine(dir, d.Filename);
            if (source is null || !File.Exists(source)) { notes.Add($"Blech Pos. {d.ItemNumber} „{d.Name}“: keine DXF entstanden."); continue; }
            source = Path.GetFullPath(source);
            reported.Add(source);
            sheets.Add(new FlatPatternSheet(source, d.ItemNumber, d.Name ?? "", d.NumberOfParts, d.Thickness, d.Length, d.Width, d.Material));
        }
        // je Position eine Datei (HiCAD schreibt je Blech-Instanz eine; Probelauf BV TAXI NAGEL: 115 Dateien, 41 Positionen)
        foreach (var c in FlatPatterns.Select(sheets))
        {
            var d = c.Sheet;
            var suffix = c.Suffix.Length > 0 ? c.Suffix : Safe(Path.GetFileNameWithoutExtension(d.Source));
            var target = Path.Combine(Path.GetDirectoryName(output)!, $"{baseName}_{suffix}.dxf");
            File.Copy(d.Source, target, overwrite: true);
            files.Add(target);
            var line = $"Pos. {(d.ItemNumber > 0 ? d.ItemNumber.ToString() : "–")}: {d.Name}, {d.Count} Stk., {d.Thickness:0.##} mm {d.Material}".TrimEnd()
                       + (c.Deviating ? " (abweichendes Maß)" : "");
            notes.Add(line);
            PluginLog.Info($"  DXF {Path.GetFileName(target)} – {line} ({d.Length:0} x {d.Width:0} mm)");
        }
        if (sheets.Count > files.Count) PluginLog.Info($"  {sheets.Count} Abwicklungen von HiCAD, {files.Count} nach Positionen behalten.");
        // Dateien, die HiCAD geschrieben, aber nicht gemeldet hat (sicherheitshalber mitnehmen)
        foreach (var extra in Directory.GetFiles(dir, "*.dxf").Where(f => !reported.Contains(Path.GetFullPath(f))))
        {
            var target = Path.Combine(Path.GetDirectoryName(output)!, $"{baseName}_{Safe(Path.GetFileNameWithoutExtension(extra))}.dxf");
            File.Copy(extra, target, overwrite: true);
            files.Add(target);
            PluginLog.Info("  DXF ohne Meldung: " + Path.GetFileName(extra));
        }
        if (files.Count == 0) throw new InvalidOperationException("Die Szene enthält keine Blechteile mit Abwicklung.");
        return files;
    }

    private readonly Dictionary<string, double> _scales = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Logo in die DWGs (HiCAD laesst das Bitmap-Logo beim DWG-Export weg): als Bild mit relativem Verweis, die PNG kommt
    /// mit in die Ableitung (ZIP im PDM, Kopie im Auftragsordner). Ohne Logo-Datei oder Kernkonsole bleibt alles wie bisher.
    /// </summary>
    private async Task<List<string>> AddLogoToDwgsAsync(List<string> dwgs, List<string> notes, Action<string> progress)
    {
        var logo = ClientSettings.PlotLogo();
        var acc = AutoCadPlot.Find();
        if (logo is null || acc is null || dwgs.Count == 0) return dwgs;
        var withLogo = 0;
        foreach (var dwg in dwgs)
        {
            progress($"Logo in {Path.GetFileName(dwg)} ...");
            var unitsPerMm = _scales.TryGetValue(dwg, out var k) ? k : 1.0;
            try
            {
                if (await Task.Run(() => AutoCadPlot.AddLogoToDwg(acc, dwg, logo, unitsPerMm, PlotTimeout))) withLogo++;
            }
            catch (Exception ex)
            {
                PluginLog.Error("Logo in " + Path.GetFileName(dwg), ex);
                notes.Add($"{Path.GetFileName(dwg)}: Logo nicht gesetzt ({ex.Message}).");
            }
        }
        if (withLogo == 0) return dwgs;
        var png = Path.Combine(Path.GetDirectoryName(dwgs[0])!, AutoCadPlot.DwgLogoFileName);
        notes.Add($"Logo in {withLogo} DWG(s), Bild {AutoCadPlot.DwgLogoFileName} liegt daneben.");
        return dwgs.Concat(new[] { png }).ToList();
    }

    /// <summary>DWG je Blatt -> PDF (Kernkonsole, ausserhalb des HiCAD-Threads), zusammenfuehren, stempeln.</summary>
    private async Task<string> PlotPdfAsync(List<string> dwgs, string output, JobWork work, List<string> notes, Action<string> progress)
    {
        var acc = AutoCadPlot.Find() ?? throw new InvalidOperationException(
            "Für PDF aus HiCAD wird die AutoCAD-Kernkonsole (accoreconsole.exe aus AutoCAD oder DWG TrueView) gebraucht – nicht gefunden.");
        // farbig je Projekt (ProjectSettings.ColorPdf): "." = Farben wie gezeichnet; PDM_PLOT_STYLE ueberschreibt beides
        var style = Environment.GetEnvironmentVariable("PDM_PLOT_STYLE") is { Length: > 0 } s ? s : work.Color ? "." : "monochrome.ctb";
        var logo = ClientSettings.PlotLogo();     // HiCAD exportiert das Bitmap-Logo nicht (Probelauf 14.11.2026)
        var pdfs = new List<string>();
        foreach (var dwg in dwgs)
        {
            progress($"{work.DocumentNumber}: PDF {pdfs.Count + 1}/{dwgs.Count} ...");
            var pdf = Path.ChangeExtension(dwg, ".pdf");
            var unitsPerMm = _scales.TryGetValue(dwg, out var k) ? k : 1.0;
            var log = await Task.Run(() => AutoCadPlot.DwgToPdf(acc, dwg, pdf, PlotTimeout, style, unitsPerMm, logo));
            var paper = log.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("PDM-Papier:", StringComparison.Ordinal));
            var logoState = log.Contains("PDM-Logo: gesetzt") ? ", Logo" : "";
            PluginLog.Info($"  {Path.GetFileName(dwg)} -> PDF ({paper?.Split('"')[0] ?? "Papier ?"}{logoState})");
            pdfs.Add(pdf);
        }
        var pages = DerivativeFiles.MergePdfs(pdfs, output);
        var footer = !work.PdfFooter ? null : PdfStamp.Footer(work.DocumentNumber, work.FileName, work.Released, work.Revision, work.Version, work.ReleasedAtUtc, work.ReleasedBy, DateTime.Now);
        PdfStamp.Apply(output, footer, draft: !work.Released);
        notes.Add($"PDF: {pages} Seite(n) über die AutoCAD-Kernkonsole ({Path.GetFileName(Path.GetDirectoryName(acc))}, {(style == "." ? "farbig" : style)}).");
        return output;
    }

    /// <summary>
    /// Zeichnungseinheiten je mm Papier fuer das Blatt (HiCAD exportiert das Blatt im Blattmassstab: A3 bei 1:2 = 840 x 594).
    /// Scene.Scale gilt fuer das aktive Blatt.
    /// </summary>
    private static double SheetScale(Scene scene, SceneSheet sheet)
    {
        try
        {
            sheet.Sheet.Activate();
            var s = scene.Scale;
            if (s <= 0 || double.IsNaN(s)) return 1.0;
            return s < 1 ? 1 / s : s;
        }
        catch (Exception ex)
        {
            PluginLog.Error("Blattmaßstab", ex);
            return 1.0;
        }
    }

    private static List<string> Exists(List<string> files)
    {
        var missing = files.Where(f => !File.Exists(f)).ToList();
        if (files.Count == 0 || missing.Count == files.Count) throw new InvalidOperationException("HiCAD hat keine Datei erzeugt.");
        return files.Where(File.Exists).ToList();
    }

    private static string Safe(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    private string HiCadVersion()
    {
        try { return context.Version.ToString(); } catch (Exception) { return "?"; }
    }
}
