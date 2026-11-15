using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Freigabepakete: mehrere Dokumente zusammen zur Pruefung geben und zusammen freigeben oder zurueckweisen.
///
/// Der Vorschlag (<see cref="PlanAsync"/>) ergaenzt, was die Freigabe ohnehin verlangen wuerde: nicht freigegebene Teile
/// der Baugruppen (rekursiv) und die Zeichnungen der Modelle. Hindernisse (veraltete Referenz, Zeichnung zeigt alten
/// Modellstand, ausgecheckt, schon in einem offenen Paket) werden genannt, statt erst bei der Freigabe aufzufallen.
/// Statuswechsel, Pruefaufgabe, Index, Ableitungen und ERP laufen ueber <see cref="LifecycleService"/> - in derselben
/// Transaktion wie das Paket.
/// </summary>
public sealed class PackageService(PdmDbContext db, NumberService numbers, LifecycleService lifecycle, TimeProvider time)
{
    public const int MaxDocuments = 2000;

    // ---------------------------------------------------------------- Vorschlag

    public async Task<PackagePlan> PlanAsync(PackagePlanRequest request, CancellationToken ct)
    {
        var requested = request.DocumentIds.Distinct().ToList();
        if (requested.Count == 0) throw PdmException.BadRequest("Keine Dokumente angegeben.");
        var docs = await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article).Include(d => d.Class)
            .Where(d => requested.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        if (docs.Count != requested.Count) throw PdmException.NotFound($"{requested.Count - docs.Count} Dokument(e) nicht gefunden.");

        var reasons = new Dictionary<Guid, string>();
        var problems = new List<string>();
        var itemProblems = new Dictionary<Guid, string>();

        // Wachsen lassen, bis nichts mehr dazukommt: Kinder der Baugruppen, Zeichnungen der Modelle
        var frontier = docs.Keys.ToList();
        while (frontier.Count > 0)
        {
            var added = new List<Guid>();
            var frontierSet = frontier.ToHashSet();
            var refs = await (
                    from pd in db.Documents
                    where frontierSet.Contains(pd.Id)
                    join pv in db.DocumentVersions on new { Id = pd.Id, N = pd.LatestVersion } equals new { Id = pv.DocumentId, N = pv.VersionNumber }
                    join r in db.VersionReferences on pv.Id equals r.ParentVersionId
                    join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                    join cd in db.Documents on cv.DocumentId equals cd.Id
                    select new { Parent = pd.FileName, ChildId = cd.Id, cd.Number, cd.FileName, cd.State, ChildVersion = cv.VersionNumber, cd.LatestVersion })
                .ToListAsync(ct);
            foreach (var r in refs)
            {
                if (r.ChildVersion != r.LatestVersion)
                {
                    problems.Add($"{r.Parent} referenziert {r.Number} {r.FileName} Version {r.ChildVersion}, aktuell ist Version {r.LatestVersion} – {r.Parent} in Inventor öffnen, speichern und einchecken");
                }
                if (r.State == LifecycleState.Released || docs.ContainsKey(r.ChildId) || added.Contains(r.ChildId)) continue;
                added.Add(r.ChildId);
                reasons.TryAdd(r.ChildId, $"Teil von {r.Parent}");
            }

            var models = frontier.Concat(added).Where(id => !docs.TryGetValue(id, out var d) || d.Kind != DocumentKind.Drawing).ToList();
            foreach (var l in (await LifecycleService.DrawingLinksAsync(db, models, ct)).Where(l => l.Primary))
            {
                if (l.ModelVersion != l.ModelLatest)
                {
                    problems.Add($"Zeichnung {l.Drawing} zeigt {l.Model} Version {l.ModelVersion}, aktuell ist Version {l.ModelLatest} – Zeichnung öffnen, speichern und einchecken");
                }
                if (l.DrawingState == LifecycleState.Released || docs.ContainsKey(l.DrawingId) || added.Contains(l.DrawingId)) continue;
                added.Add(l.DrawingId);
                reasons.TryAdd(l.DrawingId, $"Zeichnung zu {l.Model}");
            }

            if (added.Count == 0) break;
            foreach (var d in await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article).Include(d => d.Class)
                         .Where(d => added.Contains(d.Id)).ToListAsync(ct))
            {
                docs[d.Id] = d;
            }
            if (docs.Count > MaxDocuments) throw PdmException.BadRequest($"Mehr als {MaxDocuments} Dokumente – bitte kleinere Pakete bilden.");
            frontier = added;
        }

