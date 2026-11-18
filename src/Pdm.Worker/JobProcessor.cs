using System.Text.Json;
using Pdm.Client;
using Pdm.Client.Windows;
using Pdm.Contracts;
using Pdm.Derivatives;

namespace Pdm.Worker;

/// <summary>
/// Einstellungen des Workers: Serveradresse und Arbeitsbereiche aus der client.json (ProgramData), die das Setup schreibt.
/// <code>
/// { "Server": "http://localhost:5189/", "Workspaces": [ "C:\\Users\\...\\Aufträge\\2025" ], "CopyToOrderFolder": true }
/// </code>
/// </summary>
public sealed record WorkerSettings(Uri Server, IReadOnlyList<string> Workspaces, bool CopyToOrderFolder, string WorkRoot, string Name)
{
    public static WorkerSettings Load(string[] args)
    {
        string? Arg(string key) => args.FirstOrDefault(a => a.StartsWith($"--{key}=", StringComparison.OrdinalIgnoreCase))?[(key.Length + 3)..];
        string? server = null;
        var workspaces = new List<string>();
        var copy = true;
        if (File.Exists(PdmPaths.ClientConfigFile))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(PdmPaths.ClientConfigFile));
            if (doc.RootElement.TryGetProperty("Server", out var s)) server = s.GetString();
            if (doc.RootElement.TryGetProperty("Workspaces", out var w) && w.ValueKind == JsonValueKind.Array)
            {
                workspaces.AddRange(w.EnumerateArray().Select(e => e.GetString()).OfType<string>());
            }
            if (doc.RootElement.TryGetProperty("CopyToOrderFolder", out var c) && c.ValueKind is JsonValueKind.False) copy = false;
        }
        server = Arg("server") ?? Environment.GetEnvironmentVariable("PDM_SERVER") ?? server ?? "http://localhost:5189/";
        if (Arg("workspace") is { } ws) workspaces = [ws];
        var workRoot = Arg("workdir") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PDM W+E", "Worker");
        return new WorkerSettings(new Uri(server.EndsWith('/') ? server : server + "/"), workspaces, copy, workRoot, Environment.MachineName);
    }
}

/// <summary>
/// Ein Auftrag von Anfang bis Ende: Dateien "wie gespeichert" aus dem Tresor holen, Referenzen auf die Kopien umbiegen,
/// mit Inventor exportieren, PDF stempeln, hochladen, melden, bei Freigaben in den Auftragsordner kopieren.
/// </summary>
public sealed class JobProcessor(PdmClient client, WorkerSettings settings, InventorSession inventor, Action<string> log)
{
    public static readonly DerivativeFormat[] Formats = [DerivativeFormat.Pdf, DerivativeFormat.Dwg, DerivativeFormat.Step, DerivativeFormat.Dxf];

