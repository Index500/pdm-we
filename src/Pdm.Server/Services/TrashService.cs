using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Papierkorb: versehentlich eingecheckte Dokumente wieder loswerden.
///
/// Geloescht werden duerfen nur Dokumente, die nie freigegeben wurden (Status „In Arbeit“, Index „-“). Was einmal
/// freigegeben war, bleibt als Nachweis erhalten und wird ueber „Ungültig“ abgeloest.
///
/// Loeschen legt in den Papierkorb (Abfragefilter blendet aus, Daten bleiben vollstaendig). Wiederherstellen holt
/// zurueck. Erst „Endgültig löschen“ (nur Admin) entfernt die Zeilen; die Inhalte im Tresor bleiben liegen, weil
/// dieselben Inhalte auch zu anderen Dokumenten gehoeren koennen.
/// </summary>
public sealed class TrashService(PdmDbContext db, TimeProvider time)
{
    public async Task<int> DeleteAsync(IReadOnlyList<Guid> documentIds, string user, CancellationToken ct)
    {
        var ids = Distinct(documentIds);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var docs = await db.Documents.Where(d => ids.Contains(d.Id)).ToListAsync(ct);
        var notFound = ids.Count - docs.Count;
        if (notFound > 0) throw PdmException.NotFound($"{notFound} Dokument(e) nicht gefunden.");

        // ---- nur nie Freigegebenes
        var released = await db.DocumentVersions.Where(v => ids.Contains(v.DocumentId) && v.ReleasedRevision != null)
            .Select(v => v.DocumentId).Distinct().ToListAsync(ct);
        var notAllowed = docs.Where(d => d.State != LifecycleState.InWork || d.Revision != "-" || released.Contains(d.Id))
            .Select(d => $"{d.Number} {d.FileName}: {Texts.State(d.State)}{(d.Revision != "-" ? ", Index " + d.Revision : "")}").ToList();
        if (notAllowed.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InvalidTransition,
                "Löschen geht nur bei Dokumenten, die nie freigegeben wurden (In Arbeit, ohne Index). Freigegebenes über „Ungültig“ ablösen.", notAllowed);
        }

