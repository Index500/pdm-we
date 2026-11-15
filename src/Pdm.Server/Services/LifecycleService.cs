using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>Index-Schema: numerisch "001, 002, ..." (Entscheidung 10.11.2026, wie CAK_INDEX) oder Buchstaben "A, B, ...".</summary>
public enum RevisionScheme { Numeric, Alpha }

public sealed class LifecycleOptions
{
    /// <summary>Vier-Augen-Prinzip: Wer die letzte Version erstellt hat, darf sie nicht selbst freigeben.</summary>
    public bool FourEyes { get; set; }

    public RevisionScheme RevisionScheme { get; set; } = RevisionScheme.Numeric;

    /// <summary>Stellen des numerischen Index (3 -> "001").</summary>
    public int RevisionDigits { get; set; } = 3;

    /// <summary>
    /// Modell nur zusammen mit seinen Zeichnungen freigeben, und die Zeichnung muss die aktuelle Modellversion zeigen.
    /// </summary>
    public bool RequireDrawingsWithModel { get; set; } = true;
}

/// <summary>
/// Freigabe- und Änderungswesen (Konzept §5.3/§5.4):
/// <code>
///  In Arbeit --Submit--> In Prüfung --Release--> Freigegeben --Obsolete--> Ungültig
///      ^                    |                         |
///      +-------Reject-------+                         |
///      +---------------------Revise-------------------+   (neuer Index in Arbeit)
/// </code>
/// Freigeben vergibt den naechsten Index (Standard numerisch 001, 002 ...; alternativ A, B ...) und haelt ihn an der
/// freigegebenen Version fest. Eine Baugruppe wird nur freigegeben, wenn alle referenzierten Dokumente freigegeben sind
/// oder mitfreigegeben werden. Ein Modell nur zusammen mit seinen Zeichnungen (Erweiterung E3).
/// </summary>
public sealed class LifecycleService(PdmDbContext db, TimeProvider time, Microsoft.Extensions.Options.IOptions<LifecycleOptions> options,
    DerivativeService derivatives, ArticleService articles, TaskService tasks, Erp.ErpOutbox erpOutbox)
{
    private static readonly Dictionary<LifecycleAction, (LifecycleState From, LifecycleState To)> Transitions = new()
    {
        [LifecycleAction.Submit] = (LifecycleState.InWork, LifecycleState.InReview),
        [LifecycleAction.Reject] = (LifecycleState.InReview, LifecycleState.InWork),
        [LifecycleAction.Release] = (LifecycleState.InReview, LifecycleState.Released),
        [LifecycleAction.Revise] = (LifecycleState.Released, LifecycleState.InWork),
        [LifecycleAction.Obsolete] = (LifecycleState.Released, LifecycleState.Obsolete),
    };

    public async Task<IReadOnlyList<Document>> ApplyAsync(LifecycleRequest request, string user, CancellationToken ct)
    {
        var ids = request.DocumentIds?.Distinct().ToList() ?? new List<Guid>();
        if (ids.Count == 0) throw PdmException.BadRequest("Keine Dokumente angegeben.");
        if (!Transitions.TryGetValue(request.Action, out var transition)) throw PdmException.BadRequest("Unbekannte Aktion.");

        // eigene Transaktion, ausser der Aufrufer (z. B. Freigabepaket) hat schon eine offen
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var docs = await db.Documents.Where(d => ids.Contains(d.Id)).ToListAsync(ct);
        var notFound = ids.Except(docs.Select(d => d.Id)).ToList();
        if (notFound.Count > 0) throw PdmException.NotFound($"{notFound.Count} Dokument(e) nicht gefunden.");

        // ---- Statusuebergang erlaubt?
        var wrongState = docs.Where(d => d.State != transition.From)
            .Select(d => $"{d.Number} {d.FileName}: Status {Texts.State(d.State)}, erwartet {Texts.State(transition.From)}").ToList();
        if (wrongState.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InvalidTransition,
                $"'{Texts.Action(request.Action)}' ist für diese Dokumente nicht möglich.", wrongState);
        }

        // ---- Niemand darf gerade daran arbeiten
        var locked = docs.Where(d => d.LockedBy is not null).Select(d => $"{d.Number} {d.FileName} (ausgecheckt von {d.LockedBy})").ToList();
        if (locked.Count > 0 && request.Action is LifecycleAction.Submit or LifecycleAction.Release or LifecycleAction.Obsolete)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Locked, "Ausgecheckte Dokumente können den Status nicht wechseln.", locked);
        }

        var latest = await LatestVersionsAsync(docs, ct);
        var missingVersion = docs.Where(d => !latest.ContainsKey(d.Id)).Select(d => $"{d.Number} {d.FileName}").ToList();
        if (missingVersion.Count > 0) throw PdmException.BadRequest("Dokumente ohne eingecheckte Version.", missingVersion);

        if (request.Action == LifecycleAction.Release)
        {
            await CheckChildrenReleasedAsync(docs, latest, ct);
            if (options.Value.RequireDrawingsWithModel) await CheckDrawingsAsync(docs, ct);
            if (options.Value.FourEyes)
            {
                var own = docs.Where(d => string.Equals(latest[d.Id].CreatedBy, user, StringComparison.OrdinalIgnoreCase))
                    .Select(d => $"{d.Number} {d.FileName}").ToList();
                if (own.Count > 0)
                {
                    throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.FourEyes,
                        "Vier-Augen-Prinzip: Eigene Änderungen müssen von einer anderen Person freigegeben werden.", own);
                }
            }
        }

        // ---- Anwenden
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var doc in docs)
        {
            var from = doc.State;
            doc.State = transition.To;
            var details = $"{doc.Number} {doc.FileName}: {Texts.State(from)} -> {Texts.State(transition.To)}";
            if (request.Action == LifecycleAction.Submit && latest[doc.Id].ReleasedRevision is null)   // Text eines frueheren Index nie ueberschreiben
            {
                // Aenderungstext fuer die Indextabelle (gehoert zum kommenden Index dieser Version)
                latest[doc.Id].ChangeNote = string.IsNullOrWhiteSpace(request.ChangeNote) ? null : request.ChangeNote!.Trim();
                if (latest[doc.Id].ChangeNote is { } note) details += $", Änderung: {note}";
            }
            if (request.Action == LifecycleAction.Release)
            {
                doc.Revision = NextRevision(doc.Revision, options.Value.RevisionScheme, options.Value.RevisionDigits);
                doc.ReleasedBy = user;
                doc.ReleasedAtUtc = now;
                latest[doc.Id].ReleasedRevision = doc.Revision;
                latest[doc.Id].ReleasedAtUtc = now;
                latest[doc.Id].ReleasedBy = user;
                details += $", Index {doc.Revision} (Version {latest[doc.Id].VersionNumber})";
            }
            if (!string.IsNullOrWhiteSpace(request.Comment)) details += $" - {request.Comment}";
            db.AuditEntries.Add(new AuditEntry { TimestampUtc = now, User = user, Action = request.Action.ToString(), DocumentId = doc.Id, Details = details });
        }

        // Artikel folgen ihrem Hauptdokument (Status, Index, Freigabe)
        await articles.FollowDocuments(docs, ct);

        // Aufgaben (E12): Pruefaufgabe anlegen bzw. erledigen, beim Zurueckweisen "Ueberarbeiten" fuer den Einreicher
        await tasks.OnLifecycleAsync(request.Action, docs, user, request.AssignTo, request.Comment, ct);

        // Automatische Ableitungen (PDF, DWG, STEP, DXF) - in derselben Transaktion: ohne Freigabe kein Auftrag
        if (request.Action == LifecycleAction.Release) await derivatives.EnqueueForReleaseAsync(docs, latest, user, ct);

        // ERP-Uebergabe nur vormerken, nicht senden: Die Freigabe darf nicht
        // daran scheitern, dass das ERP gerade nicht erreichbar ist.
        if (request.Action == LifecycleAction.Release) await erpOutbox.EnqueueForReleaseAsync(docs, ct);

        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return docs;
    }

    /// <summary>
    /// Naechster Index. Numerisch: "-" -> 001, 001 -> 002, 999 -> 1000. Buchstaben: "-" -> A, Z -> AA, AZ -> BA.
    /// Wechselt das Schema (z. B. Altbestand "A" bei numerisch), beginnt die neue Zaehlung bei 001 bzw. A.
    /// </summary>
    public static string NextRevision(string current, RevisionScheme scheme = RevisionScheme.Numeric, int digits = 3)
    {
        current = (current ?? "").Trim();
        if (scheme == RevisionScheme.Numeric)
        {
            var next = int.TryParse(current, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n + 1 : 1;
            return next.ToString(new string('0', Math.Clamp(digits, 1, 6)), System.Globalization.CultureInfo.InvariantCulture);
        }

        if (current.Length == 0 || current == "-" || !current.All(char.IsLetter)) return "A";
        var chars = current.Trim().ToUpperInvariant().ToCharArray();
        for (var i = chars.Length - 1; i >= 0; i--)
        {
            if (chars[i] < 'Z') { chars[i]++; return new string(chars); }
            chars[i] = 'A';
        }
        return "A" + new string(chars);
    }

    private async Task<Dictionary<Guid, DocumentVersion>> LatestVersionsAsync(List<Document> docs, CancellationToken ct)
    {
        var docIds = docs.Select(d => d.Id).ToList();
        return await db.DocumentVersions
            .Where(v => docIds.Contains(v.DocumentId))
            .Join(db.Documents, v => v.DocumentId, d => d.Id, (v, d) => new { v, d.LatestVersion })
            .Where(x => x.v.VersionNumber == x.LatestVersion)
            .Select(x => x.v)
            .ToDictionaryAsync(v => v.DocumentId, ct);
    }

    private async Task CheckChildrenReleasedAsync(List<Document> docs, Dictionary<Guid, DocumentVersion> latest, CancellationToken ct)
    {
        var inRequest = docs.Select(d => d.Id).ToHashSet();
        var parentVersionIds = latest.Values.Select(v => v.Id).ToList();
        var children = await (
                from r in db.VersionReferences
                where parentVersionIds.Contains(r.ParentVersionId)
                join pv in db.DocumentVersions on r.ParentVersionId equals pv.Id
                join pd in db.Documents on pv.DocumentId equals pd.Id
                join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                join cd in db.Documents on cv.DocumentId equals cd.Id
                select new { Parent = pd.Number + " " + pd.FileName, cd.Id, cd.Number, cd.FileName, cd.State, ChildVersion = cv.VersionNumber, cd.LatestVersion })
            .ToListAsync(ct);

        // Veraltete Referenz zaehlt auch, wenn das Kind mitfreigegeben wird: freigegeben wuerde sonst ein Stand,
        // den das Elternteil gar nicht zeigt.
        var problems = children
            .Where(c => c.ChildVersion != c.LatestVersion || (!inRequest.Contains(c.Id) && c.State != LifecycleState.Released))
            .Select(c => c.ChildVersion != c.LatestVersion
                ? $"{c.Parent} -> {c.Number} {c.FileName}: referenziert Version {c.ChildVersion}, aktuell ist Version {c.LatestVersion}"
                : $"{c.Parent} -> {c.Number} {c.FileName} ist {Texts.State(c.State)}")
            .Distinct()
            .ToList();
        if (problems.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.ChildrenNotReleased,
                "Baugruppen können nur mit freigegebenen Teilen freigegeben werden. Teile mitfreigeben oder zuerst freigeben.", problems);
        }
    }

    /// <summary>
    /// Zeichnungsregel (E3): Zu jedem freizugebenden Modell muessen seine Zeichnungen freigegeben sein oder mitfreigegeben
    /// werden, und jede Zeichnung muss die aktuelle Modellversion zeigen (sonst ist sie veraltet).
    /// </summary>
    private async Task CheckDrawingsAsync(List<Document> docs, CancellationToken ct)
    {
        var inRequest = docs.Select(d => d.Id).ToHashSet();
        var modelIds = docs.Where(d => d.Kind != DocumentKind.Drawing).Select(d => d.Id).ToList();
        if (modelIds.Count == 0) return;

        // Nur Hauptmodelle: Ein Blech darf vor der Baugruppenzeichnung freigegeben werden, in der es mit drin steckt.
        var links = (await DrawingLinksAsync(db, modelIds, ct)).Where(l => l.Primary);
        var problems = new List<string>();
        foreach (var l in links)
        {
            if (!inRequest.Contains(l.DrawingId) && l.DrawingState != LifecycleState.Released)
            {
                problems.Add($"{l.Model}: Zeichnung {l.Drawing} ist {Texts.State(l.DrawingState)}. Mitfreigeben.");
            }
            if (l.ModelVersion != l.ModelLatest)
            {
                problems.Add($"{l.Model}: Zeichnung {l.Drawing} zeigt Version {l.ModelVersion}, aktuell ist Version {l.ModelLatest}. Zeichnung in Inventor öffnen, speichern und einchecken.");
            }
        }
        if (problems.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.DrawingsNotReleased,
                "Modelle werden nur zusammen mit ihren Zeichnungen freigegeben.", problems.Distinct().ToList());
        }
    }

    /// <summary>
    /// Zeichnungen, deren NEUESTE Version eines der Modelle referenziert (mit referenzierter Modellversion).
    /// <see cref="DrawingLink.Primary"/>: Das Modell ist ein Hauptmodell der Zeichnung, also nicht nur ueber ein anderes
    /// referenziertes Modell enthalten (25031.idw referenziert iam + Bleche; Hauptmodell ist nur die iam).
    /// </summary>
    public static async Task<List<DrawingLink>> DrawingLinksAsync(PdmDbContext db, IReadOnlyCollection<Guid> modelIds, CancellationToken ct)
    {
        var links = await (
                from r in db.VersionReferences
                join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                where modelIds.Contains(cv.DocumentId)
                join md in db.Documents on cv.DocumentId equals md.Id
                join pv in db.DocumentVersions on r.ParentVersionId equals pv.Id
                join pd in db.Documents on pv.DocumentId equals pd.Id
                where pd.Kind == DocumentKind.Drawing && pv.VersionNumber == pd.LatestVersion
                select new { DrawingVersionId = pv.Id, ModelVersionId = cv.Id, Link = new DrawingLink(md.Id, md.Number + " " + md.FileName, cv.VersionNumber, md.LatestVersion,
                    pd.Id, pd.Number + " " + pd.FileName, pd.State, true) })
            .ToListAsync(ct);
        if (links.Count == 0) return [];

        // Alle Modellversionen, die diese Zeichnungsversionen zeigen, und welche davon Kind einer anderen sind
        var drawingVersionIds = links.Select(l => l.DrawingVersionId).Distinct().ToList();
        var shown = await db.VersionReferences.Where(r => drawingVersionIds.Contains(r.ParentVersionId))
            .Select(r => new { r.ParentVersionId, r.ChildVersionId }).ToListAsync(ct);
        var shownIds = shown.Select(s => s.ChildVersionId).Distinct().ToList();
        var nested = await db.VersionReferences.Where(r => shownIds.Contains(r.ParentVersionId) && shownIds.Contains(r.ChildVersionId))
            .Select(r => new { r.ParentVersionId, r.ChildVersionId }).ToListAsync(ct);
        var shownBy = shown.ToLookup(s => s.ParentVersionId, s => s.ChildVersionId);

        return links.Select(l =>
        {
            var inDrawing = shownBy[l.DrawingVersionId].ToHashSet();
            var viaOther = nested.Any(n => n.ChildVersionId == l.ModelVersionId && inDrawing.Contains(n.ParentVersionId));
            return l.Link with { Primary = !viaOther };
        }).ToList();
    }

    /// <summary>Wie <see cref="DrawingLinksAsync"/>, aber von den Zeichnungen aus: die Modelle, die sie zeigen.</summary>
    public static async Task<List<DrawingLink>> DrawingLinksForDrawingsAsync(PdmDbContext db, IReadOnlyCollection<Guid> drawingIds, CancellationToken ct)
    {
        if (drawingIds.Count == 0) return [];
        var modelIds = await (
                from pd in db.Documents
                where drawingIds.Contains(pd.Id)
                join pv in db.DocumentVersions on new { Id = pd.Id, N = pd.LatestVersion } equals new { Id = pv.DocumentId, N = pv.VersionNumber }
                join r in db.VersionReferences on pv.Id equals r.ParentVersionId
                join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                select cv.DocumentId)
            .Distinct().ToListAsync(ct);
        return (await DrawingLinksAsync(db, modelIds, ct)).Where(l => drawingIds.Contains(l.DrawingId)).ToList();
    }
}

public sealed record DrawingLink(Guid ModelId, string Model, int ModelVersion, int ModelLatest, Guid DrawingId, string Drawing, LifecycleState DrawingState, bool Primary);
