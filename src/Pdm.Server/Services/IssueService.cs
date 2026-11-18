using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Umlauf-Vermerk (Erweiterung E5, Erweiterungsplan §3.4): Ausgaben erfassen ("Index 001 als PDF an die Fertigung"),
/// erkennen, wer nach einer neuen Freigabe noch einen alten Stand hat, und daraus die Zeichnungsliste je Projekt bilden.
/// Empfaenger: Vorschlagsliste plus frei (Entscheidung 7).
/// </summary>
public sealed class IssueService(PdmDbContext db, TimeProvider time, ILogger<IssueService> log)
{
    /// <summary>Vorschlaege fuer Empfaenger; frei eingegebene kommen in der Auswahl dazu.</summary>
    public static readonly string[] DefaultRecipients = ["Fertigung", "Kunde", "Lieferant", "Prüfer", "Intern"];

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    // ------------------------------------------------------------------ Ausgaben erfassen

    public async Task<IssueInfo> CreateAsync(IssueCreateRequest request, string user, CancellationToken ct)
    {
        var recipient = request.Recipient?.Trim() ?? "";
        if (recipient.Length == 0) throw PdmException.BadRequest("Empfänger angeben (z. B. Fertigung oder Kunde).");
        if (recipient.Length > 128) throw PdmException.BadRequest("Empfänger höchstens 128 Zeichen.");
        var now = time.GetUtcNow().UtcDateTime;
        var issuedAt = request.IssuedAtUtc is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : now;
        if (issuedAt > now.AddMinutes(5)) throw PdmException.BadRequest("Das Ausgabedatum liegt in der Zukunft.");

        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == request.DocumentId, ct) ?? throw PdmException.NotFound("Dokument nicht gefunden.");
        var versions = await db.DocumentVersions.Where(v => v.DocumentId == doc.Id).ToListAsync(ct);
        Derivative? derivative = null;
        DocumentVersion version;
        if (request.DerivativeId is { } did)
        {
            derivative = await db.Derivatives.FirstOrDefaultAsync(d => d.Id == did && d.DocumentId == doc.Id, ct)
                         ?? throw PdmException.NotFound("Ableitung nicht gefunden.");
            version = versions.Single(v => v.VersionNumber == derivative.VersionNumber);
        }
        else if (request.Version is { } number)
        {
            version = versions.FirstOrDefault(v => v.VersionNumber == number) ?? throw PdmException.NotFound($"Version {number} nicht gefunden.");
        }
        else
        {
            version = versions.Where(v => v.ReleasedRevision is not null).MaxBy(v => v.VersionNumber)
                      ?? versions.MaxBy(v => v.VersionNumber)
                      ?? throw PdmException.BadRequest("Das Dokument hat noch keine Version.");
        }

