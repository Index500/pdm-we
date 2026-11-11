using System.Text.Json;
using Pdm.Client;
using Pdm.Client.Windows;
using Pdm.Contracts;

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
        var work = await client.ClaimJobAsync(settings.Name, Formats, ct).ConfigureAwait(false);
        if (work is null) return false;
        log($"Auftrag: {work.DocumentNumber} {work.FileName} Version {work.Version} → {work.Format} ({work.TargetFileName})");
        var folder = Path.Combine(settings.WorkRoot, work.JobId.ToString("N"));
        try
        {
            var notes = new List<string>();
            var source = await PrepareAsync(work, folder, notes, ct).ConfigureAwait(false);
            var output = Path.Combine(folder, "ergebnis", work.TargetFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);

            var export = inventor.Export(source, work.Format, output, ExportTimeout);
            notes.AddRange(export.Dialogs.Select(d => "Inventor-Dialog: " + d));
            var files = export.Files.ToList();
            if (files.Count == 1 && !string.Equals(files[0], output, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(files[0], output);
                files[0] = output;
            }
            if (work.Format == DerivativeFormat.Pdf)
            {
                var footer = PdfStamp.Footer(work.DocumentNumber, work.FileName, work.Released, work.Revision, work.Version, work.ReleasedAtUtc, work.ReleasedBy, DateTime.Now);
                var pages = PdfStamp.Apply(output, footer, draft: !work.Released);
                log($"  PDF gestempelt ({pages} Seiten{(work.Released ? "" : ", ENTWURF")})");
            }

            // Mehrere Dateien (DWG je Blatt): im PDM als eine ZIP-Datei, im Auftragsordner einzeln
            var result = output;
            if (files.Count > 1)
            {
                result = Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + "_" + work.Format.ToString().ToUpperInvariant() + ".zip");
                using (var zip = System.IO.Compression.ZipFile.Open(result, System.IO.Compression.ZipArchiveMode.Create))
                {
                    foreach (var f in files) System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, f, Path.GetFileName(f));
                }
                notes.Add($"{files.Count} Blätter: {string.Join(", ", files.Select(Path.GetFileName))}");
            }

            var hash = FileHash.Sha256(result);
            var size = new FileInfo(result).Length;
            if ((await client.GetMissingBlobsAsync([hash], ct).ConfigureAwait(false)).Count > 0)
            {
                await client.UploadBlobAsync(hash, result, ct).ConfigureAwait(false);
            }
            if (work.Released && settings.CopyToOrderFolder) notes.AddRange(CopyToOrderFolder(work, files));
            await client.CompleteJobAsync(work.JobId, new JobResult(hash, size, Path.GetFileName(result), inventor.Version,
                notes.Count == 0 ? null : string.Join(Environment.NewLine, notes)), ct).ConfigureAwait(false);
            log($"  fertig: {Path.GetFileName(result)} ({size / 1024.0:0} KB)");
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

    /// <summary>
    /// Kopie in den Auftragsordner (Entscheidung 5): neben die Quelldatei. Aeltere Indexstaende desselben Formats
    /// wandern in den Unterordner "Veraltet", damit im Ordner nur der gueltige Stand liegt. Nichts wird geloescht.
    /// </summary>
    private IReadOnlyList<string> CopyToOrderFolder(JobWork work, IReadOnlyList<string> files)
    {
        var notes = new List<string>();
        var dir = FindOrderFolder(settings.Workspaces, work.FolderPath);
        if (dir is null)
        {
            notes.Add($"Kein Arbeitsbereich mit dem Ordner {work.FolderPath} eingerichtet - keine Kopie in den Auftragsordner.");
            log("  " + notes[^1]);
            return notes;
        }
        var baseName = Path.GetFileNameWithoutExtension(work.FileName);
        var ext = Path.GetExtension(work.TargetFileName);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var newHashes = files.Select(FileHash.Sha256).ToHashSet();
        var newNames = files.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var old in Directory.EnumerateFiles(dir, $"{baseName}_rev.*{ext}").ToList())
        {
            if (newHashes.Contains(FileHash.Sha256(old))) continue;
            var archive = Path.Combine(dir, "Veraltet");
            Directory.CreateDirectory(archive);
            var name = Path.GetFileName(old);
            var target = Path.Combine(archive, newNames.Contains(name)
                ? $"{Path.GetFileNameWithoutExtension(name)}_ersetzt-{stamp}{ext}"
                : name);
            if (File.Exists(target)) target = Path.Combine(archive, $"{Path.GetFileNameWithoutExtension(name)}_{stamp}{ext}");
            File.Move(old, target);
            notes.Add($"Veraltet verschoben: {name} → Veraltet\\{Path.GetFileName(target)}");
        }
        foreach (var file in files)
        {
            var copy = Path.Combine(dir, Path.GetFileName(file));
            File.Copy(file, copy, overwrite: true);
            notes.Add("Kopie im Auftragsordner: " + copy);
        }
        foreach (var n in notes) log("  " + n);
        return notes;
    }

    /// <summary>
    /// Ordner der Quelldatei im Arbeitsbereich: direkt unter einem eingestellten Ordner oder eine Ebene tiefer
    /// (eingestellt „Aufträge“, gefunden „Aufträge5¨31 …“).
    /// </summary>
    public static string? FindOrderFolder(IEnumerable<string> workspaces, string folderPath)
    {
        var relative = folderPath.Replace('/', Path.DirectorySeparatorChar);
        foreach (var root in workspaces.Where(Directory.Exists))
        {
            var direct = Path.Combine(root, relative);
            if (Directory.Exists(direct)) return direct;
            foreach (var sub in Directory.EnumerateDirectories(root))
            {
                var nested = Path.Combine(sub, relative);
                if (Directory.Exists(nested)) return nested;
            }
        }
        return null;
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