        // ---- je Dokument: freigebbar?
        var inOpen = await OpenPackageOfAsync(docs.Keys.ToList(), ct);
        foreach (var d in docs.Values)
        {
            var p = d.State switch
            {
                LifecycleState.Released => "schon freigegeben",
                LifecycleState.Obsolete => "ungültig – nicht freigebbar",
                LifecycleState.InReview when inOpen.TryGetValue(d.Id, out var pkg) => $"schon im offenen Paket {pkg}",
                LifecycleState.InReview => "schon in Prüfung (ohne Paket) – erst zurückweisen",
                _ when d.LatestVersion == 0 => "keine Version eingecheckt",
                _ when d.LockedBy is not null => $"ausgecheckt von {d.LockedBy} – Sperre aufheben",
                _ => null,
            };
            if (p is null) continue;
            itemProblems[d.Id] = p;
            if (d.State != LifecycleState.Released) problems.Add($"{d.Number} {d.FileName}: {p}");
        }

        var candidates = docs.Values
            .OrderBy(d => requested.Contains(d.Id) ? 0 : 1)
            .ThenBy(d => d.Kind == DocumentKind.Drawing ? 1 : 0)
            .ThenBy(d => d.FolderPath).ThenBy(d => d.FileName)
            .Select(d => new PackageCandidate(ArticleService.ToDocumentSummary(d), requested.Contains(d.Id), reasons.GetValueOrDefault(d.Id),
                itemProblems.GetValueOrDefault(d.Id)))
            .ToList();
        return new PackagePlan(candidates, problems.Distinct().ToList());
    }

    // ---------------------------------------------------------------- Anlegen und zur Pruefung

    public async Task<PackageInfo> CreateAsync(PackageCreateRequest request, string user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Title)) throw PdmException.BadRequest("Titel des Pakets fehlt.");
        var ids = request.DocumentIds.Distinct().ToList();
        var plan = await PlanAsync(new PackagePlanRequest(ids), ct);

        // alles, was die Freigabe verlangen wird, muss im Paket sein
        var missing = plan.Candidates.Where(c => !c.Requested && c.Problem is null)
            .Select(c => $"{c.Document.Number} {c.Document.FileName} ({c.Reason})").ToList();
        if (missing.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.ChildrenNotReleased,
                "Zum Paket gehören noch weitere Dokumente (Teile bzw. Zeichnungen). Bitte mit aufnehmen.", missing);
        }
        if (plan.Problems.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InvalidTransition, "Das Paket lässt sich so nicht zur Prüfung geben.", plan.Problems);
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        var title = request.Title.Trim();
        var package = new ReleasePackage
        {
            Id = Guid.NewGuid(),
            Number = await numbers.ReserveInTransactionAsync(NumberService.PackageKey, ct),
            Title = title.Length > 200 ? title[..200] : title,
            ChangeNote = string.IsNullOrWhiteSpace(request.ChangeNote) ? null : request.ChangeNote.Trim(),
            CreatedBy = user,
            CreatedAtUtc = now,
            AssignedTo = string.IsNullOrWhiteSpace(request.AssignTo) ? null : request.AssignTo.Trim(),
            Comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim(),
        };
        db.Packages.Add(package);

        var comment = $"Paket {package.Number} „{package.Title}“" + (package.Comment is { } c ? $" – {c}" : "");
        var docs = await lifecycle.ApplyAsync(new LifecycleRequest(ids, LifecycleAction.Submit, comment, package.AssignedTo, package.ChangeNote), user, ct);
        foreach (var d in docs) package.Items.Add(new ReleasePackageItem { PackageId = package.Id, DocumentId = d.Id, Version = d.LatestVersion });

        // die eben angelegte Pruefaufgabe nach dem Paket benennen
        var task = db.ChangeTracker.Entries<WorkTask>().Select(e => e.Entity)
            .Where(t => t.Kind == WorkTaskKind.Review && t.Status == WorkTaskStatus.Open && t.CreatedAtUtc >= now)
            .OrderByDescending(t => t.CreatedAtUtc).FirstOrDefault();
        if (task is not null) task.Title = $"Prüfen: Paket {package.Number} – {package.Title} ({docs.Count} Dokument{(docs.Count == 1 ? "" : "e")})";

        db.AuditEntries.Add(new AuditEntry { TimestampUtc = now, User = user, Action = "PackageSubmit", Details = $"Paket {package.Number} „{package.Title}“: {docs.Count} Dokument(e) zur Prüfung" });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(package.Id, ct);
    }

    // ---------------------------------------------------------------- Abschluss

    public Task<PackageInfo> ReleaseAsync(Guid id, string? comment, string user, CancellationToken ct) =>
        CloseAsync(id, LifecycleAction.Release, PackageStatus.Released, comment, user, ct);

    public Task<PackageInfo> RejectAsync(Guid id, string? comment, string user, CancellationToken ct) =>
        CloseAsync(id, LifecycleAction.Reject, PackageStatus.Rejected, comment, user, ct);

    /// <summary>Zurueckziehen: nur wer es angelegt hat (oder der Admin); die Dokumente gehen zurueck in Arbeit.</summary>
    public async Task<PackageInfo> WithdrawAsync(Guid id, string? comment, PdmUser user, CancellationToken ct)
    {
        var package = await db.Packages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw PdmException.NotFound("Paket nicht gefunden.");
        if (!string.Equals(package.CreatedBy, user.Login, StringComparison.OrdinalIgnoreCase) && (user.Roles & PdmRole.Admin) == 0)
        {
            throw new PdmException(StatusCodes.Status403Forbidden, PdmProblemCodes.Forbidden, $"Zurückziehen kann nur, wer das Paket angelegt hat ({package.CreatedBy}).");
        }
        return await CloseAsync(id, LifecycleAction.Reject, PackageStatus.Withdrawn, comment ?? "zurückgezogen", user.Login, ct);
    }

    private async Task<PackageInfo> CloseAsync(Guid id, LifecycleAction action, PackageStatus status, string? comment, string user, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var package = await db.Packages.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw PdmException.NotFound("Paket nicht gefunden.");
        if (package.Status != PackageStatus.InReview)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InvalidTransition, $"Paket {package.Number} ist schon abgeschlossen ({StatusText(package.Status)}).");
        }
        var ids = package.Items.Select(i => i.DocumentId).ToList();
        var docs = await db.Documents.AsNoTracking().Where(d => ids.Contains(d.Id)).ToListAsync(ct);
        var moved = docs.Where(d => d.State != LifecycleState.InReview).Select(d => $"{d.Number} {d.FileName}: {Texts.State(d.State)}").ToList();
        if (moved.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InvalidTransition,
                $"Im Paket {package.Number} sind nicht mehr alle Dokumente in Prüfung (einzeln bearbeitet?).", moved);
        }

        var text = $"Paket {package.Number}" + (string.IsNullOrWhiteSpace(comment) ? "" : $" – {comment.Trim()}");
        await lifecycle.ApplyAsync(new LifecycleRequest(ids, action, text), user, ct);
        var now = time.GetUtcNow().UtcDateTime;
        package.Status = status;
        package.ClosedBy = user;
        package.ClosedAtUtc = now;
        if (!string.IsNullOrWhiteSpace(comment)) package.Comment = comment.Trim();
        db.AuditEntries.Add(new AuditEntry { TimestampUtc = now, User = user, Action = "Package" + status, Details = $"Paket {package.Number} „{package.Title}“: {StatusText(status)}" });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    // ---------------------------------------------------------------- Abfragen

    public async Task<List<PackageInfo>> ListAsync(bool includeClosed, CancellationToken ct)
    {
        var query = db.Packages.AsNoTracking().AsQueryable();
        if (!includeClosed) query = query.Where(p => p.Status == PackageStatus.InReview);
        var ids = await query.OrderByDescending(p => p.CreatedAtUtc).Select(p => p.Id).Take(500).ToListAsync(ct);
        var result = new List<PackageInfo>();
        foreach (var id in ids) result.Add(await GetAsync(id, ct));
        return result;
    }

    public async Task<PackageInfo> GetAsync(Guid id, CancellationToken ct)
    {
        var p = await db.Packages.AsNoTracking().Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PdmException.NotFound("Paket nicht gefunden.");
        var ids = p.Items.Select(i => i.DocumentId).ToList();
        var docs = await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article).Include(d => d.Class)
            .Where(d => ids.Contains(d.Id)).OrderBy(d => d.Kind == DocumentKind.Drawing ? 1 : 0).ThenBy(d => d.FolderPath).ThenBy(d => d.FileName).ToListAsync(ct);
        return new PackageInfo(p.Id, p.Number, p.Title, p.ChangeNote, p.Status, p.CreatedBy, p.CreatedAtUtc, p.AssignedTo, p.ClosedBy, p.ClosedAtUtc, p.Comment,
            docs.Select(ArticleService.ToDocumentSummary).ToList());
    }

    /// <summary>Offenes Paket je Dokument (Nummer).</summary>
    private async Task<Dictionary<Guid, string>> OpenPackageOfAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await (from i in db.PackageItems
                join p in db.Packages on i.PackageId equals p.Id
                where p.Status == PackageStatus.InReview && ids.Contains(i.DocumentId)
                select new { i.DocumentId, p.Number }).ToListAsync(ct))
        .GroupBy(x => x.DocumentId).ToDictionary(g => g.Key, g => g.First().Number);

    public static string StatusText(PackageStatus s) => s switch
    {
        PackageStatus.InReview => "in Prüfung",
        PackageStatus.Released => "freigegeben",
        PackageStatus.Rejected => "zurückgewiesen",
        PackageStatus.Withdrawn => "zurückgezogen",
        _ => s.ToString(),
    };
}
