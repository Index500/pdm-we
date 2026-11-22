using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Umbenennen und Verschieben mit Historie.
///
/// Das Dokument behaelt Nummer, Artikel, Felder, Beziehungen und alle Versionen. Der neue Name gilt ab einer neuen
/// Version (gleicher Inhalt, Kommentar „Umbenannt …“); jede Version merkt sich den Namen, unter dem sie im Tresor lag.
/// So findet ein alter Stand einer Baugruppe seine Teile weiterhin unter den alten Namen (Ableitungen „wie gespeichert“).
///
/// Erlaubt nur „In Arbeit“ und nur innerhalb desselben Auftragsordners. Baugruppen und Zeichnungen, deren neueste Version
/// das Dokument verwendet, muessen ihre Referenz nachziehen: Das macht der Arbeitsplatz (Datei verschieben, Referenzen per
/// Apprentice umbiegen, Eltern neu einchecken). Deshalb muessen auch sie in Arbeit und Inventor-Dateien sein.
/// </summary>
public sealed class RenameService(PdmDbContext db, TimeProvider time)
{
    private static readonly char[] Invalid = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    public async Task<RenamePlan> RenameAsync(RenameRequest request, string user, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == request.DocumentId, ct)
                  ?? throw PdmException.NotFound("Dokument nicht gefunden.");

        var fileName = CheckName(request.FileName, "Dateiname");
        var folder = Document.NormalizeFolder(request.FolderPath ?? "");
        foreach (var segment in folder.Split('/')) CheckName(segment, "Ordner");
        if (folder.Length == 0) throw PdmException.BadRequest("Ordner fehlt.");
        if (!string.Equals(Path.GetExtension(fileName), Path.GetExtension(doc.FileName), StringComparison.OrdinalIgnoreCase))
        {
            throw PdmException.BadRequest($"Die Dateiendung muss bleiben ({Path.GetExtension(doc.FileName)}) – sonst öffnet das CAD die Datei nicht mehr.");
        }
        // Wiederholteile (0.72.0): Ein Teil darf aus seinem Auftrag in den Wiederholteil-Ordner wandern und zurueck -
        // genau so wird aus einem Auftragsteil ein Teil fuer alle Auftraege. Sonst bleibt es beim Auftragsordner.
        var toRepeat = RepeatParts.IsFolder(First(folder));
        var fromRepeat = RepeatParts.IsFolder(First(doc.FolderPath));
        if (!string.Equals(First(folder), First(doc.FolderPath), StringComparison.OrdinalIgnoreCase) && !toRepeat && !fromRepeat)
        {
            throw PdmException.BadRequest($"Verschieben geht nur innerhalb des Auftragsordners „{First(doc.FolderPath)}“ "
                                          + $"oder in den Wiederholteil-Ordner „{RepeatParts.FolderName}“ und zurück.");
        }
        if (folder == doc.FolderPath && fileName == doc.FileName) throw PdmException.BadRequest("Name und Ordner sind unverändert.");

