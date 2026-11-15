using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Dokumentsuche: Suchtext, Projekt, Ordner, Status, Art, Klasse, Mappe, „nur ausgecheckt“ und die erweiterten Kriterien
/// (Index, Kunde, Bearbeiter, CAD-System, geaendert von/bis, Bedingungen auf PDM-Felder).
/// Alles ausser den Feldbedingungen laeuft in der Datenbank; Feldwerte entstehen erst im <see cref="FieldService"/>
/// (Projekt, von Hand, Datei) und werden danach im Speicher gefiltert - fuer die Groesse eines Konstruktionsbueros ausreichend.
/// </summary>
public sealed class SearchService(PdmDbContext db, FieldService fields, TimeProvider time)
{
    /// <summary>So viele Kandidaten werden hoechstens auf Feldbedingungen geprueft.</summary>
    public const int MaxCandidates = 5000;

    public async Task<List<DocumentSummary>> SearchAsync(DocumentFilter filter, CancellationToken ct)
    {
        var query = db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article).Include(d => d.Class).AsQueryable();
        if (filter.ProjectId is { } projectId) query = query.Where(d => d.ProjectId == projectId);
        if (filter.State is { } s) query = query.Where(d => d.State == s);
        if (filter.Kind is { } k) query = query.Where(d => d.Kind == k);
        if (filter.ClassId is { } classId) query = query.Where(d => d.ClassId == classId);
        if (filter.CollectionId is { } collectionId) query = query.Where(d => db.CollectionItems.Any(i => i.CollectionId == collectionId && i.DocumentId == d.Id));
        if (filter.LockedOnly) query = query.Where(d => d.LockedBy != null);
        if (!string.IsNullOrWhiteSpace(filter.Query))
        {
            var term = filter.Query.Trim().ToUpperInvariant();
            query = query.Where(d => d.PathKey.Contains(term) || d.Number.Contains(term) || (d.Article != null && d.Article.Number.Contains(term)));
        }
        if (!string.IsNullOrWhiteSpace(filter.Folder))
        {
            var prefix = (Document.NormalizeFolder(filter.Folder) + "/").ToUpperInvariant();
            query = query.Where(d => d.PathKey.StartsWith(prefix));
        }

        var a = filter.Advanced;
        var conditions = a?.Conditions?.Where(c => !string.IsNullOrWhiteSpace(c.Key)).ToList() ?? [];
        if (a is not null) query = Apply(query, a);

        var take = Math.Clamp(filter.Take, 1, 1000);
        var ordered = query.OrderBy(d => d.FolderPath).ThenBy(d => d.FileName);
        List<Document> docs;
        if (conditions.Count == 0)
        {
            docs = await ordered.Take(take).ToListAsync(ct);
        }
        else
        {
            var known = (await fields.DefinitionsAsync(ct)).Select(d => d.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unknown = conditions.Where(c => !known.Contains(c.Key)).Select(c => c.Key).ToList();
            if (unknown.Count > 0) throw PdmException.BadRequest($"Unbekanntes Feld: {string.Join(", ", unknown)}.");
            var candidates = await ordered.Take(MaxCandidates).ToListAsync(ct);
            var values = await fields.ValuesAsync(candidates, ct);
            docs = candidates.Where(d => conditions.All(c => Matches(values.GetValueOrDefault(d.Id)?.GetValueOrDefault(c.Key), c))).Take(take).ToList();
        }

        var hints = await HintService.ComputeAsync(db, fields, docs, ct);                    // E13: ⚠ in der Liste
        return docs.Select(d => ArticleService.ToDocumentSummary(d) with { Hints = hints.GetValueOrDefault(d.Id) }).ToList();
    }

    public async Task<List<DocumentFieldValues>> FieldValuesAsync(FieldValuesRequest request, CancellationToken ct)
    {
        var ids = request.DocumentIds.Distinct().Take(MaxCandidates).ToList();
        var docs = new List<Document>();
        foreach (var chunk in ids.Chunk(500))
        {
            docs.AddRange(await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Class).Where(d => chunk.Contains(d.Id)).ToListAsync(ct));
        }
        var values = await fields.ValuesAsync(docs, ct);
        return ids.Where(values.ContainsKey).Select(id => new DocumentFieldValues(id, values[id])).ToList();
    }

    private IQueryable<Document> Apply(IQueryable<Document> query, SearchCriteria a)
    {
        if (!string.IsNullOrWhiteSpace(a.Revision))
        {
            var rev = a.Revision.Trim().ToUpperInvariant();
            query = query.Where(d => d.Revision.ToUpper() == rev);
        }
        if (!string.IsNullOrWhiteSpace(a.Customer))
        {
            // Projekte sind wenige: im Speicher vergleichen (SQLite kennt bei upper() keine Umlaute)
            var customer = a.Customer.Trim();
            var projectIds = db.Projects.AsNoTracking().Where(p => p.Customer != null).Select(p => new { p.Id, p.Customer }).AsEnumerable()
                .Where(p => p.Customer!.Contains(customer, StringComparison.CurrentCultureIgnoreCase)).Select(p => p.Id).ToList();
            query = query.Where(d => d.ProjectId != null && projectIds.Contains(d.ProjectId.Value));
        }
        if (!string.IsNullOrWhiteSpace(a.User))
        {
            var user = a.User.Trim().ToUpperInvariant();
            query = query.Where(d => d.CreatedBy.ToUpper().Contains(user)
                                     || (d.ReleasedBy != null && d.ReleasedBy.ToUpper().Contains(user))
                                     || (d.LockedBy != null && d.LockedBy.ToUpper().Contains(user))
                                     || db.DocumentVersions.Any(v => v.DocumentId == d.Id && v.VersionNumber == d.LatestVersion && v.CreatedBy.ToUpper().Contains(user)));
        }
        if (a.CadSystem is { } cad) query = query.Where(d => d.CadSystem == cad);

        var from = a.ChangedFrom;
        if (a.ChangedWithinDays is > 0 and var days) from = time.GetUtcNow().UtcDateTime.AddDays(-days);
        if (from is { } f) query = query.Where(d => db.DocumentVersions.Any(v => v.DocumentId == d.Id && v.VersionNumber == d.LatestVersion && v.CreatedAtUtc >= f));
        if (a.ChangedTo is { } t) query = query.Where(d => db.DocumentVersions.Any(v => v.DocumentId == d.Id && v.VersionNumber == d.LatestVersion && v.CreatedAtUtc < t));
        return query;
    }

    public static bool Matches(string? value, FieldCondition c)
    {
        var v = (value ?? "").Trim();
        var x = (c.Value ?? "").Trim();
        return c.Op switch
        {
            FieldOp.Empty => v.Length == 0,
            FieldOp.NotEmpty => v.Length > 0,
            FieldOp.Equals => string.Equals(v, x, StringComparison.OrdinalIgnoreCase),
            FieldOp.StartsWith => v.StartsWith(x, StringComparison.OrdinalIgnoreCase),
            _ => v.Contains(x, StringComparison.OrdinalIgnoreCase),
        };
    }
}