        var locked = docs.Where(d => d.LockedBy is not null && !string.Equals(d.LockedBy, user, StringComparison.OrdinalIgnoreCase))
            .Select(d => $"{d.Number} {d.FileName} (ausgecheckt von {d.LockedBy})").ToList();
        if (locked.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Locked, "Von jemand anderem ausgecheckte Dokumente können nicht gelöscht werden.", locked);
        }

        // ---- nicht in einer Baugruppe/Zeichnung verwendet, die bleibt
        var users = await UsersOfAsync(ids, ct);
        if (users.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InUse,
                "Diese Dokumente werden noch verwendet. Die verwendenden Baugruppen/Zeichnungen mit auswählen und zusammen löschen.", users);
        }

        var now = time.GetUtcNow().UtcDateTime;
        foreach (var d in docs)
        {
            d.DeletedAtUtc = now;
            d.DeletedBy = user;
            d.PathKey = Document.TrashPathKey(d.Id);
            d.LockedBy = null;
            d.LockedAtUtc = null;
            db.AuditEntries.Add(new AuditEntry { TimestampUtc = now, User = user, Action = "Delete", DocumentId = d.Id, Details = $"{d.Number} {d.FolderPath}/{d.FileName} in den Papierkorb" });
        }
        var articles = await db.Articles.Where(a => a.MainDocumentId != null && ids.Contains(a.MainDocumentId.Value)).ToListAsync(ct);
        foreach (var a in articles) a.DeletedAtUtc = now;

        // wartende Ableitungen brauchen nicht mehr zu laufen
        await db.Jobs.Where(j => ids.Contains(j.DocumentId) && j.Status == JobStatus.Queued)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, JobStatus.Canceled), ct);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return docs.Count;
    }

    public async Task<List<TrashEntry>> ListAsync(CancellationToken ct)
    {
        var docs = await db.Documents.IgnoreQueryFilters().AsNoTracking().Include(d => d.Project)
            .Where(d => d.DeletedAtUtc != null).OrderByDescending(d => d.DeletedAtUtc).ThenBy(d => d.Number).ToListAsync(ct);
        return docs.Select(d => new TrashEntry(d.Id, d.Number, d.FolderPath, d.FileName, d.Kind, d.Project?.Number, d.LatestVersion,
            d.DeletedAtUtc!.Value, d.DeletedBy ?? "")).ToList();
    }

    public async Task<int> RestoreAsync(IReadOnlyList<Guid> documentIds, string user, CancellationToken ct)
    {
        var ids = Distinct(documentIds);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var docs = await TrashedAsync(ids, ct);

        // ---- Pfad inzwischen neu belegt (dieselbe Datei wurde nach dem Loeschen wieder eingecheckt)?
        var keys = docs.ToDictionary(d => d.Id, d => Document.MakePathKey(d.FolderPath, d.FileName));
        var keyList = keys.Values.ToList();
        var taken = await db.Documents.Where(d => keyList.Contains(d.PathKey)).Select(d => new { d.PathKey, d.Number }).ToListAsync(ct);
        var clash = docs.Where(d => taken.Any(t => t.PathKey == keys[d.Id]))
            .Select(d => $"{d.Number} {d.FolderPath}/{d.FileName}: inzwischen neu eingecheckt als {taken.First(t => t.PathKey == keys[d.Id]).Number}").ToList();
        if (clash.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Duplicate,
                "Dieselbe Datei ist inzwischen wieder im PDM. Wiederherstellen würde sie doppelt anlegen.", clash);
        }

        // ---- verwendete Teile muessen mitkommen
        var missing = await MissingChildrenAsync(ids, ct);
        if (missing.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InUse,
                "Diese Dokumente verwenden Teile, die ebenfalls im Papierkorb liegen. Die Teile mit auswählen und zusammen wiederherstellen.", missing);
        }

        var now = time.GetUtcNow().UtcDateTime;
        foreach (var d in docs)
        {
            d.DeletedAtUtc = null;
            d.DeletedBy = null;
            d.PathKey = keys[d.Id];
            db.AuditEntries.Add(new AuditEntry { TimestampUtc = now, User = user, Action = "Restore", DocumentId = d.Id, Details = $"{d.Number} aus dem Papierkorb wiederhergestellt" });
        }
        var articles = await db.Articles.IgnoreQueryFilters()
            .Where(a => a.DeletedAtUtc != null && a.MainDocumentId != null && ids.Contains(a.MainDocumentId.Value)).ToListAsync(ct);
        foreach (var a in articles) a.DeletedAtUtc = null;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return docs.Count;
    }

    /// <summary>Endgueltig entfernen (nur aus dem Papierkorb). Das Protokoll bleibt.</summary>
    public async Task<int> PurgeAsync(IReadOnlyList<Guid> documentIds, string user, CancellationToken ct)
    {
        var ids = Distinct(documentIds);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var docs = await TrashedAsync(ids, ct);

        // Verweise aus anderen Dokumenten (auch aus dem Papierkorb) blockieren - sonst zerbricht deren Struktur
        var versionIds = await db.DocumentVersions.Where(v => ids.Contains(v.DocumentId)).Select(v => v.Id).ToListAsync(ct);
        var referencing = await db.VersionReferences.Where(r => versionIds.Contains(r.ChildVersionId) && !versionIds.Contains(r.ParentVersionId))
            .Select(r => r.ParentVersion!.DocumentId)
            .Union(db.StructureItems.Where(s => s.ChildDocumentId != null && ids.Contains(s.ChildDocumentId.Value) && !versionIds.Contains(s.ParentVersionId))
                .Join(db.DocumentVersions, s => s.ParentVersionId, v => v.Id, (s, v) => v.DocumentId))
            .Distinct().ToListAsync(ct);
        if (referencing.Count > 0)
        {
            var names = await db.Documents.IgnoreQueryFilters().Where(d => referencing.Contains(d.Id))
                .Select(d => d.Number + " " + d.FileName + (d.DeletedAtUtc != null ? " (im Papierkorb)" : "")).ToListAsync(ct);
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InUse,
                "Diese Dokumente werden noch von anderen verwendet. Die verwendenden mit auswählen.", names);
        }

        var articleIds = await db.Articles.IgnoreQueryFilters().Where(a => a.MainDocumentId != null && ids.Contains(a.MainDocumentId.Value))
            .Select(a => a.Id).ToListAsync(ct);

        await db.Issues.Where(i => ids.Contains(i.DocumentId)).ExecuteDeleteAsync(ct);
        await db.Jobs.Where(j => ids.Contains(j.DocumentId)).ExecuteDeleteAsync(ct);
        await db.Derivatives.Where(d => ids.Contains(d.DocumentId)).ExecuteDeleteAsync(ct);
        await db.Relations.Where(r => ids.Contains(r.TargetDocumentId)
                || (r.SourceDocumentId != null && ids.Contains(r.SourceDocumentId.Value))
                || (r.SourceArticleId != null && articleIds.Contains(r.SourceArticleId.Value)))
            .ExecuteDeleteAsync(ct);
        await db.TaskDocuments.Where(t => ids.Contains(t.DocumentId)).ExecuteDeleteAsync(ct);
        await db.PackageItems.Where(p => ids.Contains(p.DocumentId)).ExecuteDeleteAsync(ct);
        await db.CollectionItems.Where(c => ids.Contains(c.DocumentId)).ExecuteDeleteAsync(ct);
        await db.StructureItems.Where(s => versionIds.Contains(s.ParentVersionId)).ExecuteDeleteAsync(ct);
        await db.VersionReferences.Where(r => versionIds.Contains(r.ParentVersionId)).ExecuteDeleteAsync(ct);
        await db.DocumentSheets.Where(s => versionIds.Contains(s.DocumentVersionId)).ExecuteDeleteAsync(ct);
        await db.DocumentVersions.Where(v => ids.Contains(v.DocumentId)).ExecuteDeleteAsync(ct);
        await db.ErpOutbox.Where(e => articleIds.Contains(e.ArticleId)).ExecuteDeleteAsync(ct);
        await db.Documents.IgnoreQueryFilters().Where(d => ids.Contains(d.Id)).ExecuteDeleteAsync(ct);
        await db.Articles.IgnoreQueryFilters().Where(a => articleIds.Contains(a.Id)).ExecuteDeleteAsync(ct);

        var now = time.GetUtcNow().UtcDateTime;
        foreach (var d in docs)
        {
            db.AuditEntries.Add(new AuditEntry { TimestampUtc = now, User = user, Action = "Purge", DocumentId = d.Id, Details = $"{d.Number} {d.FolderPath}/{d.FileName} endgültig gelöscht" });
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return docs.Count;
    }

    // ------------------------------------------------------------------ Hilfen

    private static List<Guid> Distinct(IReadOnlyList<Guid>? ids)
    {
        var list = ids?.Distinct().ToList() ?? [];
        if (list.Count == 0) throw PdmException.BadRequest("Keine Dokumente angegeben.");
        return list;
    }

    private async Task<List<Document>> TrashedAsync(List<Guid> ids, CancellationToken ct)
    {
        var docs = await db.Documents.IgnoreQueryFilters().Where(d => ids.Contains(d.Id) && d.DeletedAtUtc != null).ToListAsync(ct);
        var notFound = ids.Count - docs.Count;
        if (notFound > 0) throw PdmException.NotFound($"{notFound} Dokument(e) nicht im Papierkorb.");
        return docs;
    }

    /// <summary>Aktive Dokumente (ausser den genannten), die eines der Dokumente referenzieren oder in ihrer Struktur haben.</summary>
    private async Task<List<string>> UsersOfAsync(List<Guid> ids, CancellationToken ct)
    {
        var versionIds = db.DocumentVersions.Where(v => ids.Contains(v.DocumentId)).Select(v => v.Id);
        var parentDocs = await db.VersionReferences.Where(r => versionIds.Contains(r.ChildVersionId))
            .Join(db.DocumentVersions, r => r.ParentVersionId, v => v.Id, (r, v) => v.DocumentId)
            .Union(db.StructureItems.Where(s => s.ChildDocumentId != null && ids.Contains(s.ChildDocumentId.Value))
                .Join(db.DocumentVersions, s => s.ParentVersionId, v => v.Id, (s, v) => v.DocumentId))
            .Distinct().ToListAsync(ct);
        parentDocs.RemoveAll(ids.Contains);
        if (parentDocs.Count == 0) return [];
        return await db.Documents.Where(d => parentDocs.Contains(d.Id)).OrderBy(d => d.Number)
            .Select(d => $"verwendet in {d.Number} {d.FileName}").ToListAsync(ct);
    }

    /// <summary>Dokumente im Papierkorb (ausser den genannten), die eines der Dokumente referenziert oder in seiner Struktur hat.</summary>
    private async Task<List<string>> MissingChildrenAsync(List<Guid> ids, CancellationToken ct)
    {
        var versionIds = db.DocumentVersions.Where(v => ids.Contains(v.DocumentId)).Select(v => v.Id);
        var childDocs = await db.VersionReferences.Where(r => versionIds.Contains(r.ParentVersionId))
            .Join(db.DocumentVersions, r => r.ChildVersionId, v => v.Id, (r, v) => v.DocumentId)
            .Union(db.StructureItems.Where(s => versionIds.Contains(s.ParentVersionId) && s.ChildDocumentId != null).Select(s => s.ChildDocumentId!.Value))
            .Distinct().ToListAsync(ct);
        childDocs.RemoveAll(ids.Contains);
        if (childDocs.Count == 0) return [];
        return await db.Documents.IgnoreQueryFilters().Where(d => childDocs.Contains(d.Id) && d.DeletedAtUtc != null).OrderBy(d => d.Number)
            .Select(d => $"braucht {d.Number} {d.FileName}").ToListAsync(ct);
    }
}