        if (doc.State != LifecycleState.InWork)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.NotEditable,
                $"{doc.Number} {doc.FileName} ist {Texts.State(doc.State)} – umbenennen geht nur in Arbeit (bei Freigegebenem zuerst „Neuer Index“).");
        }
        if (doc.LockedBy is not null && !string.Equals(doc.LockedBy, user, StringComparison.OrdinalIgnoreCase))
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Locked, $"{doc.Number} {doc.FileName} ist von {doc.LockedBy} ausgecheckt.");
        }

        var key = Document.MakePathKey(folder, fileName);
        if (key != doc.PathKey && await db.Documents.IgnoreQueryFilters().AnyAsync(d => d.PathKey == key, ct))
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Duplicate, $"{folder}/{fileName} gibt es im PDM schon.");
        }

        var latest = await db.DocumentVersions.FirstOrDefaultAsync(v => v.DocumentId == doc.Id && v.VersionNumber == doc.LatestVersion, ct)
                     ?? throw PdmException.BadRequest($"{doc.Number} hat noch keine Version.");

        // ---- Verwender: neueste Version einer (nicht geloeschten) Baugruppe/Zeichnung referenziert eine Version dieses Dokuments
        var parents = await (
                from r in db.VersionReferences
                join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                join pv in db.DocumentVersions on r.ParentVersionId equals pv.Id
                join pd in db.Documents on pv.DocumentId equals pd.Id
                where cv.DocumentId == doc.Id && pv.VersionNumber == pd.LatestVersion && pd.Id != doc.Id
                select new { pd.Id, pd.Number, pd.FolderPath, pd.FileName, pd.CadSystem, pd.State, pd.LockedBy, pv.VersionNumber, pv.BlobHash })
            .ToListAsync(ct);
        var parentList = parents.DistinctBy(p => p.Id).OrderBy(p => p.Number).ToList();
        var blocked = new List<string>();
        foreach (var p in parentList)
        {
            if (p.State != LifecycleState.InWork) blocked.Add($"{p.Number} {p.FileName}: {Texts.State(p.State)} – dort zuerst „Neuer Index“");
            else if (p.LockedBy is not null && !string.Equals(p.LockedBy, user, StringComparison.OrdinalIgnoreCase)) blocked.Add($"{p.Number} {p.FileName}: ausgecheckt von {p.LockedBy}");
            else if (p.CadSystem != CadSystem.Inventor) blocked.Add($"{p.Number} {p.FileName}: Referenzen lassen sich nur in Inventor-Dateien nachziehen");
        }
        if (blocked.Count > 0)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InUse,
                "Das Dokument wird in Baugruppen/Zeichnungen verwendet, deren Referenz sich nicht nachziehen lässt.", blocked);
        }

        var plan = new RenamePlan(doc.Id, doc.Number, doc.FolderPath, doc.FileName, folder, fileName, doc.CadSystem, latest.VersionNumber, latest.BlobHash,
            parentList.Select(p => new RenameParent(p.Id, p.Number, p.FolderPath, p.FileName, p.CadSystem, p.VersionNumber, p.BlobHash)).ToList(), null);
        if (request.DryRun) return plan;

        // ---- neue Version: gleicher Inhalt, neuer Name; Referenzen, Blaetter und Struktur wie bisher
        var now = time.GetUtcNow().UtcDateTime;
        var what = folder == doc.FolderPath ? "Umbenannt" : fileName == doc.FileName ? "Verschoben" : "Umbenannt und verschoben";
        var comment = $"{what}: {doc.FolderPath}/{doc.FileName} → {folder}/{fileName}";
        var version = new DocumentVersion
        {
            Id = Guid.NewGuid(),
            DocumentId = doc.Id,
            VersionNumber = doc.LatestVersion + 1,
            FolderPath = folder,
            FileName = fileName,
            BlobHash = latest.BlobHash,
            Size = latest.Size,
            CreatedBy = user,
            CreatedAtUtc = now,
            Comment = comment,
            CheckInId = Guid.NewGuid(),
            PreviewHash = latest.PreviewHash,
            Properties = new Dictionary<string, string>(latest.Properties),
        };
        db.DocumentVersions.Add(version);
        foreach (var r in await db.VersionReferences.AsNoTracking().Where(r => r.ParentVersionId == latest.Id).ToListAsync(ct))
        {
            db.VersionReferences.Add(new VersionReference { Id = Guid.NewGuid(), ParentVersionId = version.Id, ChildVersionId = r.ChildVersionId });
        }
        foreach (var s in await db.DocumentSheets.AsNoTracking().Where(s => s.DocumentVersionId == latest.Id).ToListAsync(ct))
        {
            db.DocumentSheets.Add(new DocumentSheet { Id = Guid.NewGuid(), DocumentVersionId = version.Id, SheetIndex = s.SheetIndex, Name = s.Name, Attributes = new(s.Attributes), PreviewHash = s.PreviewHash });
        }
        foreach (var s in await db.StructureItems.AsNoTracking().Where(s => s.ParentVersionId == latest.Id).ToListAsync(ct))
        {
            db.StructureItems.Add(new StructureItem
            {
                Id = Guid.NewGuid(), ParentVersionId = version.Id, Sort = s.Sort, ChildDocumentId = s.ChildDocumentId, ChildArticleId = s.ChildArticleId,
                Occurrences = s.Occurrences, BomStructure = s.BomStructure, ItemNumber = s.ItemNumber, Quantity = s.Quantity,
                TotalQuantity = s.TotalQuantity, Within = s.Within,
            });
        }

        doc.FolderPath = folder;
        doc.FileName = fileName;
        doc.PathKey = key;
        if (toRepeat || fromRepeat)
        {
            // Im Wiederholteil-Ordner gehoert das Dokument keinem Auftrag mehr; zurueck im Auftrag bekommt es dessen
            // Projekt. Der Artikel folgt dem Hauptdokument, damit die Artikelliste dasselbe zeigt.
            doc.ProjectId = toRepeat ? null : await ProjectIdForAsync(folder, ct);
            var article = doc.ArticleId is {} aid ? await db.Articles.FirstOrDefaultAsync(a => a.Id == aid, ct) : null;
            if (article?.MainDocumentId == doc.Id) article.ProjectId = doc.ProjectId;
        }
        doc.LatestVersion = version.VersionNumber;
        db.AuditEntries.Add(new AuditEntry { TimestampUtc = now, User = user, Action = "Rename", DocumentId = doc.Id, Details = $"{doc.Number} Version {version.VersionNumber}: {comment}" });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return plan with { NewVersion = version.VersionNumber };
    }

    private static string First(string folder) => folder.Split('/', 2)[0];

    /// <summary>Projekt zum Auftragsordner eines Tresorpfads (null, wenn es dazu keins gibt).</summary>
    private async Task<Guid?> ProjectIdForAsync(string folder, CancellationToken ct)
    {
        if (ProjectService.NumberFromFolder(folder) is not {} number) return null;
        return (await db.Projects.FirstOrDefaultAsync(p => p.Number == number, ct))?.Id;
    }

    private static string CheckName(string? name, string what)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) throw PdmException.BadRequest($"{what} fehlt.");
        if (n is "." or ".." || n.EndsWith('.') || n.IndexOfAny(Invalid) >= 0 || n.Any(char.IsControl))
        {
            throw PdmException.BadRequest($"{what} „{n}“ ist ungültig (nicht erlaubt: < > : \" / \\ | ? * und ein Punkt am Ende).");
        }
        return n;
    }
}
