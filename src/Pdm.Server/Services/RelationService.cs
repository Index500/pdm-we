using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Beziehungen (Erweiterung E10, Erweiterungsplan §8.4 "Ziele / Quellen"): eine einheitliche Sicht auf alles, worauf ein
/// Objekt verweist (Ziele) und was auf es verweist (Quellen). Die Beziehungen aus den Daten - Referenz, Zeichnung zu
/// Modell, Ableitung, Artikel zu Dokument ("Bauteil-Konstruktion"), Struktur - bleiben in ihren Tabellen und werden hier
/// zusammengefuehrt. Frei gesetzte Verknuepfungen (Datenblatt, Pruefbericht ...) liegen in der Tabelle "relations".
/// </summary>
public sealed class RelationService(PdmDbContext db, DerivativeService derivatives, ArticleService articles, TimeProvider time)
{
    /// <summary>Arten, die der Anwender frei setzen darf. Die anderen entstehen aus den Daten.</summary>
    public static readonly RelationType[] ManualTypes =
        [RelationType.Datasheet, RelationType.TestReport, RelationType.Certificate, RelationType.Calculation, RelationType.Other];

    private IQueryable<Document> Docs() => db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article);

    // ------------------------------------------------------------------ Dokument

    public async Task<RelationsInfo> ForDocumentAsync(Guid id, CancellationToken ct)
    {
        var doc = await Docs().FirstOrDefaultAsync(d => d.Id == id, ct) ?? throw PdmException.NotFound("Dokument nicht gefunden.");
        var targets = new List<RelationInfo>();
        var sources = new List<RelationInfo>();

        // Ziele: Referenzen der neuesten Version (bei Zeichnungen: die gezeigten Modelle)
        var latestId = await db.DocumentVersions.Where(v => v.DocumentId == id && v.VersionNumber == doc.LatestVersion)
            .Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct);
        var refs = await (
                from r in db.VersionReferences
                where r.ParentVersionId == latestId
                join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                select new { cv.DocumentId, cv.VersionNumber })
            .ToListAsync(ct);
        var refDocs = await DocsByIdAsync(refs.Select(r => r.DocumentId), ct);
        var refType = doc.Kind == DocumentKind.Drawing ? RelationType.Drawing : RelationType.Reference;
        foreach (var r in refs.OrderBy(r => refDocs[r.DocumentId].FileName, StringComparer.OrdinalIgnoreCase))
        {
            var child = refDocs[r.DocumentId];
            targets.Add(new RelationInfo(refType, ArticleService.ToDocumentSummary(child), null, null, VersionHint(r.VersionNumber, child.LatestVersion)));
        }

        // Ziele: aktuelle Ableitungen
        foreach (var d in (await derivatives.DerivativesAsync(id, ct)).Where(d => d.Current))
        {
            targets.Add(new RelationInfo(RelationType.Derivative, null, null, d,
                $"Version {d.Version}" + (d.Released ? $", Index {d.Revision}" : " (Entwurf)")));
        }

        // Ziele: freie Verknuepfungen
        targets.AddRange(await ManualTargetsAsync(db.Relations.Where(r => r.SourceDocumentId == id), ct));

        // Quellen: wer verwendet die Datei (neueste Version der Eltern)?
        var parents = await (
                from r in db.VersionReferences
                join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                where cv.DocumentId == id
                join pv in db.DocumentVersions on r.ParentVersionId equals pv.Id
                join pd in db.Documents on pv.DocumentId equals pd.Id
                where pv.VersionNumber == pd.LatestVersion
                select new { ParentId = pd.Id, cv.VersionNumber })
            .ToListAsync(ct);
        var parentDocs = await DocsByIdAsync(parents.Select(p => p.ParentId), ct);
        foreach (var p in parents.OrderBy(p => parentDocs[p.ParentId].FileName, StringComparer.OrdinalIgnoreCase))
        {
            var parent = parentDocs[p.ParentId];
            var type = parent.Kind == DocumentKind.Drawing ? RelationType.Drawing : RelationType.Reference;
            var hint = p.VersionNumber == doc.LatestVersion
                ? $"verwendet Version {p.VersionNumber}"
                : $"verwendet Version {p.VersionNumber}, veraltet (aktuell {doc.LatestVersion})";
            sources.Add(new RelationInfo(type, ArticleService.ToDocumentSummary(parent), null, null, hint));
        }

        // Quellen: der Artikel, den das Dokument beschreibt
        if (doc.ArticleId is { } articleId && await db.Articles.AsNoTracking().Include(a => a.Project).FirstOrDefaultAsync(a => a.Id == articleId, ct) is { } article)
        {
            sources.Add(new RelationInfo(RelationType.Construction, null, ArticleService.ToSummary(article, null), null,
                article.MainDocumentId == doc.Id ? "Hauptdokument des Artikels" : "beschreibt den Artikel"));
        }

        // Quellen: freie Verknuepfungen auf dieses Dokument
        sources.AddRange(await ManualSourcesAsync(id, ct));
        return new RelationsInfo(targets, sources);
    }

    // ------------------------------------------------------------------ Artikel

    public async Task<RelationsInfo> ForArticleAsync(Guid id, CancellationToken ct)
    {
        var article = await db.Articles.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PdmException.NotFound("Artikel nicht gefunden.");
        var targets = new List<RelationInfo>();
        foreach (var d in await Docs().Where(d => d.ArticleId == id).OrderBy(d => d.Number).ToListAsync(ct))
        {
            targets.Add(new RelationInfo(RelationType.Construction, ArticleService.ToDocumentSummary(d), null, null,
                d.Id == article.MainDocumentId ? "Hauptdokument (Bauteil-Konstruktion)" : "beschreibendes Dokument"));
        }
        targets.AddRange(await ManualTargetsAsync(db.Relations.Where(r => r.SourceArticleId == id), ct));

        var sources = (await articles.UsageAsync(id, ct))
            .Select(u => new RelationInfo(RelationType.Structure, u.Assembly, null, null,
                (u.ItemNumber is null ? "" : $"Pos. {u.ItemNumber}, ") + $"Menge {u.Quantity:0.###}"))
            .ToList();
        return new RelationsInfo(targets, sources);
    }

    // ------------------------------------------------------------------ freie Verknuepfungen

    public async Task<RelationInfo> CreateAsync(RelationCreateRequest request, string user, CancellationToken ct)
    {
        if ((request.SourceDocumentId is null) == (request.SourceArticleId is null))
        {
            throw PdmException.BadRequest("Quelle angeben: genau ein Dokument oder ein Artikel.");
        }
        if (!ManualTypes.Contains(request.Type))
        {
            throw PdmException.BadRequest($"„{Texts.Relation(request.Type)}“ entsteht aus den Daten und kann nicht von Hand gesetzt werden.");
        }
        if (request.SourceDocumentId == request.TargetDocumentId) throw PdmException.BadRequest("Ein Dokument kann nicht auf sich selbst verweisen.");
        var target = await Docs().FirstOrDefaultAsync(d => d.Id == request.TargetDocumentId, ct) ?? throw PdmException.NotFound("Zieldokument nicht gefunden.");
        string sourceText;
        if (request.SourceDocumentId is { } sd)
        {
            var source = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == sd, ct) ?? throw PdmException.NotFound("Quelldokument nicht gefunden.");
            sourceText = $"{source.Number} {source.FileName}";
        }
        else
        {
            var source = await db.Articles.AsNoTracking().FirstOrDefaultAsync(a => a.Id == request.SourceArticleId, ct) ?? throw PdmException.NotFound("Artikel nicht gefunden.");
            sourceText = $"Artikel {source.Number} „{source.Name}“";
        }
        if (await db.Relations.AnyAsync(r => r.SourceDocumentId == request.SourceDocumentId && r.SourceArticleId == request.SourceArticleId
                                             && r.TargetDocumentId == request.TargetDocumentId && r.Type == request.Type, ct))
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Duplicate, "Diese Verknüpfung gibt es bereits.");
        }

        var now = time.GetUtcNow().UtcDateTime;
        var relation = new Relation
        {
            Id = Guid.NewGuid(),
            SourceDocumentId = request.SourceDocumentId,
            SourceArticleId = request.SourceArticleId,
            TargetDocumentId = request.TargetDocumentId,
            Type = request.Type,
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim() is var n && n.Length > 512 ? n[..512] : request.Note.Trim(),
            CreatedAtUtc = now,
            CreatedBy = user,
        };
        db.Relations.Add(relation);
        db.AuditEntries.Add(new AuditEntry
        {
            TimestampUtc = now, User = user, Action = "RelationAdded", DocumentId = request.SourceDocumentId ?? request.TargetDocumentId,
            Details = $"{sourceText} → {Texts.Relation(request.Type)}: {target.Number} {target.FileName}",
        });
        await db.SaveChangesAsync(ct);
        return Manual(relation, target);
    }

    public async Task DeleteAsync(Guid id, string user, CancellationToken ct)
    {
        var relation = await db.Relations.Include(r => r.TargetDocument).FirstOrDefaultAsync(r => r.Id == id, ct)
                       ?? throw PdmException.NotFound("Verknüpfung nicht gefunden.");
        db.Relations.Remove(relation);
        db.AuditEntries.Add(new AuditEntry
        {
            TimestampUtc = time.GetUtcNow().UtcDateTime, User = user, Action = "RelationRemoved",
            DocumentId = relation.SourceDocumentId ?? relation.TargetDocumentId,
            Details = $"{Texts.Relation(relation.Type)} gelöst: {relation.TargetDocument?.Number} {relation.TargetDocument?.FileName}",
        });
        await db.SaveChangesAsync(ct);
    }

    private async Task<List<RelationInfo>> ManualTargetsAsync(IQueryable<Relation> query, CancellationToken ct)
    {
        var list = await query.AsNoTracking()
            .Include(r => r.TargetDocument!).ThenInclude(d => d.Project)
            .Include(r => r.TargetDocument!).ThenInclude(d => d.Article)
            .OrderBy(r => r.CreatedAtUtc).ToListAsync(ct);
        return list.Select(r => Manual(r, r.TargetDocument!)).ToList();
    }

    private async Task<List<RelationInfo>> ManualSourcesAsync(Guid documentId, CancellationToken ct)
    {
        var list = await db.Relations.AsNoTracking().Where(r => r.TargetDocumentId == documentId).OrderBy(r => r.CreatedAtUtc).ToListAsync(ct);
        if (list.Count == 0) return [];
        var docs = await DocsByIdAsync(list.Where(r => r.SourceDocumentId is not null).Select(r => r.SourceDocumentId!.Value), ct);
        var articleIds = list.Where(r => r.SourceArticleId is not null).Select(r => r.SourceArticleId!.Value).Distinct().ToList();
        var arts = await db.Articles.AsNoTracking().Include(a => a.Project).Where(a => articleIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        return list.Select(r => new RelationInfo(r.Type,
                r.SourceDocumentId is { } d ? ArticleService.ToDocumentSummary(docs[d]) : null,
                r.SourceArticleId is { } a ? ArticleService.ToSummary(arts[a], null) : null,
                null, null, r.Id, r.Note, r.CreatedBy, r.CreatedAtUtc))
            .ToList();
    }

    private static RelationInfo Manual(Relation r, Document target) =>
        new(r.Type, ArticleService.ToDocumentSummary(target), null, null, null, r.Id, r.Note, r.CreatedBy, r.CreatedAtUtc);

    private async Task<Dictionary<Guid, Document>> DocsByIdAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : await Docs().Where(d => list.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
    }

    private static string VersionHint(int used, int latest) =>
        used == latest ? $"Version {used}" : $"Version {used}, neuere Version {latest} vorhanden";
}
