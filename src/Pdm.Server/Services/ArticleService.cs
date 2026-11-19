using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Artikelstamm (Erweiterung E8, Erweiterungsplan §8.4). Artikel entstehen automatisch: Jedes Inventor-Bauteil und jede
/// Baugruppe beschreibt genau einen Artikel (Hauptdokument). Niemand legt Artikel doppelt von Hand an.
/// Status und Index des Artikels folgen dem Hauptdokument (<see cref="FollowDocuments"/>).
/// </summary>
public sealed class ArticleService(PdmDbContext db, NumberService numbers, TimeProvider time, ILogger<ArticleService> log)
{
    /// <summary>Dateieigenschaften, aus denen Benennung und Sachnummer kommen (Inventor-iProperties, Vorlagen von W+E).</summary>
    private static readonly string[] NameProperties = LibraryParts.NameProperties;
    private const string PartNumberProperty = LibraryParts.PartNumberProperty;

    /// <summary>Revision von Bibliotheksartikeln: Sie haben keinen eigenen Index, sondern sind direkt freigegeben.</summary>
    public const string LibraryRevision = "-";

    private readonly Dictionary<string, Article> _library = new(StringComparer.Ordinal);

    public static bool DescribesArticle(Document doc) =>
        doc.CadSystem == CadSystem.Inventor && doc.Kind is DocumentKind.Part or DocumentKind.Assembly;

    /// <summary>
    /// Beim Check-in (in dessen Transaktion, ohne Speichern): fehlende Artikel anlegen, Sachnummer aus der neuen Version
    /// uebernehmen. Die Benennung kommt nur beim Anlegen aus der Datei, danach wird sie im PDM gepflegt.
    /// </summary>
    public async Task SyncAsync(IEnumerable<(Document Doc, DocumentVersion Version, bool NewVersion)> files, string user, CancellationToken ct)
    {
        _library.Clear();       // bei Wiederholung des Check-ins (Konflikt) ist der Change-Tracker leer
        var list = files.Where(f => DescribesArticle(f.Doc)).ToList();
        if (list.Count == 0) return;
        var articleIds = list.Where(f => f.Doc.ArticleId is not null).Select(f => f.Doc.ArticleId!.Value).Distinct().ToList();
        var existing = await db.Articles.Where(a => articleIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var (doc, version, newVersion) in list)
        {
            if (doc.ArticleId is { } id && existing.TryGetValue(id, out var article))
            {
                if (newVersion && PartNumber(version) is { } partNumber)
                {
                    await ClaimPartNumberAsync(partNumber, article, doc, user, ct);
                    article.PartNumber = partNumber;
                }
                article.ProjectId ??= doc.ProjectId;
                continue;
            }
            // Eine Datei mit eigener Bauteilnummer aus dem EN-Kreis ist nie ein Bibliotheksteil, auch wenn die
            // Stuecklistenstruktur "Kaufteil" sagt: Sie ist im PDM gefuehrt und hat ihren eigenen Artikel.
            if (OwnPartNumber(doc, version) is null && LibraryParts.FromProperties(doc.FileName, version.Properties) is { } part)
            {
                // Normteil/Kaufteil im Auftragsordner (z. B. 03_Normteile): gemeinsamer Bibliotheksartikel statt eigener Nummer je Datei
                doc.ArticleId = (await LibraryArticleAsync(part, user, ct)).Id;
                continue;
            }
            var created = Create(doc, version, await numbers.ReserveInTransactionAsync(NumberService.ArticleKey, ct), user, now);
            await ClaimPartNumberAsync(PartNumber(version), created, doc, user, ct);
        }
    }