    public static readonly TimeSpan ExportTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Holt und erledigt einen Auftrag. false = nichts zu tun.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        // HiCAD-Szenen erzeugt das HiCAD-Plugin (E7), der Worker nur Inventor
        var work = await client.ClaimJobAsync(settings.Name, Formats, ct, [CadSystem.Inventor]).ConfigureAwait(false);
        if (work is null) return false;
        log($"Auftrag: {work.DocumentNumber} {work.FileName} Version {work.Version} → {work.Format} ({work.TargetFileName})");
        var folder = Path.Combine(settings.WorkRoot, work.JobId.ToString("N"));
        try
        {
            var notes = new List<string>();
            var source = await PrepareAsync(work, folder, notes, ct).ConfigureAwait(false);
            var output = Path.Combine(folder, "ergebnis", work.TargetFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);

            var export = inventor.Export(source, work.Format, output, ExportTimeout, work.Color);
            notes.AddRange(export.Dialogs.Select(d => "Inventor-Dialog: " + d));
            var files = export.Files.ToList();
            if (files.Count == 1 && !string.Equals(files[0], output, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(files[0], output);
                files[0] = output;
            }
            if (work.Format == DerivativeFormat.Pdf)
            {
                var footer = !work.PdfFooter ? null : PdfStamp.Footer(work.DocumentNumber, work.FileName, work.Released, work.Revision, work.Version, work.ReleasedAtUtc, work.ReleasedBy, DateTime.Now);
                var pages = PdfStamp.Apply(output, footer, draft: !work.Released);
                log($"  PDF gestempelt ({pages} Seiten{(work.Released ? "" : ", ENTWURF")})");
            }

            // Mehrere Dateien (DWG je Blatt): im PDM als eine ZIP-Datei, im Auftragsordner einzeln
            var result = output;
            if (files.Count > 1)
            {
                result = DerivativeFiles.Zip(files, output, work.Format);
                notes.Add($"{files.Count} Blätter: {string.Join(", ", files.Select(Path.GetFileName))}");
            }

            var hash = FileHash.Sha256(result);
            var size = new FileInfo(result).Length;
            if ((await client.GetMissingBlobsAsync([hash], ct).ConfigureAwait(false)).Count > 0)
            {
                await client.UploadBlobAsync(hash, result, ct).ConfigureAwait(false);
            }
            // 0.51.0: bei mehreren Blaettern zusaetzlich je Blatt eine PDF (im PDM als ZIP, im Auftragsordner einzeln)
            var extras = new List<JobExtra>();
            if (work.Format == DerivativeFormat.Pdf && DerivativeFiles.SplitPdf(output) is { Count: > 0 } sheetPdfs)
            {
                var zip = DerivativeFiles.ZipSheets(output, sheetPdfs);
                var zipHash = FileHash.Sha256(zip);
                if ((await client.GetMissingBlobsAsync([zipHash], ct).ConfigureAwait(false)).Count > 0)
                {
                    await client.UploadBlobAsync(zipHash, zip, ct).ConfigureAwait(false);
                }
                extras.Add(new JobExtra(DerivativeFormat.PdfSheets, zipHash, new FileInfo(zip).Length, Path.GetFileName(zip)));
                files.AddRange(sheetPdfs);
                notes.Add($"PDF je Blatt: {sheetPdfs.Count} Dateien");
            }
            // 0.55.0: leichte 3D-Ansicht (GLB) neben dem STEP - nur im PDM, nicht im Auftragsordner
            if (work.Format == DerivativeFormat.Step && InventorSession.MeshPath(output) is var mesh && File.Exists(mesh))
            {
                var meshHash = FileHash.Sha256(mesh);
                if ((await client.GetMissingBlobsAsync([meshHash], ct).ConfigureAwait(false)).Count > 0)
                {
                    await client.UploadBlobAsync(meshHash, mesh, ct).ConfigureAwait(false);
                }
                var meshSize = new FileInfo(mesh).Length;
                extras.Add(new JobExtra(DerivativeFormat.Mesh, meshHash, meshSize, Path.GetFileName(mesh)));
                notes.Add($"3D-Ansicht: {Path.GetFileName(mesh)} ({meshSize / 1024 / 1024.0:0.0} MB)");
            }
            var copy = work.Released && settings.CopyToOrderFolder && work.CopyToOrderFolder;   // Arbeitsplatz und Projekt muessen beide wollen
            if (copy) notes.Add(DerivativeFiles.OrderFolderNote(work, settings.Workspaces));
            await client.CompleteJobAsync(work.JobId, new JobResult(hash, size, Path.GetFileName(result), inventor.Version,
                notes.Count == 0 ? null : string.Join(Environment.NewLine, notes), Extras: extras.Count == 0 ? null : extras), ct).ConfigureAwait(false);
            log($"  fertig: {Path.GetFileName(result)} ({size / 1024.0:0} KB)");
            // erst nach dem Abschluss in den Auftragsordner (ein gescheiterter Abschluss hinterlaesst dort nichts);
            // ein Fehler hier meldet den fertigen Auftrag nicht nachtraeglich als gescheitert
            if (copy)
            {
                try
                {
                    foreach (var n in DerivativeFiles.CopyToOrderFolder(work, files, settings.Workspaces)) log("  " + n);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log("  Kopie in den Auftragsordner fehlgeschlagen: " + ex.Message);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var retry = ex is TimeoutException or System.Runtime.InteropServices.COMException or HttpRequestException;
            log($"  FEHLER: {ex.Message}{(retry ? " (wird wiederholt)" : "")}");
            log($"    {ex.GetType().FullName} bei {ex.TargetSite?.DeclaringType?.FullName}.{ex.TargetSite?.Name}");
            try { await client.FailJobAsync(work.JobId, new JobFailure(ex.Message, retry), ct).ConfigureAwait(false); }
            catch (Exception report) { log("  Fehler konnte nicht gemeldet werden: " + report.Message); }
        }
        finally
        {
            TryDelete(folder);
        }
        return true;
    }

    /// <summary>Dateien in den Arbeitsordner laden (gleiche Ordnerstruktur wie im Tresor) und Referenzen umbiegen.</summary>
    private async Task<string> PrepareAsync(JobWork work, string folder, List<string> notes, CancellationToken ct)
    {
        TryDelete(folder);
        var paths = new string[work.Files.Count];
        foreach (var f in work.Files)
        {
            var path = Path.Combine(folder, "dateien", f.FolderPath.Replace('/', Path.DirectorySeparatorChar), f.FileName);
            await client.DownloadBlobAsync(f.BlobHash, path, ct).ConfigureAwait(false);
            if (FileHash.Sha256(path) != f.BlobHash) throw new InvalidOperationException($"Download von {f.FileName} ist beschädigt.");
            paths[f.Index] = path;
        }
        var fixups = work.Files.Select(f => new FixupFile(paths[f.Index],
            work.References.Where(r => r.Parent == f.Index).Select(r => paths[r.Child]).ToList())).ToList();
        if (fixups.Any(f => f.Children.Count > 0))
        {
            using var fixer = new InventorReferenceFixer();
            var hints = fixer.Fix(fixups);
            foreach (var h in hints) log("  " + h);
            notes.AddRange(hints);
        }
        log($"  {work.Files.Count} Datei(en) bereit");
        return paths[work.Files.Single(f => f.IsRoot).Index];
    }

    /// <summary>Ordner der Quelldatei im Arbeitsbereich (gemeinsam mit dem HiCAD-Plugin in <see cref="DerivativeFiles"/>).</summary>
    public static string? FindOrderFolder(IEnumerable<string> workspaces, string folderPath) => DerivativeFiles.FindOrderFolder(workspaces, folderPath);

    private static void TryDelete(string folder) => DerivativeFiles.TryDelete(folder);
}
