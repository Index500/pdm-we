using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Vollstaendiger Export eines Projekts (Archiv, Uebergabe an den Kunden): der Server stellt den Satz zusammen, der Arbeitsplatz
/// laedt die Inhalte und schreibt Ordner bzw. ZIP.
///
/// Je Dokument wird genau eine Version exportiert: <see cref="ExportScope.Released"/> die zuletzt freigegebene (nie Freigegebenes
/// faellt weg), <see cref="ExportScope.Latest"/> die neueste. Dazu die Ableitungen genau dieser Version (je Format die neueste).
/// Passt ein Stand nicht zum anderen - eine exportierte Baugruppe zeigt ein Teil in einer anderen als der exportierten Version
/// oder ein Teil fehlt -, steht das in den Hinweisen statt still im Export.
/// </summary>
public sealed class ExportService(PdmDbContext db)
{
    public async Task<ExportPlan> PlanAsync(ExportPlanRequest request, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.ProjectId, ct)
                      ?? throw PdmException.NotFound("Projekt nicht gefunden.");
        var docs = await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article).Include(d => d.Class)
            .Where(d => d.ProjectId == project.Id && d.LatestVersion > 0)
            .Where(d => request.IncludeObsolete || d.State != LifecycleState.Obsolete)
            .OrderBy(d => d.FolderPath).ThenBy(d => d.FileName).ToListAsync(ct);
        var ids = docs.Select(d => d.Id).ToList();
        var versions = await db.DocumentVersions.AsNoTracking().Where(v => ids.Contains(v.DocumentId))
            .Select(v => new V(v.Id, v.DocumentId, v.VersionNumber, v.FolderPath, v.FileName, v.BlobHash, v.Size, v.ReleasedRevision, v.ReleasedAtUtc, v.ReleasedBy, v.CreatedAtUtc))
            .ToListAsync(ct);
        var byDoc = versions.GroupBy(v => v.DocumentId).ToDictionary(g => g.Key, g => g.OrderByDescending(v => v.VersionNumber).ToList());

        var notes = new List<string>();
        var chosen = new Dictionary<Guid, (Document Doc, Guid VersionId, int Version)>();
        var skipped = new List<string>();
        var files = new List<(Document Doc, V V)>();
        foreach (var doc in docs)
        {
            if (!byDoc.TryGetValue(doc.Id, out var list)) continue;
            var v = request.Scope == ExportScope.Released ? list.FirstOrDefault(x => x.ReleasedRevision != null) : list[0];
            if (v is null)
            {
                skipped.Add($"{doc.Number} {doc.FileName}");
                continue;
            }
            chosen[doc.Id] = (doc, v.Id, v.VersionNumber);
            files.Add((doc, v));
        }
        if (skipped.Count > 0)
        {
            notes.Add($"{skipped.Count} Dokument(e) nie freigegeben, nicht exportiert: {string.Join(", ", skipped.Take(15))}{(skipped.Count > 15 ? " …" : "")}");
        }

        // ---- passen die Staende zusammen? (exportierte Eltern-Version -> referenzierte Kind-Version)
        var versionIds = chosen.Values.Select(c => c.VersionId).ToList();
        var refs = await (
                from r in db.VersionReferences
                where versionIds.Contains(r.ParentVersionId)
                join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                join cd in db.Documents.IgnoreQueryFilters() on cv.DocumentId equals cd.Id
                select new { r.ParentVersionId, ChildId = cd.Id, cd.Number, cd.FileName, cd.ProjectId, ChildVersion = cv.VersionNumber })
            .ToListAsync(ct);
        var parentOf = chosen.Values.ToDictionary(c => c.VersionId, c => c.Doc);
        var referenced = new HashSet<Guid>();
        foreach (var r in refs)
        {
            var parent = parentOf[r.ParentVersionId];
            if (parent.Kind != DocumentKind.Drawing) referenced.Add(r.ChildId);      // Zeichnungen machen eine Baugruppe nicht zum Unterteil
            if (chosen.TryGetValue(r.ChildId, out var child))
            {
                if (child.Version != r.ChildVersion)
                {
                    notes.Add($"{parent.Number} {parent.FileName} zeigt {r.Number} {r.FileName} Version {r.ChildVersion}, exportiert ist Version {child.Version}");
                }
            }
            else if (r.ProjectId == project.Id)
            {
                notes.Add($"{parent.Number} {parent.FileName} verwendet {r.Number} {r.FileName} (Version {r.ChildVersion}), das nicht im Export ist");
            }
            else
            {
                notes.Add($"{parent.Number} {parent.FileName} verwendet {r.Number} {r.FileName} aus einem anderen Projekt (nicht im Export)");
            }
        }

        var result = new List<ExportFile>();
        foreach (var (doc, v) in files)
        {
            var derivatives = await db.Derivatives.AsNoTracking()
                .Where(d => d.DocumentId == doc.Id && d.VersionNumber == v.VersionNumber)
                .OrderByDescending(d => d.CreatedAtUtc).ToListAsync(ct);
            var newest = derivatives.GroupBy(d => d.Format).Select(g => g.First())
                .Select(d => new DerivativeInfo(d.Id, d.DocumentId, d.VersionNumber, d.Revision, d.Released, d.Format, d.FileName, d.BlobHash, d.Size,
                    d.CreatedAtUtc, d.CreatedBy, d.Generator, Current: d.VersionNumber == doc.LatestVersion))
                .OrderBy(d => d.Format).ToList();
            var isTop = doc.Kind is DocumentKind.Assembly or DocumentKind.Scene && !referenced.Contains(doc.Id);
            result.Add(new ExportFile(ArticleService.ToDocumentSummary(doc), v.VersionNumber, v.FolderPath ?? doc.FolderPath, v.FileName ?? doc.FileName,
                v.BlobHash, v.Size, v.ReleasedRevision, v.ReleasedAtUtc, v.ReleasedBy, v.CreatedAtUtc, newest, isTop));
        }

        var count = await db.Documents.CountAsync(d => d.ProjectId == project.Id, ct);
        return new ExportPlan(ProjectService.ToInfo(project, count), request.Scope, result, notes.Distinct().ToList());
    }

    private sealed record V(Guid Id, Guid DocumentId, int VersionNumber, string? FolderPath, string? FileName, string BlobHash, long Size,
        string? ReleasedRevision, DateTime? ReleasedAtUtc, string? ReleasedBy, DateTime CreatedAtUtc);
}
