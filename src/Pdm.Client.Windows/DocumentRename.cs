using System.IO;
using System.Net.Http;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>Ergebnis: Plan (mit neuer Version), neuer Pfad im Arbeitsordner, Check-in der Verwender und Hinweise.</summary>
public sealed record RenameOutcome(RenamePlan Plan, string NewPath, CheckInSummary? CheckIn, IReadOnlyList<string> Notes);

/// <summary>
/// Umbenennen/Verschieben auf dem Arbeitsplatz - Auftragsordner und Tresor bleiben gleich:
/// 1. Plan vom Server (DryRun): darf es, welche Baugruppen/Zeichnungen verwenden die Datei.
/// 2. Datei und Verwender muessen im Arbeitsordner liegen, genau dem PDM-Stand entsprechen und duerfen nicht offen sein.
/// 3. Datei verschieben, in den Verwendern die Referenz umbiegen (Apprentice), dann im PDM umbenennen.
///    Scheitert einer dieser Schritte, wird alles zurueckgedreht (Verwender aus der Sicherung, Datei zurueck).
/// 4. Verwender neu einchecken - ihre neue Version referenziert die Datei unter dem neuen Namen.
/// </summary>
public static class DocumentRename
{
    public static Task<RenamePlan> PreviewAsync(PdmClient client, Guid documentId, string folderPath, string fileName, CancellationToken ct = default) =>
        client.RenameAsync(new RenameRequest(documentId, folderPath, fileName, DryRun: true), ct);

    public static async Task<RenameOutcome> RunAsync(PdmClient client, RenamePlan plan, IReadOnlyList<string>? roots = null,
        IReferenceReplacer? replacer = null, IInventorFileSource? source = null, IPreviewProvider? previews = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        // ---- 2. lokale Dateien pruefen
        var local = LocalWorkspace.FindFile(plan.OldFolderPath, plan.OldFileName, roots)
                    ?? throw new InvalidOperationException($"{plan.OldFolderPath}/{plan.OldFileName} liegt nicht im Arbeitsbereich dieses Rechners.");
        CheckLocal(local.Path, plan.BlobHash, plan.Version, plan.OldFileName);
        var target = Path.Combine([local.WorkspaceRoot, .. plan.FolderPath.Split('/'), plan.FileName]);
        var caseOnly = string.Equals(Path.GetFullPath(target), Path.GetFullPath(local.Path), StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(target) || Directory.Exists(target)))
        {
            throw new InvalidOperationException($"{target} gibt es im Auftragsordner schon (nicht im PDM). Bitte zuerst dort aufräumen.");
        }

        var parents = new List<(RenameParent Parent, string Root, string Path)>();
        foreach (var p in plan.Parents)
        {
            var found = LocalWorkspace.FindFile(p.FolderPath, p.FileName, roots)
                        ?? throw new InvalidOperationException($"{p.Number} {p.FileName} verwendet die Datei, liegt aber nicht im Arbeitsbereich – die Referenz ließe sich nicht nachziehen.");
            CheckLocal(found.Path, p.BlobHash, p.Version, p.FileName);
            parents.Add((p, found.WorkspaceRoot, found.Path));
        }

        // ---- 3. verschieben, Referenzen umbiegen, im PDM umbenennen - oder alles zurueck
        var notes = new List<string>();
        var backup = parents.Count > 0 ? Directory.CreateTempSubdirectory("PdmWE-Umbenennen-").FullName : null;
        for (var i = 0; i < parents.Count; i++) File.Copy(parents[i].Path, Path.Combine(backup!, i + Path.GetExtension(parents[i].Path)));
        var createdDir = !Directory.Exists(Path.GetDirectoryName(target));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        progress?.Report($"Verschiebe {plan.OldFileName} ...");
        Move(local.Path, target, caseOnly);
        RenamePlan done;
        try
        {
            if (parents.Count > 0)
            {
                using var own = replacer is null ? new InventorReferenceFixer() : null;
                var r = replacer ?? own!;
                foreach (var (p, _, path) in parents)
                {
                    progress?.Report($"Ziehe die Referenz in {p.FileName} nach ...");
                    if (r.Replace(path, local.Path, target) == 0) notes.Add($"{p.Number} {p.FileName}: keine Referenz auf {plan.OldFileName} gefunden");
                }
            }
            progress?.Report("Benenne im PDM um ...");
            done = await client.RenameAsync(new RenameRequest(plan.DocumentId, plan.FolderPath, plan.FileName), ct).ConfigureAwait(false);
        }
        catch
        {
            for (var i = 0; i < parents.Count; i++) File.Copy(Path.Combine(backup!, i + Path.GetExtension(parents[i].Path)), parents[i].Path, overwrite: true);
            Move(target, local.Path, caseOnly);
            if (createdDir) TryDeleteEmpty(Path.GetDirectoryName(target)!);
            if (backup is not null) TryDelete(backup);
            throw;
        }
        if (backup is not null) TryDelete(backup);

        var missed = done.Parents.Where(p => plan.Parents.All(q => q.DocumentId != p.DocumentId)).ToList();
        notes.AddRange(missed.Select(p => $"{p.Number} {p.FileName} verwendet die Datei inzwischen auch – dort die Referenz von Hand nachziehen"));

        // ---- 4. Verwender neu einchecken
        CheckInSummary? checkIn = null;
        try
        {
            foreach (var group in parents.GroupBy(p => p.Root, StringComparer.OrdinalIgnoreCase))
            {
                progress?.Report("Checke die Baugruppen/Zeichnungen mit der neuen Referenz ein ...");
                var prepared = WorkspaceCheckIn.Prepare(group.Key, group.Select(g => g.Path).ToList(), progress, source, previews);
                notes.AddRange(prepared.Warnings);
                checkIn = await prepared.Builder.ExecuteAsync(client, $"Referenz nachgezogen: {plan.OldFileName} → {plan.FolderPath}/{plan.FileName}",
                    progress: progress, ct: ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is PdmClientException or HttpRequestException or IOException or InvalidOperationException)
        {
            var text = ex is PdmClientException pce ? pce.Problem.Message : ex.Message;
            notes.Add($"Umbenannt, aber die Verwender sind noch nicht eingecheckt ({text}). Bitte {string.Join(", ", parents.Select(p => p.Parent.FileName))} einchecken.");
        }
        return new RenameOutcome(done, target, checkIn, notes);
    }

    private static void CheckLocal(string path, string blobHash, int version, string fileName)
    {
        if (!string.Equals(FileHash.Sha256(path), blobHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{fileName} im Arbeitsordner weicht von Version {version} im PDM ab (nicht eingecheckte Änderungen?) – zuerst einchecken.");
        }
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"{fileName} ist geöffnet (z. B. in Inventor) oder schreibgeschützt – bitte schließen.");
        }
    }

    /// <summary>Nur Gross-/Kleinschreibung geaendert: Windows braucht einen Zwischennamen.</summary>
    private static void Move(string from, string to, bool caseOnly)
    {
        if (!caseOnly)
        {
            File.Move(from, to);
            return;
        }
        var temp = from + ".pdmwe-umbenennen";
        File.Move(from, temp);
        File.Move(temp, to);
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (Exception) { }
    }

    private static void TryDeleteEmpty(string dir)
    {
        try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch (Exception) { }
    }
}