    /// <summary>
    /// Bibliotheksartikel (Normteil, Kaufteil; Entscheidung 10) zum Schluessel finden oder anlegen - in der laufenden
    /// Transaktion, ohne Speichern. Er hat kein Hauptdokument und ist direkt freigegeben.
    /// </summary>
    public async Task<Article> LibraryArticleAsync(LibraryPart part, string user, CancellationToken ct)
    {
        var key = LibraryParts.NormalizeKey(part.Key);
        if (key.Length == 0) throw PdmException.BadRequest("Bibliotheksteil ohne Schlüssel.");
        if (_library.TryGetValue(key, out var article)) return article;
        // Eine Datei mit Bauteilnummer aus dem EN-Kreis ist kein Bibliotheksteil: Liegt sie ausserhalb des
        // Arbeitsbereichs (anderer Auftragsordner), meldet der Check-in sie als solches - gemeint ist aber der
        // Artikel, dem diese Nummer gehoert. Die Position haengt damit am richtigen Artikel statt an einem Platzhalter.
        if (await PdmArticleAsync(key, ct) is { } owner) return _library[key] = owner;
        article = db.Articles.Local.FirstOrDefault(a => a.LibraryKey == key)
                  ?? await db.Articles.FirstOrDefaultAsync(a => a.LibraryKey == key, ct);
        if (article is null)
        {
            var now = time.GetUtcNow().UtcDateTime;
            article = new Article
            {
                Id = Guid.NewGuid(),
                Number = await numbers.ReserveInTransactionAsync(NumberService.ArticleKey, ct),
                Kind = part.Kind,
                Name = Limit(string.IsNullOrWhiteSpace(part.Name) ? part.Key.Trim() : part.Name.Trim(), 256),
                PartNumber = Trimmed(part.PartNumber, 128),
                StandardDesignation = Trimmed(part.StandardDesignation, 256),
                State = LifecycleState.Released,
                Revision = LibraryRevision,
                LibraryKey = Limit(key, 256),
                CreatedAtUtc = now,
                CreatedBy = user,
                ReleasedAtUtc = now,
                ReleasedBy = user,
            };
            db.Articles.Add(article);
            db.AuditEntries.Add(new AuditEntry
            {
                TimestampUtc = now, User = user, Action = "ArticleCreated",
                Details = $"Artikel {article.Number} „{article.Name}“ ({article.Kind}) aus der Bibliothek: {part.Key}",
            });
        }
        _library[key] = article;
        return article;
    }

    /// <summary>
    /// Artikel eines HiCAD-Szenenteils (Entscheidung 15) zur Position finden oder anlegen - in der laufenden Transaktion.
    /// Benennung beim Anlegen aus dem CAD (danach im PDM gepflegt), Sachnummer und Werkstoff bei jedem Check-in aus dem CAD.
    /// Status, Index und Projekt folgen der Szene.
    /// </summary>
    public async Task<Article> ScenePartArticleAsync(Document scene, ScenePart part, string user, CancellationToken ct)
    {
        var position = part.Position.Trim();
        var cacheKey = scene.Id + "|" + position;
        if (_library.TryGetValue(cacheKey, out var article)) return article;
        article = db.Articles.Local.FirstOrDefault(a => a.MainDocumentId == scene.Id && a.ScenePosition == position)
                  ?? await db.Articles.FirstOrDefaultAsync(a => a.MainDocumentId == scene.Id && a.ScenePosition == position, ct);
        var now = time.GetUtcNow().UtcDateTime;
        if (article is null)
        {
            article = new Article
            {
                Id = Guid.NewGuid(),
                Number = await numbers.ReserveInTransactionAsync(NumberService.ArticleKey, ct),
                Kind = part.Kind,
                Name = Limit(string.IsNullOrWhiteSpace(part.Name) ? "Position " + position : part.Name.Trim(), 256),
                State = scene.State,
                Revision = scene.Revision,
                ProjectId = scene.ProjectId,
                MainDocumentId = scene.Id,
                ScenePosition = Limit(position, 32),
                CreatedAtUtc = now,
                CreatedBy = user,
                ReleasedAtUtc = scene.ReleasedAtUtc,
                ReleasedBy = scene.ReleasedBy,
            };
            db.Articles.Add(article);
            db.AuditEntries.Add(new AuditEntry
            {
                TimestampUtc = now, User = user, Action = "ArticleCreated", DocumentId = scene.Id,
                Details = $"Artikel {article.Number} „{article.Name}“ ({article.Kind}) zu {scene.Number} {scene.FileName}, Position {position}",
            });
        }
        article.PartNumber = Trimmed(part.PartNumber, 128) ?? article.PartNumber;
        article.Material = Trimmed(part.Material, 128);
        article.ProjectId ??= scene.ProjectId;
        _library[cacheKey] = article;
        return article;
    }

