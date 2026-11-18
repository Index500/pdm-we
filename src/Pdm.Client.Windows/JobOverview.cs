using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>Texte der Jobuebersicht: Worker-Zustand, Warnung bei liegenbleibenden Auftraegen, Textsuche.</summary>
public static class JobOverview
{
    /// <summary>Worker fragen alle 10 s (Inventor) bzw. 15 s (HiCAD-Plugin); nach einer Minute ohne Meldung gilt er als still.</summary>
    public static readonly TimeSpan ActiveWindow = TimeSpan.FromMinutes(1);

    /// <summary>Wartende Auftraege, die laenger liegen, loesen die Warnung aus.</summary>
    public static readonly TimeSpan WaitingTooLong = TimeSpan.FromMinutes(2);

    /// <summary>Aktiv: hat sich eben gemeldet oder arbeitet an einem Auftrag (waehrenddessen fragt er nicht ab).</summary>
    /// <summary>Kurzname eines Formats: PDF, DWG, STEP, DXF, Vorschau.</summary>
    public static string Name(DerivativeFormat f) => f switch
    {
        DerivativeFormat.Preview => "Vorschau",
        DerivativeFormat.PdfSheets => "PDF je Blatt",
        DerivativeFormat.Mesh => "3D-Ansicht",
        _ => f.ToString().ToUpperInvariant(),
    };

    public static bool IsActive(WorkerInfo w, DateTime nowUtc) => w.CurrentJob is not null || nowUtc - w.LastSeenUtc <= ActiveWindow;

    /// <summary>z. B. "CAD01 (Inventor: PDF, DWG, STEP, DXF) · aktiv, arbeitet an Rahmen.idw (Pdf)".</summary>
    public static string WorkerText(WorkerInfo w, DateTime nowUtc)
    {
        var cad = string.Join("/", w.CadSystems.Select(c => c == CadSystem.HiCad ? "HiCAD" : c.ToString()));
        var formats = string.Join(", ", w.Formats.Select(Name));
        var state = !IsActive(w, nowUtc) ? "keine Meldung seit " + Ago(nowUtc - w.LastSeenUtc)
            : w.CurrentJob is { } job ? "aktiv, arbeitet an " + job
            : "aktiv, wartet auf Aufträge";
        return $"{w.Name} ({cad}: {formats}) · {state}";
    }

    public static string Ago(TimeSpan span) => span.TotalMinutes < 1 ? $"{Math.Max(0, (int)span.TotalSeconds)} s"
        : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min"
        : span.TotalDays < 1 ? $"{(int)span.TotalHours} h {span.Minutes} min"
        : $"{(int)span.TotalDays} Tagen";

    /// <summary>
    /// Warnung, wenn Auftraege liegen bleiben: kein Worker aktiv oder kein aktiver Worker nimmt das Format.
    /// Null, wenn alles laeuft.
    /// </summary>
    public static string? Warning(IEnumerable<JobInfo> jobs, IReadOnlyList<WorkerInfo> workers, DateTime nowUtc)
    {
        var waiting = jobs.Where(j => j.Status == JobStatus.Queued && nowUtc - j.CreatedAtUtc > WaitingTooLong).ToList();
        if (waiting.Count == 0) return null;
        var active = workers.Where(w => IsActive(w, nowUtc)).ToList();
        var count = waiting.Count == 1 ? "1 Auftrag wartet" : $"{waiting.Count} Aufträge warten";
        if (active.Count == 0)
        {
            return workers.Count == 0
                ? $"{count}, aber seit dem Serverstart hat sich kein Worker gemeldet. Läuft „PDM W+E Worker“ auf dem CAD-Rechner?"
                : $"{count}, aber kein Worker ist aktiv. Läuft „PDM W+E Worker“ auf dem CAD-Rechner?";
        }
        var missing = waiting.Select(j => j.Format).Distinct().Where(f => !active.Any(w => w.Formats.Contains(f))).ToList();
        return missing.Count > 0
            ? $"Für {string.Join(", ", missing.Select(Name))} ist kein aktiver Worker eingerichtet, diese Aufträge bleiben liegen."
            : null;
    }

    /// <summary>Textsuche ueber Nummer, Datei, Worker, Auftraggeber und Meldung (Teilwoerter, alle muessen passen).</summary>
    public static bool Matches(JobInfo j, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        var hay = string.Join(" ", j.DocumentNumber, j.FileName, j.Worker, j.CreatedBy, j.Message, j.Format);
        return text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(t => hay.Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Laufzeit eines gestarteten Auftrags (laufend: bis jetzt).</summary>
    public static string Duration(JobInfo j, DateTime nowUtc)
    {
        if (j.StartedAtUtc is not { } start) return "";
        var end = j.Status == JobStatus.Running ? nowUtc : j.FinishedAtUtc ?? nowUtc;
        var span = end - start;
        return span.TotalMinutes < 1 ? $"{Math.Max(0, (int)span.TotalSeconds)} s" : $"{(int)span.TotalMinutes} min {span.Seconds} s";
    }
}