        var issue = new Issue
        {
            Id = Guid.NewGuid(),
            DocumentId = doc.Id,
            Version = version.VersionNumber,
            Revision = version.ReleasedRevision ?? "-",
            Released = version.ReleasedRevision is not null,
            DerivativeId = derivative?.Id,
            Format = derivative?.Format,
            IssuedFile = derivative?.FileName ?? doc.FileName,
            Recipient = recipient,
            Channel = request.Channel,
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim() is var n && n.Length > 512 ? n[..512] : request.Note.Trim(),
            IssuedAtUtc = issuedAt,
            IssuedBy = user,
        };
        db.Issues.Add(issue);
        db.AuditEntries.Add(new AuditEntry
        {
            TimestampUtc = now, User = user, Action = "Issued", DocumentId = doc.Id,
            Details = $"{doc.Number} {issue.IssuedFile}: {(issue.Released ? "Index " + issue.Revision : "Entwurf")} (Version {issue.Version}) an {recipient} ({Channel(issue.Channel)})",
        });
        await db.SaveChangesAsync(ct);
        return (await ToInfosAsync([issue], ct)).Single();
    }

    public async Task<IReadOnlyList<string>> RecipientsAsync(CancellationToken ct)
    {
        var used = await db.Issues.AsNoTracking().GroupBy(i => i.Recipient).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        return DefaultRecipients
            .Concat(used.OrderByDescending(u => u.Count).Select(u => u.Key))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ------------------------------------------------------------------ Umlauf abfragen

    public async Task<CirculationInfo> ForDocumentAsync(Guid documentId, CancellationToken ct)
    {
        if (!await db.Documents.AnyAsync(d => d.Id == documentId, ct)) throw PdmException.NotFound("Dokument nicht gefunden.");
        var issues = await db.Issues.AsNoTracking().Where(i => i.DocumentId == documentId).ToListAsync(ct);
        var infos = (await ToInfosAsync(issues, ct)).OrderByDescending(i => i.IssuedAtUtc).ToList();
        return new CirculationInfo(infos, Summary(infos));
    }

    /// <summary>"Ueberholte Ausgaben": je Dokument und Empfaenger die letzte Ausgabe, wenn sie einen alten Stand zeigt.</summary>
    public async Task<List<IssueInfo>> OutstandingAsync(Guid? projectId, CancellationToken ct)
    {
        var query = db.Issues.AsNoTracking();
        if (projectId is not null) query = query.Where(i => i.Document!.ProjectId == projectId);
        var infos = await ToInfosAsync(await query.ToListAsync(ct), ct);
        return infos.Where(i => i.Outstanding)
            .GroupBy(i => (i.DocumentId, Recipient: i.Recipient.ToUpperInvariant()))
            .Select(g => g.MaxBy(i => i.IssuedAtUtc)!)
            .OrderBy(i => i.ProjectNumber, StringComparer.Ordinal).ThenBy(i => i.DocumentNumber, StringComparer.Ordinal).ThenBy(i => i.Recipient)
            .ToList();
    }

    /// <summary>Stand jeder Ausgabe: ueberholt (neuer Index freigegeben) und erledigt (Empfaenger hat danach Neueres bekommen).</summary>
    private async Task<List<IssueInfo>> ToInfosAsync(IReadOnlyCollection<Issue> issues, CancellationToken ct)
    {
        if (issues.Count == 0) return [];
        var docIds = issues.Select(i => i.DocumentId).Distinct().ToList();
        var docs = await db.Documents.AsNoTracking().Include(d => d.Project).Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        var released = await db.DocumentVersions.AsNoTracking()
            .Where(v => docIds.Contains(v.DocumentId) && v.ReleasedRevision != null)
            .Select(v => new { v.DocumentId, v.VersionNumber, v.ReleasedRevision })
            .ToListAsync(ct);
        var latestReleased = released.GroupBy(v => v.DocumentId).ToDictionary(g => g.Key, g => g.MaxBy(v => v.VersionNumber)!);
        // Fuer "erledigt" zaehlen alle Ausgaben derselben Dokumente, nicht nur die abgefragten
        var all = await db.Issues.AsNoTracking().Where(i => docIds.Contains(i.DocumentId))
            .Select(i => new { i.DocumentId, i.Recipient, i.Version, i.Revision, i.Released, i.IssuedAtUtc }).ToListAsync(ct);

        return issues.Select(i =>
        {
            var doc = docs[i.DocumentId];
            var lr = latestReleased.GetValueOrDefault(i.DocumentId);
            // Neuer Index auch ohne neue Version moeglich ("Neuer Index" und erneut freigeben): dann zaehlt der Index
            var superseded = doc.State == LifecycleState.Obsolete
                             || (lr is not null && (lr.VersionNumber > i.Version || (i.Released && lr.ReleasedRevision != i.Revision)))
                             || (!i.Released && doc.LatestVersion > i.Version);
            var replaced = all.Any(o => o.DocumentId == i.DocumentId && string.Equals(o.Recipient, i.Recipient, StringComparison.OrdinalIgnoreCase)
                                        && (o.Version > i.Version || (o.Released && o.Revision != i.Revision && o.IssuedAtUtc > i.IssuedAtUtc)));
            return new IssueInfo(i.Id, i.DocumentId, doc.Number, doc.FileName, i.Version, i.Revision, i.Released, i.Format, i.IssuedFile,
                i.Recipient, i.Channel, i.Note, i.IssuedAtUtc, i.IssuedBy, superseded, replaced, lr?.ReleasedRevision ?? doc.Revision,
                doc.ProjectId, doc.Project?.Number);
        }).ToList();
    }

    /// <summary>"Im Umlauf: Index 001 (PDF vom 09.11.2026) bei Fertigung, Kunde · Überholt: Lieferant hat noch Index 001 (aktuell 002)".</summary>
    public static string Summary(IReadOnlyList<IssueInfo> issues)
    {
        if (issues.Count == 0) return "Noch nicht ausgegeben.";
        var parts = new List<string>();
        var active = issues.Where(i => !i.Superseded && !i.Replaced).ToList();
        foreach (var g in active.GroupBy(i => (i.Version, i.Revision, i.Released)).OrderByDescending(g => g.Key.Version))
        {
            var newest = g.MaxBy(i => i.IssuedAtUtc)!;
            var what = (newest.Format is { } f ? Format(f) + " " : "") + "vom " + Local(newest.IssuedAtUtc);
            var stand = g.Key.Released ? $"Index {g.Key.Revision}" : $"Entwurf (Version {g.Key.Version})";
            parts.Add($"Im Umlauf: {stand} ({what}) bei {string.Join(", ", g.Select(i => i.Recipient).Distinct(StringComparer.OrdinalIgnoreCase))}");
        }
        foreach (var i in issues.Where(i => i.Outstanding).GroupBy(i => i.Recipient.ToUpperInvariant()).Select(g => g.MaxBy(i => i.IssuedAtUtc)!))
        {
            var stand = i.Released ? $"Index {i.Revision}" : $"den Entwurf der Version {i.Version}";
            parts.Add($"Überholt: {i.Recipient} hat noch {stand} (aktuell {i.CurrentRevision})");
        }
        return parts.Count == 0 ? "Alle Ausgaben sind durch neuere erledigt." : string.Join(" · ", parts);
    }

    // ------------------------------------------------------------------ Zeichnungsliste

    /// <summary>Zeichnungsliste eines Projekts (Spalten wie "Zeichnungsliste_Vorlage.xlsx" von W+E).</summary>
    public async Task<DrawingListInfo> DrawingListAsync(Guid projectId, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, ct) ?? throw PdmException.NotFound("Projekt nicht gefunden.");
        var drawings = await db.Documents.AsNoTracking().Include(d => d.Project)
            .Where(d => d.ProjectId == projectId && d.Kind == DocumentKind.Drawing)
            .ToListAsync(ct);
        var ids = drawings.Select(d => d.Id).ToList();
        var versions = await db.DocumentVersions.AsNoTracking().Where(v => ids.Contains(v.DocumentId)).ToListAsync(ct);
        var issues = await ToInfosAsync(await db.Issues.AsNoTracking().Where(i => ids.Contains(i.DocumentId)).ToListAsync(ct), ct);

        // Benennung aus dem Modell, wenn die Zeichnung selbst keine hat
        var links = await LifecycleService.DrawingLinksForDrawingsAsync(db, ids, ct);
        var modelIds = links.Select(l => l.ModelId).Distinct().ToList();
        var modelNames = await db.Documents.AsNoTracking().Where(d => modelIds.Contains(d.Id) && d.Article != null)
            .Select(d => new { d.Id, d.Article!.Name }).ToDictionaryAsync(d => d.Id, d => d.Name, ct);

        var rows = new List<DrawingListRow>();
        foreach (var d in drawings.OrderBy(d => d.FileName, StringComparer.OrdinalIgnoreCase))
        {
            var own = versions.Where(v => v.DocumentId == d.Id).ToList();
            var latest = own.MaxBy(v => v.VersionNumber);
            var releasedVersions = own.Where(v => v.ReleasedRevision is not null).OrderByDescending(v => v.VersionNumber).ToList();
            var current = releasedVersions.FirstOrDefault();
            var previous = releasedVersions.Skip(1).FirstOrDefault();
            var title = Title(latest) ?? links.Where(l => l.DrawingId == d.Id && l.Primary).Select(l => modelNames.GetValueOrDefault(l.ModelId)).FirstOrDefault(n => n is not null)
                        ?? Path.GetFileNameWithoutExtension(d.FileName);
            var ownIssues = issues.Where(i => i.DocumentId == d.Id).ToList();
            var lastIssued = current is null ? null : ownIssues.Where(i => i.Released && i.Revision == current.ReleasedRevision).Select(i => (DateTime?)i.IssuedAtUtc).Max();

            var remarks = new List<string>();
            if (d.State != LifecycleState.Released) remarks.Add(Texts.State(d.State) + (d.State == LifecycleState.InWork && current is not null ? $" (neuer Index nach {current.ReleasedRevision})" : ""));
            remarks.AddRange(ownIssues.Where(i => i.Outstanding).GroupBy(i => i.Recipient.ToUpperInvariant()).Select(g => g.MaxBy(i => i.IssuedAtUtc)!)
                .Select(i => $"{i.Recipient} hat noch {(i.Released ? "Index " + i.Revision : "einen Entwurf")}"));

            rows.Add(new DrawingListRow(d.Id, Path.GetFileNameWithoutExtension(d.FileName), d.Number, title, d.State,
                current?.ReleasedRevision ?? "-", current?.ReleasedAtUtc ?? (current is null ? null : d.ReleasedAtUtc), ShortUser(current?.ReleasedBy ?? (current is null ? null : d.ReleasedBy)),
                lastIssued, previous?.ReleasedRevision, previous?.ReleasedAtUtc, remarks.Count == 0 ? null : string.Join("; ", remarks)));
        }
        var count = await db.Documents.CountAsync(x => x.ProjectId == projectId, ct);
        return new DrawingListInfo(ProjectService.ToInfo(project, count), rows);
    }

    private static string? Title(DocumentVersion? v) =>
        v is null ? null : new[] { "BENENNUNG3", "Description", "Title" }.Select(p => v.Properties.GetValueOrDefault(p)).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();

    /// <summary>"WAGNER\mwagn" -> "mwagn".</summary>
    public static string? ShortUser(string? user) => user is null ? null : user[(user.LastIndexOf('\\') + 1)..];

    // ------------------------------------------------------------------ Bestand

    /// <summary>
    /// Freigabedatum je Version nachtragen (Versionen, die vor E5 freigegeben wurden): aus dem Protokolleintrag der Freigabe.
    /// </summary>
    public async Task<int> BackfillReleaseDatesAsync(CancellationToken ct)
    {
        var missing = await db.DocumentVersions.Where(v => v.ReleasedRevision != null && v.ReleasedAtUtc == null).ToListAsync(ct);
        if (missing.Count == 0) return 0;
        var docIds = missing.Select(v => v.DocumentId).Distinct().ToList();
        var releases = await db.AuditEntries.AsNoTracking().Where(a => a.Action == "Release" && a.DocumentId != null && docIds.Contains(a.DocumentId.Value))
            .ToListAsync(ct);
        var docs = await db.Documents.AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        foreach (var v in missing)
        {
            var entry = releases.Where(a => a.DocumentId == v.DocumentId && a.Details != null && a.Details.Contains($"(Version {v.VersionNumber})"))
                .MaxBy(a => a.TimestampUtc);
            var doc = docs[v.DocumentId];
            v.ReleasedAtUtc = entry?.TimestampUtc ?? (doc.Revision == v.ReleasedRevision ? doc.ReleasedAtUtc : null) ?? v.CreatedAtUtc;
            v.ReleasedBy = entry?.User ?? (doc.Revision == v.ReleasedRevision ? doc.ReleasedBy : null);
        }
        await db.SaveChangesAsync(ct);
        log.LogInformation("Umlauf-Vermerk: Freigabedatum für {Count} Versionen nachgetragen", missing.Count);
        return missing.Count;
    }

    public static string Channel(IssueChannel c) => c switch
    {
        IssueChannel.Download => "Download",
        IssueChannel.Email => "E-Mail",
        IssueChannel.Print => "Druck",
        _ => "manuell",
    };

    private static string Format(DerivativeFormat f) => f switch
    {
        DerivativeFormat.Pdf => "PDF",
        DerivativeFormat.Dwg => "DWG",
        DerivativeFormat.Step => "STEP",
        DerivativeFormat.PdfSheets => "PDF je Blatt",
        DerivativeFormat.Mesh => "3D-Ansicht",
        _ => "DXF",
    };

    private static string Local(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy", German);
}