    /// <summary>Bauteilnummer aus dem EN-Kreis, die zu dieser Datei selbst gehoert (Dateiname oder Sachnummer), sonst null.</summary>
    private static string? OwnPartNumber(Document doc, DocumentVersion version) =>
        PartNumbers.FromFileName(doc.FileName) ?? PartNumbers.FromFileName(PartNumber(version));

    /// <summary>Artikel, dem eine Bauteilnummer aus dem EN-Kreis gehoert (nie ein Bibliotheksartikel); null = noch keiner.</summary>
    private async Task<Article?> PdmArticleAsync(string? partNumber, CancellationToken ct)
    {
        if (PartNumbers.FromFileName(partNumber) is not { } number) return null;
        var owner = db.Articles.Local.FirstOrDefault(a => a.PartNumber == number && a.LibraryKey == null)
                    ?? await db.Articles.FirstOrDefaultAsync(a => a.PartNumber == number && a.LibraryKey == null, ct);
        if (owner is not null) return owner;
        // Sachnummer in der Datei verlorengegangen: ueber das Dokument gehen, das so heisst
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.ArticleId != null && d.FileName == number + ".ipt", ct)
                  ?? await db.Documents.FirstOrDefaultAsync(d => d.ArticleId != null && d.FileName == number + ".iam", ct);
        return doc is null ? null : await db.Articles.FirstOrDefaultAsync(a => a.Id == doc.ArticleId, ct);
    }

    /// <summary>
    /// Eine Bauteilnummer aus dem EN-Kreis gehoert zu genau einem Artikel: Der Nummernkreis vergibt sie nur einmal, und
    /// hier wird abgelehnt, was sie ein zweites Mal ins PDM bringen wuerde (z. B. eine Kopie mit unveraenderter Nummer).
    /// Einen Bibliotheksartikel, der die Nummer an sich gezogen hat, raeumt der Check-in dabei auf (siehe
    /// <see cref="MergeStrayAsync"/>). Nummern ausserhalb des Kreises (alte Klartextnamen, Normbezeichnungen) bleiben unberuehrt.
    /// </summary>
    private async Task ClaimPartNumberAsync(string? partNumber, Article owner, Document doc, string user, CancellationToken ct)
    {
        if (PartNumbers.FromFileName(partNumber) is not { } number) return;
        var others = db.Articles.Local.Where(a => (a.PartNumber == number || a.LibraryKey == number) && a.Id != owner.Id).ToList();
        others.AddRange(await db.Articles.Where(a => (a.PartNumber == number || a.LibraryKey == number) && a.Id != owner.Id).ToListAsync(ct));
        foreach (var other in others.DistinctBy(a => a.Id))
        {
            if (other.LibraryKey == number && await MergeStrayAsync(other, owner, doc, user, ct)) continue;
            throw PdmException.BadRequest(
                $"Die Bauteilnummer {number} ist schon vergeben (Artikel {other.Number} „{other.Name}“). " +
                $"„{doc.FileName}“ braucht eine eigene Nummer – im Inventor-Add-in über „Neu mit PDM-Nummer“ bzw. „Kopieren …“.");
        }
    }

    /// <summary>
    /// Bibliotheksartikel, der eine PDM-Bauteilnummer an sich gezogen hat, auf den richtigen Artikel umhaengen: Seine
    /// Positionen in Strukturen zeigen danach dorthin, der Platzhalter verschwindet. So etwas entstand, wenn eine Datei
    /// mit EN-Nummer aus einem anderen Arbeitsbereich heraus referenziert wurde (vor Version 0.63.0). Haengt noch mehr
    /// daran (Dokument, ERP-Uebergabe, Verknuepfung), bleibt der Artikel stehen und gibt nur die Nummer ab.
    /// </summary>
    private async Task<bool> MergeStrayAsync(Article stray, Article owner, Document doc, string user, CancellationToken ct)
    {
        if (stray.MainDocumentId is not null) return false;
        var items = await db.StructureItems.Where(s => s.ChildArticleId == stray.Id).ToListAsync(ct);
        foreach (var item in items) item.ChildArticleId = owner.Id;
        var busy = await db.Documents.AnyAsync(d => d.ArticleId == stray.Id, ct)
                   || await db.ErpOutbox.AnyAsync(e => e.ArticleId == stray.Id, ct)
                   || await db.Relations.AnyAsync(r => r.SourceArticleId == stray.Id, ct);
        var details = $"Artikel {stray.Number} „{stray.Name}“ (Bibliothek, Bauteilnummer {stray.PartNumber}) gehört zu "
                      + $"{owner.Number} {doc.FileName}: {items.Count} Position(en) umgehängt, "
                      + (busy ? "Artikel bleibt ohne Bauteilnummer stehen." : "Artikel entfernt.");
        if (busy) stray.PartNumber = null;
        else db.Articles.Remove(stray);
        db.AuditEntries.Add(new AuditEntry
        {
            TimestampUtc = time.GetUtcNow().UtcDateTime, User = user, Action = "ArticleMerged", DocumentId = doc.Id, Details = details,
        });
        log.LogInformation("{Details}", details);
        return true;
    }

    private static string Limit(string s, int max) => s.Length <= max ? s : s.Substring(0, max);

    private static string? Trimmed(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : Limit(s!.Trim(), max);

    private Article Create(Document doc, DocumentVersion? version, string number, string user, DateTime now)
    {
        var article = new Article
        {
            Id = Guid.NewGuid(),
            Number = number,
            Kind = doc.Kind == DocumentKind.Assembly ? ArticleKind.Assembly : ArticleKind.Part,
            Name = Name(doc, version),
            PartNumber = version is null ? null : PartNumber(version),
            // Content-Center-Profil, das gefertigt wird (z. B. Rohr auf Laenge): eigenes Teil, Normbezeichnung = Sachnummer
            StandardDesignation = version is not null && version.Properties.ContainsKey(PdmPropertyNames.ContentFamily) ? PartNumber(version) : null,
            State = doc.State,
            Revision = doc.Revision,
            ProjectId = doc.ProjectId,
            MainDocumentId = doc.Id,
            CreatedAtUtc = now,
            CreatedBy = user,
            ReleasedAtUtc = doc.ReleasedAtUtc,
            ReleasedBy = doc.ReleasedBy,
        };
        db.Articles.Add(article);
        doc.ArticleId = article.Id;
        db.AuditEntries.Add(new AuditEntry
        {
            TimestampUtc = now, User = user, Action = "ArticleCreated", DocumentId = doc.Id,
            Details = $"Artikel {article.Number} „{article.Name}“ ({article.Kind}) zu {doc.Number} {doc.FileName}",
        });
        return article;
    }

    private static string Name(Document doc, DocumentVersion? v) =>
        (v is null ? null : NameProperties.Select(p => v.Properties.GetValueOrDefault(p)).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)))?.Trim()
        ?? Path.GetFileNameWithoutExtension(doc.FileName);

    private static string? PartNumber(DocumentVersion v) =>
        v.Properties.TryGetValue(PartNumberProperty, out var pn) && !string.IsNullOrWhiteSpace(pn) ? pn.Trim() : null;

    /// <summary>
    /// Bestand nachziehen (beim Serverstart): Inventor-Modelle, die vor E8 eingecheckt wurden, bekommen ihren Artikel.
    /// Status und Index werden vom Dokument uebernommen.
    /// </summary>
    public async Task<int> BackfillAsync(CancellationToken ct)
    {
        var docs = await db.Documents
            .Where(d => d.ArticleId == null && d.CadSystem == CadSystem.Inventor && (d.Kind == DocumentKind.Part || d.Kind == DocumentKind.Assembly))
            .ToListAsync(ct);
        if (docs.Count == 0) return 0;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var ids = docs.Select(d => d.Id).ToList();
        var latest = await db.DocumentVersions.Where(v => ids.Contains(v.DocumentId))
            .Join(db.Documents, v => v.DocumentId, d => d.Id, (v, d) => new { v, d.LatestVersion })
            .Where(x => x.v.VersionNumber == x.LatestVersion).Select(x => x.v)
            .ToDictionaryAsync(v => v.DocumentId, ct);
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var doc in docs.OrderBy(d => d.Number, StringComparer.Ordinal))
        {
            var version = latest.GetValueOrDefault(doc.Id);
            if (version is not null && LibraryParts.FromProperties(doc.FileName, version.Properties) is { } part)
            {
                doc.ArticleId = (await LibraryArticleAsync(part, "PDM (Bestand)", ct)).Id;
                continue;
            }
            Create(doc, version, await numbers.ReserveInTransactionAsync(NumberService.ArticleKey, ct), "PDM (Bestand)", now);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        log.LogInformation("Artikelstamm: {Count} Artikel für vorhandene Modelle angelegt", docs.Count);
        return docs.Count;
    }

    /// <summary>Status, Index und Freigabe des Artikels folgen seinem Hauptdokument (Aufruf in der Freigabe-Transaktion).</summary>
    public async Task FollowDocuments(IEnumerable<Document> docs, CancellationToken ct)
    {
        // auch Dokumente ohne eigenen Artikel: eine HiCAD-Szene ist Hauptdokument ihrer Szenenteil-Artikel (Entscheidung 15)
        var main = docs.GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.First());
        if (main.Count == 0) return;
        var mainIds = main.Keys.ToList();
        var articles = await db.Articles.Where(a => a.MainDocumentId != null && mainIds.Contains(a.MainDocumentId.Value)).ToListAsync(ct);
        foreach (var a in articles)
        {
            var doc = main[a.MainDocumentId!.Value];
            a.State = doc.State;
            a.Revision = doc.Revision;
            a.ReleasedAtUtc = doc.ReleasedAtUtc;
            a.ReleasedBy = doc.ReleasedBy;
        }
    }

    // ------------------------------------------------------------------ Abfragen und Pflege

    public async Task<List<ArticleSummary>> SearchAsync(string? q, Guid? projectId, int take, CancellationToken ct)
    {
        var query = db.Articles.AsNoTracking().Include(a => a.Project).AsQueryable();
        if (projectId is not null) query = query.Where(a => a.ProjectId == projectId);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToUpperInvariant();
            query = query.Where(a => a.Number.ToUpper().Contains(term) || a.Name.ToUpper().Contains(term)
                                     || (a.PartNumber != null && a.PartNumber.ToUpper().Contains(term))
                                     || (a.StandardDesignation != null && a.StandardDesignation.ToUpper().Contains(term)));
        }
        var articles = await query.OrderBy(a => a.Number).Take(Math.Clamp(take, 1, 1000)).ToListAsync(ct);
        var mainIds = articles.Where(a => a.MainDocumentId != null).Select(a => a.MainDocumentId!.Value).ToList();
        var mains = await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article)
            .Where(d => mainIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        return articles.Select(a => ToSummary(a, a.MainDocumentId is { } m && mains.TryGetValue(m, out var d) ? d : null)).ToList();
    }

    public async Task<ArticleDetail> DetailAsync(Guid id, CancellationToken ct)
    {
        var article = await db.Articles.AsNoTracking().Include(a => a.Project).FirstOrDefaultAsync(a => a.Id == id, ct)
                      ?? throw PdmException.NotFound("Artikel nicht gefunden.");
        var docs = await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article)
            .Where(d => d.ArticleId == id).OrderBy(d => d.Number).ToListAsync(ct);
        var drawings = new List<Document>();
        if (article.MainDocumentId is { } main)
        {
            var links = await LifecycleService.DrawingLinksAsync(db, [main], ct);
            var drawingIds = links.Where(l => l.Primary).Select(l => l.DrawingId).Distinct().ToList();
            drawings = await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article)
                .Where(d => drawingIds.Contains(d.Id)).OrderBy(d => d.Number).ToListAsync(ct);
        }
        return new ArticleDetail(ToSummary(article, docs.FirstOrDefault(d => d.Id == article.MainDocumentId)),
            docs.Select(ToDocumentSummary).ToList(), drawings.Select(ToDocumentSummary).ToList(), await UsageAsync(id, ct));
    }

    /// <summary>Verwendung (E9): Baugruppen, deren NEUESTE Version den Artikel enthaelt - direkt oder ueber ein Dokument des Artikels.</summary>
    public async Task<List<ArticleUsage>> UsageAsync(Guid articleId, CancellationToken ct)
    {
        var hits = await (
                from s in db.StructureItems
                join v in db.DocumentVersions on s.ParentVersionId equals v.Id
                join d in db.Documents on v.DocumentId equals d.Id
                where v.VersionNumber == d.LatestVersion
                      && (s.ChildArticleId == articleId || (s.ChildDocument != null && s.ChildDocument.ArticleId == articleId))
                select new { ParentId = d.Id, s.ItemNumber, s.Quantity, s.Occurrences })
            .AsNoTracking().ToListAsync(ct);
        if (hits.Count == 0) return [];
        var parentIds = hits.Select(h => h.ParentId).Distinct().ToList();
        var parents = await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article)
            .Where(d => parentIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        return hits.GroupBy(h => h.ParentId)
            .Select(g => new ArticleUsage(ToDocumentSummary(parents[g.Key]), parents[g.Key].Article?.Number,
                g.Select(h => h.ItemNumber).FirstOrDefault(n => n is not null),
                g.Sum(h => h.Quantity ?? h.Occurrences)))
            .OrderBy(u => u.Assembly.Number, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<ArticleSummary> UpdateAsync(Guid id, ArticleSaveRequest request, string user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) throw PdmException.BadRequest("Die Benennung darf nicht leer sein.");
        var article = await db.Articles.Include(a => a.Project).FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PdmException.NotFound("Artikel nicht gefunden.");
        if (article.MainDocumentId is not null && article.State != LifecycleState.InWork)     // Bibliotheksartikel bleiben pflegbar
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.NotEditable,
                $"Artikel {article.Number} ist {Texts.State(article.State)} (Index {article.Revision}). Zum Ändern zuerst einen neuen Index anlegen.");
        }
        var before = $"„{article.Name}“, {article.Kind}";
        article.Name = request.Name.Trim();
        article.Kind = request.Kind;
        article.StandardDesignation = string.IsNullOrWhiteSpace(request.StandardDesignation) ? null : request.StandardDesignation.Trim();
        // 0.64.0: Die Benennung gibt es nur einmal - das Hauptdokument fuehrt sie als Feld mit (Gegenrichtung in FieldService.SetAsync)
        var alsoField = "";
        if (article.MainDocumentId is { } mainId && await db.Documents.FirstOrDefaultAsync(d => d.Id == mainId, ct) is { } mainDoc
            && mainDoc.Fields.GetValueOrDefault(FieldKeys.Benennung) != article.Name)
        {
            mainDoc.Fields = new Dictionary<string, string>(mainDoc.Fields) { [FieldKeys.Benennung] = article.Name };
            alsoField = $"; Feld „Inhalt / Benennung“ von {mainDoc.Number} mitgezogen";
        }
        db.AuditEntries.Add(new AuditEntry
        {
            TimestampUtc = time.GetUtcNow().UtcDateTime, User = user, Action = "ArticleChanged", DocumentId = article.MainDocumentId,
            Details = $"Artikel {article.Number}: {before} → „{article.Name}“, {article.Kind}{alsoField}",
        });
        await db.SaveChangesAsync(ct);
        var main = article.MainDocumentId is { } m
            ? await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article).FirstOrDefaultAsync(d => d.Id == m, ct)
            : null;
        return ToSummary(article, main);
    }

    public static ArticleSummary ToSummary(Article a, Document? main) =>
        new(a.Id, a.Number, a.Kind, a.Name, a.PartNumber, a.StandardDesignation, a.State, a.Revision, a.ProjectId, a.Project?.Number,
            main is null ? null : ToDocumentSummary(main));

    public static DocumentSummary ToDocumentSummary(Document d) =>
        new(d.Id, d.Number, d.FolderPath, d.FileName, d.CadSystem, d.Kind, d.State, d.Revision, d.LatestVersion, d.LockedBy,
            d.ProjectId, d.Project?.Number, d.LatestPreviewHash, d.ArticleId, d.Article?.Number, d.ClassId, d.Class?.Name);
}
