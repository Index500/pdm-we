using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Hinweise (⚠) fuer Dokumentlisten (E13), in wenigen Abfragen fuer die ganze Trefferliste:
/// Zeichnung veraltet (ihre neueste Version zeigt einen alten Modellstand), Ableitung veraltet (es gibt Ableitungen,
/// aber keine zur neuesten Version), Feld weicht ab (PDM-Feld stimmt nicht mit der Datei ueberein).
/// </summary>
public static class HintService
{
    public static async Task<Dictionary<Guid, DocumentHint>> ComputeAsync(PdmDbContext db, FieldService fields, IReadOnlyList<Document> docs, CancellationToken ct)
    {
        var result = new Dictionary<Guid, DocumentHint>();
        if (docs.Count == 0) return result;
        void Add(Guid id, DocumentHint h) => result[id] = result.GetValueOrDefault(id) | h;

        // Zeichnung veraltet: Referenz der neuesten Zeichnungsversion auf eine Modellversion, die nicht mehr die neueste ist
        var drawingIds = docs.Where(d => d.Kind == DocumentKind.Drawing).Select(d => d.Id).ToList();
        if (drawingIds.Count > 0)
        {
            var outdated = await (
                    from d in db.Documents
                    where drawingIds.Contains(d.Id)
                    join v in db.DocumentVersions on new { Id = d.Id, N = d.LatestVersion } equals new { Id = v.DocumentId, N = v.VersionNumber }
                    join r in db.VersionReferences on v.Id equals r.ParentVersionId
                    join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                    join cd in db.Documents on cv.DocumentId equals cd.Id
                    where cv.VersionNumber < cd.LatestVersion
                    select d.Id)
                .Distinct().ToListAsync(ct);
            foreach (var id in outdated) Add(id, DocumentHint.DrawingOutdated);
        }

        // Ableitung veraltet: Ableitungen vorhanden, aber keine zur neuesten Version
        var ids = docs.Select(d => d.Id).ToList();
        var newest = await db.Derivatives.AsNoTracking().Where(x => ids.Contains(x.DocumentId))
            .GroupBy(x => x.DocumentId).Select(g => new { g.Key, Max = g.Max(x => x.VersionNumber) }).ToListAsync(ct);
        var latest = docs.ToDictionary(d => d.Id, d => d.LatestVersion);
        foreach (var n in newest.Where(n => n.Max < latest[n.Key])) Add(n.Key, DocumentHint.DerivativeOutdated);

        // Feld weicht ab
        foreach (var id in await fields.MismatchesAsync(docs, ct)) Add(id, DocumentHint.FieldMismatch);
        return result;
    }
}
