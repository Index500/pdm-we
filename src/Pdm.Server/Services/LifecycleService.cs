using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

public sealed class LifecycleOptions
{
    /// <summary>Vier-Augen-Prinzip: Wer die letzte Version erstellt hat, darf sie nicht selbst freigeben.</summary>
    public bool FourEyes { get; set; }
}

/// <summary>
/// Freigabe- und Änderungswesen (Konzept §5.3/§5.4):
/// <code>
///  In Arbeit --Submit--> In Prüfung --Release--> Freigegeben --Obsolete--> Ungültig
///      ^                    |                         |
///      +-------Reject-------+                         |
///      +---------------------Revise-------------------+   (neuer Index in Arbeit)
/// </code>
/// Freigeben vergibt den naechsten Index (-, A, B, ... Z, AA ...) und haelt ihn an der freigegebenen Version fest.
/// Eine Baugruppe wird nur freigegeben, wenn alle referenzierten Dokumente freigegeben sind oder mitfreigegeben werden.
/// </summary>
public sealed class LifecycleService(PdmDbContext db, TimeProvider time, Microsoft.Extensions.Options.IOptions<LifecycleOptions> options)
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

        await using var tx = await db.Database.BeginTransactionAsync(ct);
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
            if (request.Action == LifecycleAction.Release)
            {
                doc.Revision = NextRevision(doc.Revision);
                doc.ReleasedBy = user;
                doc.ReleasedAtUtc = now;
                latest[doc.Id].ReleasedRevision = doc.Revision;
                details += $", Index {doc.Revision} (Version {latest[doc.Id].VersionNumber})";
            }
            if (!string.IsNullOrWhiteSpace(request.Comment)) details += $" - {request.Comment}";
            db.AuditEntries.Add(new AuditEntry { TimestampUtc = now, User = user, Action = request.Action.ToString(), DocumentId = doc.Id, Details = details });
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return docs;
    }

    /// <summary>Naechster Index: "-" -> A, A -> B, Z -> AA, AZ -> BA.</summary>
    public static string NextRevision(string current)
    {
        if (string.IsNullOrWhiteSpace(current) || current == "-") return "A";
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

        var problems = children
            .Where(c => !inRequest.Contains(c.Id) && (c.State != LifecycleState.Released || c.ChildVersion != c.LatestVersion))
            .Select(c => c.State != LifecycleState.Released
                ? $"{c.Parent} -> {c.Number} {c.FileName} ist {Texts.State(c.State)}"
                : $"{c.Parent} -> {c.Number} {c.FileName}: referenziert Version {c.ChildVersion}, freigegeben ist Version {c.LatestVersion}")
            .Distinct()
            .ToList();
        if (problems.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.ChildrenNotReleased,
                "Baugruppen können nur mit freigegebenen Teilen freigegeben werden. Teile mitfreigeben oder zuerst freigeben.", problems);
        }
    }
}
