using System.IO;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>Ergebnis je Dokument.</summary>
public sealed record TransferOutcome(Guid DocumentId, string Number, string FileName, bool Written, string Message);

/// <summary>Gesamtergebnis: je Dokument, dazu der Check-in der geschriebenen Dateien.</summary>
public sealed record TransferResult(IReadOnlyList<TransferOutcome> Outcomes, CheckInSummary? CheckIn, IReadOnlyList<string> Warnings)
{
    public int Written => Outcomes.Count(o => o.Written);
}

/// <summary>
/// PDM-Felder in die Dateien uebertragen (E6) - auf dem Arbeitsplatz, in die Datei im Auftragsordner:
/// 1. Plan vom Server (welche Werte weichen ab, darf geschrieben werden),
/// 2. lokale Datei muss genau dem PDM-Stand entsprechen (sonst hat sie nicht eingecheckte Aenderungen und bleibt unberuehrt),
/// 3. iProperties per Apprentice schreiben, 4. als neue Version einchecken.
/// So bleiben Auftragsordner und Tresor gleich; die Spalte "Abgleich" zeigt danach "stimmt".
/// </summary>
public static class FieldTransfer
{
    public static async Task<TransferResult> RunAsync(PdmClient client, IReadOnlyList<TransferPlan> plans, IReadOnlyList<string>? roots = null,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var outcomes = new List<TransferOutcome>();
        var written = new List<(string Root, string Path, TransferPlan Plan)>();
        using (var writer = new InventorPropertyWriter())
        {
            foreach (var plan in plans)
            {
                TransferOutcome Skip(string why) => new(plan.DocumentId, plan.Number, plan.FileName, false, why);
                if (!plan.Allowed) { outcomes.Add(Skip(plan.Reason ?? "nicht erlaubt")); continue; }
                if (plan.Values.Count == 0) { outcomes.Add(Skip("bereits aktuell")); continue; }
                if (LocalWorkspace.FindFile(plan.FolderPath, plan.FileName, roots) is not { } local)
                {
                    outcomes.Add(Skip("Datei nicht im Arbeitsbereich gefunden"));
                    continue;
                }
                if (!string.Equals(FileHash.Sha256(local.Path), plan.BlobHash, StringComparison.OrdinalIgnoreCase))
                {
                    outcomes.Add(Skip($"lokale Datei weicht von Version {plan.Version} im PDM ab (nicht eingecheckte Änderungen?) – zuerst einchecken"));
                    continue;
                }
                if (IsInUse(local.Path))
                {
                    outcomes.Add(Skip("Datei ist geöffnet (z. B. in Inventor) – bitte schließen"));
                    continue;
                }
                progress?.Report($"Schreibe Felder in {plan.FileName} ...");
                try
                {
                    writer.Write(local.Path, plan.Values.Select(v => (v.PropertySet, v.Name, v.Value)));
                    written.Add((local.WorkspaceRoot, local.Path, plan));
                    outcomes.Add(new TransferOutcome(plan.DocumentId, plan.Number, plan.FileName, true, string.Join(", ", plan.Values.Select(v => v.Label))));
                }
                catch (Exception ex)
                {
                    outcomes.Add(Skip("Schreiben fehlgeschlagen: " + (ex.InnerException?.Message ?? ex.Message)));
                }
            }
        }

        CheckInSummary? checkIn = null;
        var warnings = new List<string>();
        foreach (var group in written.GroupBy(w => w.Root, StringComparer.OrdinalIgnoreCase))
        {
            progress?.Report("Checke die geänderten Dateien ein ...");
            var prepared = WorkspaceCheckIn.Prepare(group.Key, group.Select(g => g.Path).ToList(), progress);
            warnings.AddRange(prepared.Warnings);
            var labels = group.SelectMany(g => g.Plan.Values.Select(v => v.Label)).Distinct().ToList();
            checkIn = await prepared.Builder.ExecuteAsync(client, $"PDM-Felder übertragen: {string.Join(", ", labels)}", progress: progress, ct: ct);
        }
        return new TransferResult(outcomes, checkIn, warnings);
    }

    /// <summary>Hat ein anderes Programm die Datei offen (exklusiv)? Dann nicht schreiben.</summary>
    private static bool IsInUse(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }
}
