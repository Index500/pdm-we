using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Kopieren mit neuer Nummer (z. B. Baugruppe als Vorlage fuer einen neuen Auftrag oder eine Variante).
///
/// Der Server liefert nur den Kopiersatz: das Dokument, alles, was seine neueste Version referenziert (rekursiv, jeweils
/// die neueste Version), und die Zeichnungen der Modelle. Das Kopieren selbst macht der Arbeitsplatz: Inhalte aus dem Tresor
/// unter neuem Namen in den Auftragsordner, Referenzen auf die Kopien umbiegen, dann ganz normal einchecken - die Kopien
/// werden dabei neue Dokumente mit eigener Nummer.
/// </summary>
public sealed class CopyService(PdmDbContext db)
{
    public const int MaxFiles = 2000;

    public async Task<CopyPlan> PlanAsync(CopyPlanRequest request, CancellationToken ct)
    {
        var root = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == request.DocumentId, ct)
                   ?? throw PdmException.NotFound("Dokument nicht gefunden.");
        if (root.LatestVersion == 0) throw PdmException.BadRequest($"{root.Number} hat noch keine Version.");

        var docs = new Dictionary<Guid, Document> { [root.Id] = root };
        var children = new Dictionary<Guid, List<Guid>>();
        var queue = new Queue<Guid>([root.Id]);
        while (queue.Count > 0)
        {
            var batch = new List<Guid>();
            while (queue.Count > 0) batch.Add(queue.Dequeue());
            var refs = await ChildrenAsync(batch, ct);
            foreach (var id in batch) children[id] = refs.Where(r => r.Parent == id).Select(r => r.Child).Distinct().ToList();
            var fresh = refs.Select(r => r.Child).Distinct().Where(c => !docs.ContainsKey(c)).ToList();
            if (fresh.Count == 0) continue;
            foreach (var d in await db.Documents.AsNoTracking().Where(d => fresh.Contains(d.Id)).ToListAsync(ct))
            {
                docs[d.Id] = d;
                queue.Enqueue(d.Id);
            }
            if (docs.Count > MaxFiles) throw PdmException.BadRequest($"Mehr als {MaxFiles} Dateien – bitte eine kleinere Baugruppe kopieren.");
        }

        var drawings = new HashSet<Guid>();
        if (request.IncludeDrawings)
        {
            var links = await LifecycleService.DrawingLinksAsync(db, docs.Keys.ToList(), ct);
            var ids = links.Where(l => l.Primary && !docs.ContainsKey(l.DrawingId)).Select(l => l.DrawingId).Distinct().ToList();
            foreach (var d in await db.Documents.AsNoTracking().Where(d => ids.Contains(d.Id)).ToListAsync(ct))
            {
                docs[d.Id] = d;
                drawings.Add(d.Id);
            }
            foreach (var r in await ChildrenAsync(drawings.ToList(), ct)) (children.TryGetValue(r.Parent, out var l) ? l : children[r.Parent] = []).Add(r.Child);
        }

        var latestKeys = docs.Values.Select(d => d.Id).ToList();
        var versions = await db.DocumentVersions.AsNoTracking()
            .Where(v => latestKeys.Contains(v.DocumentId))
            .Join(db.Documents, v => v.DocumentId, d => d.Id, (v, d) => new { v, d.LatestVersion })
            .Where(x => x.v.VersionNumber == x.LatestVersion)
            .Select(x => x.v)
            .ToDictionaryAsync(v => v.DocumentId, ct);

        // Reihenfolge: Wurzel, dann wie gefunden (Kinder nach Eltern), Zeichnungen zuletzt
        return new CopyPlan(docs.Values.Where(d => versions.ContainsKey(d.Id))
            .OrderBy(d => d.Id == root.Id ? 0 : drawings.Contains(d.Id) ? 2 : 1)
            .Select(d =>
            {
                var v = versions[d.Id];
                return new CopySource(d.Id, d.Number, d.FolderPath, d.FileName, d.CadSystem, d.Kind, v.VersionNumber, v.BlobHash, v.Size,
                    children.GetValueOrDefault(d.Id)?.Distinct().ToList() ?? [], d.Id == root.Id, drawings.Contains(d.Id), v.Properties);
            }).ToList());
    }

    /// <summary>Pfade, die es im PDM schon gibt (auch im Papierkorb) - eine Kopie darf keine bestehende Datei treffen.</summary>
    public async Task<PathsResponse> ExistingAsync(PathsRequest request, CancellationToken ct)
    {
        var keys = request.Paths.Distinct().ToDictionary(p => p, p =>
        {
            var norm = p.Replace('\\', '/');
            var slash = norm.LastIndexOf('/');
            return slash < 0 ? Document.MakePathKey("", norm) : Document.MakePathKey(norm[..slash], norm[(slash + 1)..]);
        });
        var values = keys.Values.Distinct().ToList();
        var existing = (await db.Documents.IgnoreQueryFilters().Where(d => values.Contains(d.PathKey)).Select(d => d.PathKey).ToListAsync(ct)).ToHashSet();
        return new PathsResponse(keys.Where(k => existing.Contains(k.Value)).Select(k => k.Key).ToList());
    }

    /// <summary>Kinder der neuesten Version je Dokument.</summary>
    private async Task<List<(Guid Parent, Guid Child)>> ChildrenAsync(IReadOnlyCollection<Guid> parents, CancellationToken ct)
    {
        if (parents.Count == 0) return [];
        var rows = await (
                from pd in db.Documents
                where parents.Contains(pd.Id)
                join pv in db.DocumentVersions on new { Id = pd.Id, N = pd.LatestVersion } equals new { Id = pv.DocumentId, N = pv.VersionNumber }
                join r in db.VersionReferences on pv.Id equals r.ParentVersionId
                join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                join cd in db.Documents on cv.DocumentId equals cd.Id
                select new { Parent = pd.Id, Child = cd.Id })
            .ToListAsync(ct);
        return rows.Select(r => (r.Parent, r.Child)).ToList();
    }
}
