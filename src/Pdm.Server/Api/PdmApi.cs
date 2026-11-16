using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;
using Pdm.Server.Services;
using Pdm.Server.Storage;

namespace Pdm.Server.Api;

/// <summary>HTTP-Schnittstelle des PDM-Servers (alle Endpunkte unter /api, Anmeldung erforderlich).</summary>
public static class PdmApi
{
    public static void MapPdmApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        // ---------------------------------------------------------------- Tresor
        api.MapMethods("/blobs/{hash}", ["HEAD"], (string hash, PdmDbContext db) =>
            db.FileBlobs.AsNoTracking().Any(b => b.Hash == hash) ? Results.Ok() : Results.NotFound());

        api.MapPut("/blobs/{hash}", UploadBlobAsync);

        api.MapGet("/blobs/{hash}", (string hash, IBlobStore store) =>
            store.Exists(hash)
                ? Results.Stream(store.OpenRead(hash), "application/octet-stream", hash, enableRangeProcessing: true)
                : Results.NotFound());

        api.MapPost("/blobs/missing", async (MissingBlobsRequest req, PdmDbContext db, CancellationToken ct) =>
        {
            var hashes = req.Hashes.Distinct().ToList();
            var invalid = hashes.Where(h => !BlobHash.IsValid(h)).ToList();
            if (invalid.Count > 0) throw PdmException.BadRequest("Ungültige Hashes.", invalid);
            var known = await db.FileBlobs.AsNoTracking().Where(b => hashes.Contains(b.Hash)).Select(b => b.Hash).ToListAsync(ct);
            return new MissingBlobsResponse(hashes.Except(known).ToList());
        });

        // ---------------------------------------------------------------- Einchecken
        api.MapPost("/checkin", async (CheckInRequest req, CheckInService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Einchecken", ct);
            return await svc.CheckInAsync(req, UserName(user), ct);
        });

        // ---------------------------------------------------------------- Dokumente
        api.MapGet("/documents", async (string? q, string? folder, Guid? projectId, int? take, string? state, string? kind, Guid? classId,
            Guid? collectionId, bool? lockedOnly, SearchService search, CancellationToken ct) =>
        {
            LifecycleState? s = null;
            DocumentKind? k = null;
            if (state is not null)
            {
                if (!Enum.TryParse<LifecycleState>(state, true, out var sv)) throw PdmException.BadRequest($"Unbekannter Status '{state}'.");
                s = sv;
            }
            if (kind is not null)
            {
                if (!Enum.TryParse<DocumentKind>(kind, true, out var kv)) throw PdmException.BadRequest($"Unbekannte Art '{kind}'.");
                k = kv;
            }
            return await search.SearchAsync(new DocumentFilter(q, projectId, s, k, classId, collectionId, lockedOnly == true, take ?? 200, Folder: folder), ct);
        });

        // Erweiterte Suche: dieselben Filter plus Index, Kunde, Bearbeiter, Aenderungsdatum und Feldbedingungen
        api.MapPost("/documents/search", (DocumentFilter filter, SearchService search, CancellationToken ct) => search.SearchAsync(filter, ct));

        api.MapPost("/documents/field-values", (FieldValuesRequest req, SearchService search, CancellationToken ct) => search.FieldValuesAsync(req, ct));

        api.MapGet("/documents/{id:guid}", async (Guid id, PdmDbContext db, FieldService fields, CancellationToken ct) =>
        {
            var doc = await db.Documents.AsNoTracking()
                          .Include(d => d.Project).Include(d => d.Article).Include(d => d.Class)
                          .Include(d => d.Versions).ThenInclude(v => v.References).ThenInclude(r => r.ChildVersion!).ThenInclude(cv => cv.Document)
                          .AsSplitQuery()
                          .FirstOrDefaultAsync(d => d.Id == id, ct)
                      ?? throw PdmException.NotFound("Dokument nicht gefunden.");
            var versions = doc.Versions.OrderByDescending(v => v.VersionNumber).Select(v => new DocumentVersionInfo(
                v.VersionNumber, v.BlobHash, v.Size, v.CreatedBy, v.CreatedAtUtc, v.Comment, v.Properties,
                v.References.Select(r => new ReferenceInfo(r.ChildVersion!.DocumentId, r.ChildVersion.Document!.FolderPath,
                    r.ChildVersion.Document.FileName, r.ChildVersion.VersionNumber)).OrderBy(r => r.FileName).ToList(),
                v.ReleasedRevision, v.PreviewHash, v.ChangeNote)).ToList();
            var hints = await HintService.ComputeAsync(db, fields, [doc], ct);
            return new DocumentDetail(ToSummary(doc) with { Hints = hints.GetValueOrDefault(doc.Id) }, versions);
        });

        // Vorschaubild (PNG) der neuesten oder einer bestimmten Version
        api.MapGet("/documents/{id:guid}/preview", async (Guid id, int? version, PdmDbContext db, IBlobStore store, CancellationToken ct) =>
        {
            var hash = version is null
                ? await db.Documents.Where(d => d.Id == id).Select(d => d.LatestPreviewHash).FirstOrDefaultAsync(ct)
                : await db.DocumentVersions.Where(v => v.DocumentId == id && v.VersionNumber == version).Select(v => v.PreviewHash).FirstOrDefaultAsync(ct);
            return hash is not null && store.Exists(hash) ? Results.Stream(store.OpenRead(hash), "image/png") : Results.NotFound();
        });

        // Blaetter einer Zeichnung (neueste oder bestimmte Version)
        api.MapGet("/documents/{id:guid}/sheets", async (Guid id, int? version, PdmDbContext db, CancellationToken ct) =>
        {
            var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct) ?? throw PdmException.NotFound("Dokument nicht gefunden.");
            var number = version ?? doc.LatestVersion;
            var sheets = await db.DocumentVersions.Where(v => v.DocumentId == id && v.VersionNumber == number)
                .SelectMany(v => v.Sheets).OrderBy(s => s.SheetIndex).ToListAsync(ct);
            return sheets.Select(s => new SheetInfo(s.SheetIndex, s.Name, s.Attributes, s.PreviewHash)).ToList();
        });

        // Zeichnungen eines Modells bzw. Modelle einer Zeichnung
        api.MapGet("/documents/{id:guid}/drawings", async (Guid id, PdmDbContext db, CancellationToken ct) =>
        {
            var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct) ?? throw PdmException.NotFound("Dokument nicht gefunden.");
            if (doc.Kind == DocumentKind.Drawing)
            {
                // Modelle, die die neueste Zeichnungsversion zeigt
                var latest = doc.LatestVersion;
                var models = await (
                    from pv in db.DocumentVersions
                    where pv.DocumentId == id && pv.VersionNumber == latest
                    join r in db.VersionReferences on pv.Id equals r.ParentVersionId
                    join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                    join md in db.Documents on cv.DocumentId equals md.Id
                    select new { md, ShownVersion = cv.VersionNumber, ShownVersionId = cv.Id })
                    .ToListAsync(ct);
                // Hauptmodell = nicht Kind eines anderen gezeigten Modells
                var shownIds = models.Select(m => m.ShownVersionId).ToList();
                var nested = (await db.VersionReferences.Where(r => shownIds.Contains(r.ParentVersionId) && shownIds.Contains(r.ChildVersionId))
                    .Select(r => r.ChildVersionId).ToListAsync(ct)).ToHashSet();
                return models
                    .Select(x => new DrawingRelation(x.md.Id, x.md.Number, x.md.FolderPath, x.md.FileName, x.md.Kind, x.md.State, x.md.Revision, x.ShownVersion, x.md.LatestVersion,
                        !nested.Contains(x.ShownVersionId)))
                    .OrderByDescending(r => r.Primary)
                    .ThenBy(r => r.FolderPath).ThenBy(r => r.FileName).ToList();
            }
            var links = await LifecycleService.DrawingLinksAsync(db, [id], ct);
            var drawingIds = links.Select(l => l.DrawingId).Distinct().ToList();
            var drawings = await db.Documents.AsNoTracking().Where(d => drawingIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
            return links
                .Select(l => (Drawing: drawings[l.DrawingId], Link: l))
                .Select(x => new DrawingRelation(x.Drawing.Id, x.Drawing.Number, x.Drawing.FolderPath, x.Drawing.FileName, x.Drawing.Kind, x.Drawing.State, x.Drawing.Revision, x.Link.ModelVersion, x.Link.ModelLatest, x.Link.Primary))
                .OrderByDescending(r => r.Primary).ThenBy(r => r.FolderPath).ThenBy(r => r.FileName)
                .ToList();
        });

        // Felder (fest definierte Spalten) eines Dokuments
        api.MapGet("/documents/{id:guid}/fields", (Guid id, FieldService fields, CancellationToken ct) => fields.GetAsync(id, ct));

        api.MapPut("/documents/{id:guid}/fields", async (Guid id, SetFieldsRequest req, FieldService fields, UserService users, ProjectAccess access, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Felder ändern", ct);
            await access.RequireDocumentsAsync([id], UserName(user), "Felder ändern", ct);
            return await fields.SetAsync(id, req, UserName(user), ct);
        });

        // Felder in die Dateien uebertragen (E6): was weicht ab, darf geschrieben werden, welcher Stand muss lokal vorliegen
        api.MapPost("/documents/transfer-plan", async (TransferRequest req, FieldService fields, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Felder übertragen", ct);
            return await fields.TransferPlanAsync(req.DocumentIds, UserName(user), ct, req.ForSubmit, req.Writer, req.ChangeNote);
        });

        api.MapGet("/fields", async (FieldService fields, CancellationToken ct) =>
            (await fields.DefinitionsAsync(ct)).Select(f => new FieldDefinitionInfo(f.Key, f.Label, f.Level, f.Source, f.SourceField, f.InventorTarget, f.HiCadTarget, f.SortOrder,
                f.ClassId, f.Type, f.Options, f.Required)).ToList());

        // ---------------------------------------------------------------- Arbeitsbereich, Merkliste (E13)
        // Stand aller Dokumente unter einem Ordner (z. B. dem Auftragsordner) fuer den Abgleich mit den lokalen Dateien
        api.MapGet("/documents/workspace", async (string folder, PdmDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(folder)) throw PdmException.BadRequest("Ordner angeben.");
            var prefix = (Document.NormalizeFolder(folder) + "/").ToUpperInvariant();
            var exact = Document.NormalizeFolder(folder).ToUpperInvariant();
            return await (
                    from d in db.Documents.AsNoTracking()
                    where d.PathKey.StartsWith(prefix)
                    join v in db.DocumentVersions on new { Id = d.Id, N = d.LatestVersion } equals new { Id = v.DocumentId, N = v.VersionNumber }
                    orderby d.FolderPath, d.FileName
                    select new WorkspaceEntry(d.Id, d.Number, d.FolderPath, d.FileName, v.VersionNumber, v.BlobHash, v.Size, v.CreatedAtUtc, d.State, d.LockedBy))
                .Take(20000).ToListAsync(ct);
        });

        // Vormerken: persoenliche Mappe "Merkliste" (wird bei Bedarf angelegt)
        api.MapPost("/bookmarks", async (CollectionItemsRequest req, ViewService svc, ClaimsPrincipal user, CancellationToken ct) =>
            new { added = await svc.BookmarkAsync(req.DocumentIds, UserName(user), ct) });

        // ---------------------------------------------------------------- Klassen, Ansichten, Mappen (E11)
        api.MapGet("/classes", (ClassService svc, CancellationToken ct) => svc.ListAsync(ct));

        api.MapPut("/classes", async (ClassSaveRequest req, ClassService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Admin, "Klassen verwalten", ct);
            return await svc.SaveAsync(req, UserName(user), ct);
        });

        api.MapPut("/documents/{id:guid}/class", async (Guid id, SetClassRequest req, ClassService svc, UserService users, ProjectAccess access, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Klasse ändern", ct);
            await access.RequireDocumentsAsync([id], UserName(user), "Klasse ändern", ct);
            await svc.SetDocumentClassAsync(id, req.ClassId, UserName(user), ct);
            return Results.NoContent();
        });

        api.MapGet("/views", (ViewService svc, ClaimsPrincipal user, CancellationToken ct) => svc.ViewsAsync(UserName(user), ct));

        api.MapPut("/views", async (ViewSaveRequest req, ViewService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
            await svc.SaveViewAsync(req, await users.CurrentAsync(user, ct), ct));

        api.MapDelete("/views/{id:guid}", async (Guid id, ViewService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await svc.DeleteViewAsync(id, await users.CurrentAsync(user, ct), ct);
            return Results.NoContent();
        });

        api.MapGet("/collections", (ViewService svc, ClaimsPrincipal user, CancellationToken ct) => svc.CollectionsAsync(UserName(user), ct));

        api.MapPut("/collections", async (CollectionSaveRequest req, ViewService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer | PdmRole.Reviewer, "Mappen pflegen", ct);
            return await svc.SaveCollectionAsync(req, UserName(user), ct);
        });

        api.MapDelete("/collections/{id:guid}", async (Guid id, ViewService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer | PdmRole.Reviewer, "Mappen löschen", ct);
            await svc.DeleteCollectionAsync(id, UserName(user), ct);
            return Results.NoContent();
        });

        api.MapPost("/collections/{id:guid}/add", async (Guid id, CollectionItemsRequest req, ViewService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer | PdmRole.Reviewer, "Mappen pflegen", ct);
            return new { added = await svc.AddItemsAsync(id, req.DocumentIds, UserName(user), ct) };
        });

        api.MapPost("/collections/{id:guid}/remove", async (Guid id, CollectionItemsRequest req, ViewService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer | PdmRole.Reviewer, "Mappen pflegen", ct);
            return new { removed = await svc.RemoveItemsAsync(id, req.DocumentIds, ct) };
        });

        // ---------------------------------------------------------------- Projekte
        api.MapGet("/projects", async (string? q, PdmDbContext db, CancellationToken ct) =>
        {
            var query = db.Projects.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim().ToUpperInvariant();
                query = query.Where(p => p.Number.Contains(term) || p.Name.ToUpper().Contains(term) || (p.Customer != null && p.Customer.ToUpper().Contains(term)));
            }
            var projects = await query.OrderByDescending(p => p.Number).ToListAsync(ct);
            var ids = projects.Select(p => p.Id).ToList();
            var counts = await db.Documents.Where(d => d.ProjectId != null && ids.Contains(d.ProjectId.Value))
                .GroupBy(d => d.ProjectId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
            return projects.Select(p => ProjectService.ToInfo(p, counts.GetValueOrDefault(p.Id))).ToList();
        });

        api.MapGet("/projects/{id:guid}", async (Guid id, PdmDbContext db, CancellationToken ct) =>
        {
            var p = await db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PdmException.NotFound("Projekt nicht gefunden.");
            return ProjectService.ToInfo(p, await db.Documents.CountAsync(d => d.ProjectId == id, ct));
        });

        api.MapPost("/projects", async (ProjectSaveRequest req, ProjectService svc, PdmDbContext db, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var me = await users.RequireAsync(user, PdmRole.Designer, "Projekte anlegen", ct);
            var p = await svc.CreateAsync(req, UserName(user), ct, IsAdmin(me));
            return Results.Created($"/api/projects/{p.Id}", ProjectService.ToInfo(p, await db.Documents.CountAsync(d => d.ProjectId == p.Id, ct)));
        });

        api.MapPut("/projects/{id:guid}", async (Guid id, ProjectSaveRequest req, ProjectService svc, PdmDbContext db, UserService users, ProjectAccess access, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var me = await users.RequireAsync(user, PdmRole.Designer, "Projekte ändern", ct);
            await access.RequireAsync([(id, "Projektdaten")], UserName(user), "Projekt ändern", ct);
            var p = await svc.UpdateAsync(id, req, UserName(user), ct, IsAdmin(me));
            return ProjectService.ToInfo(p, await db.Documents.CountAsync(d => d.ProjectId == id, ct));
        });

        api.MapGet("/documents/{id:guid}/where-used", async (Guid id, bool? allVersions, PdmDbContext db, CancellationToken ct) =>
        {
            if (!await db.Documents.AnyAsync(d => d.Id == id, ct)) throw PdmException.NotFound("Dokument nicht gefunden.");
            var childVersionIds = db.DocumentVersions.Where(v => v.DocumentId == id).Select(v => v.Id);
            var query =
                from r in db.VersionReferences
                where childVersionIds.Contains(r.ChildVersionId)
                join pv in db.DocumentVersions on r.ParentVersionId equals pv.Id
                join pd in db.Documents on pv.DocumentId equals pd.Id
                join cv in db.DocumentVersions on r.ChildVersionId equals cv.Id
                where allVersions == true || pv.VersionNumber == pd.LatestVersion
                orderby pd.FolderPath, pd.FileName, pv.VersionNumber
                select new WhereUsedEntry(pd.Id, pd.Number, pd.FolderPath, pd.FileName, pv.VersionNumber, cv.VersionNumber);
            return await query.ToListAsync(ct);
        });

        api.MapPost("/documents/{id:guid}/lock", async (Guid id, PdmDbContext db, UserService users, ProjectAccess access, ClaimsPrincipal principal, TimeProvider time, CancellationToken ct) =>
        {
            await users.RequireAsync(principal, PdmRole.Designer, "Auschecken", ct);
            await access.RequireDocumentsAsync([id], UserName(principal), "Auschecken", ct);
            var user = UserName(principal);
            var doc = await db.Documents.Include(d => d.Project).Include(d => d.Article).FirstOrDefaultAsync(d => d.Id == id, ct) ?? throw PdmException.NotFound("Dokument nicht gefunden.");
            if (doc.LockedBy is not null && !string.Equals(doc.LockedBy, user, StringComparison.OrdinalIgnoreCase))
            {
                throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Locked, $"Bereits ausgecheckt von {doc.LockedBy}.");
            }
            if (doc.State != LifecycleState.InWork)
            {
                throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.NotEditable,
                    $"{doc.Number} ist {Texts.State(doc.State)} (Index {doc.Revision}). Zum Ändern zuerst einen neuen Index anlegen.");
            }
            doc.LockedBy = user;
            doc.LockedAtUtc = time.GetUtcNow().UtcDateTime;
            db.AuditEntries.Add(new AuditEntry { TimestampUtc = doc.LockedAtUtc.Value, User = user, Action = "Lock", DocumentId = doc.Id, Details = doc.Number });
            await db.SaveChangesAsync(ct);
            return ToSummary(doc);
        });

        api.MapDelete("/documents/{id:guid}/lock", async (Guid id, PdmDbContext db, UserService users, ClaimsPrincipal principal, TimeProvider time, CancellationToken ct) =>
        {
            await users.RequireAsync(principal, PdmRole.Designer, "Sperre aufheben", ct);
            var user = UserName(principal);
            var doc = await db.Documents.Include(d => d.Project).Include(d => d.Article).FirstOrDefaultAsync(d => d.Id == id, ct) ?? throw PdmException.NotFound("Dokument nicht gefunden.");
            if (doc.LockedBy is null) return ToSummary(doc);
            if (!string.Equals(doc.LockedBy, user, StringComparison.OrdinalIgnoreCase))
            {
                throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Locked, $"Ausgecheckt von {doc.LockedBy} - nur diese Person kann die Sperre aufheben.");
            }
            doc.LockedBy = null;
            doc.LockedAtUtc = null;
            db.AuditEntries.Add(new AuditEntry { TimestampUtc = time.GetUtcNow().UtcDateTime, User = user, Action = "Unlock", DocumentId = doc.Id, Details = doc.Number });
            await db.SaveChangesAsync(ct);
            return ToSummary(doc);
        });

        // ---------------------------------------------------------------- Freigabe- und Änderungswesen
        api.MapPost("/documents/lifecycle", async (LifecycleRequest req, LifecycleService svc, PdmDbContext db, UserService users, ProjectAccess access, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, UserService.RoleFor(req.Action), Texts.Action(req.Action), ct);
            // Pruefer-Aktionen (Freigeben, Zurueckweisen, Ungueltig) regelt allein die Rolle; Konstrukteurs-Aktionen auch das Projekt
            if (UserService.RoleFor(req.Action) == PdmRole.Designer) await access.RequireDocumentsAsync(req.DocumentIds ?? [], UserName(user), Texts.Action(req.Action), ct);
            if (req.AssignTo is { Length: > 0 } assignTo)
            {
                // Pruefer muss es geben und er muss die Rolle haben; gespeichert wird die Schreibweise aus der Benutzerliste
                var reviewer = (await users.ListAsync(ct)).FirstOrDefault(u => string.Equals(u.Login, assignTo.Trim(), StringComparison.OrdinalIgnoreCase));
                if (req.Action != LifecycleAction.Submit) throw PdmException.BadRequest("Eine Person zuweisen geht nur bei „Zur Prüfung“.");
                if (reviewer is null || !reviewer.Has(PdmRole.Reviewer)) throw PdmException.BadRequest($"{assignTo} ist kein aktiver Prüfer.");
                req = req with { AssignTo = reviewer.Login };
            }
            else req = req with { AssignTo = null };
            var ids = (await svc.ApplyAsync(req, UserName(user), ct)).Select(d => d.Id).ToList();
            var docs = await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Article).Where(d => ids.Contains(d.Id)).ToListAsync(ct);
            return docs.Select(ToSummary).ToList();
        });

        // ---------------------------------------------------------------- Papierkorb
        api.MapPost("/documents/delete", async (TrashRequest req, TrashService svc, UserService users, ProjectAccess access, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Löschen", ct);
            await access.RequireDocumentsAsync(req.DocumentIds, UserName(user), "Löschen", ct);
            return new { Count = await svc.DeleteAsync(req.DocumentIds, UserName(user), ct) };
        });

        api.MapGet("/trash", (TrashService svc, CancellationToken ct) => svc.ListAsync(ct));

        api.MapPost("/trash/restore", async (TrashRequest req, TrashService svc, UserService users, ProjectAccess access, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Wiederherstellen", ct);
            await access.RequireDocumentsAsync(req.DocumentIds, UserName(user), "Wiederherstellen", ct);
            return new { Count = await svc.RestoreAsync(req.DocumentIds, UserName(user), ct) };
        });

        api.MapPost("/trash/purge", async (TrashRequest req, TrashService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Admin, "Endgültig löschen", ct);
            return new { Count = await svc.PurgeAsync(req.DocumentIds, UserName(user), ct) };
        });

        // ---------------------------------------------------------------- Umbenennen / Verschieben
        api.MapPost("/documents/rename", async (RenameRequest req, RenameService svc, UserService users, ProjectAccess access, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Umbenennen", ct);
            await access.RequireDocumentsAsync([req.DocumentId], UserName(user), "Umbenennen", ct);
            return await svc.RenameAsync(req, UserName(user), ct);
        });

        // ---------------------------------------------------------------- Kopieren mit neuer Nummer
        api.MapPost("/documents/copy-plan", (CopyPlanRequest req, CopyService svc, CancellationToken ct) => svc.PlanAsync(req, ct));

        api.MapPost("/documents/paths-exist", (PathsRequest req, CopyService svc, CancellationToken ct) => svc.ExistingAsync(req, ct));

        // ---------------------------------------------------------------- Vollstaendiger Export
        api.MapPost("/projects/export-plan", (ExportPlanRequest req, ExportService svc, CancellationToken ct) => svc.PlanAsync(req, ct));

        // ---------------------------------------------------------------- Freigabepakete
        api.MapPost("/packages/plan", (PackagePlanRequest req, PackageService svc, CancellationToken ct) => svc.PlanAsync(req, ct));

        api.MapPost("/packages", async (PackageCreateRequest req, PackageService svc, UserService users, ProjectAccess access, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Freigabepaket anlegen", ct);
            await access.RequireDocumentsAsync(req.DocumentIds, UserName(user), "Freigabepaket anlegen", ct);
            if (req.AssignTo is { Length: > 0 } assignTo)
            {
                var reviewer = (await users.ListAsync(ct)).FirstOrDefault(u => string.Equals(u.Login, assignTo.Trim(), StringComparison.OrdinalIgnoreCase));
                if (reviewer is null || !reviewer.Has(PdmRole.Reviewer)) throw PdmException.BadRequest($"{assignTo} ist kein aktiver Prüfer.");
                req = req with { AssignTo = reviewer.Login };
            }
            return await svc.CreateAsync(req, UserName(user), ct);
        });

        api.MapGet("/packages", (bool? all, PackageService svc, CancellationToken ct) => svc.ListAsync(all == true, ct));

        api.MapGet("/packages/{id:guid}", (Guid id, PackageService svc, CancellationToken ct) => svc.GetAsync(id, ct));

        api.MapPost("/packages/{id:guid}/release", async (Guid id, PackageActionRequest req, PackageService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Reviewer, "Freigeben", ct);
            return await svc.ReleaseAsync(id, req.Comment, UserName(user), ct);
        });

        api.MapPost("/packages/{id:guid}/reject", async (Guid id, PackageActionRequest req, PackageService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Reviewer, "Zurückweisen", ct);
            return await svc.RejectAsync(id, req.Comment, UserName(user), ct);
        });

        api.MapPost("/packages/{id:guid}/withdraw", async (Guid id, PackageActionRequest req, PackageService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
            await svc.WithdrawAsync(id, req.Comment, await users.RequireAsync(user, PdmRole.Designer, "Paket zurückziehen", ct), ct));

        // ---------------------------------------------------------------- Artikel (E8)
        api.MapGet("/articles", (string? q, Guid? projectId, int? take, ArticleService svc, CancellationToken ct) =>
            svc.SearchAsync(q, projectId, take ?? 500, ct));

        api.MapGet("/articles/{id:guid}", (Guid id, ArticleService svc, CancellationToken ct) => svc.DetailAsync(id, ct));

        // ─── Ausgangskorb der ERP-Uebergabe ───────────────────────────────
        api.MapGet("/erp/outbox", async (bool? includeDone, Pdm.Server.Services.Erp.ErpOutbox outbox, CancellationToken ct) =>
            await outbox.ListAsync(includeDone ?? false, ct));

        api.MapPost("/erp/outbox/{id:guid}/retry", async (Guid id, Pdm.Server.Services.Erp.ErpOutbox outbox, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "ERP-Uebergabe wiederholen", ct);
            await outbox.RetryAsync(id, ct);
            return Results.NoContent();
        });

        // Uebergabe eines freigegebenen Artikels an das ERP. Vorerst von Hand
        // angestossen; die automatische Uebergabe bei der Freigabe folgt, sobald
        // die offenen Fragen zur Nummernhoheit geklaert sind.
        api.MapPost("/articles/{id:guid}/erp-export", async (Guid id, Pdm.Server.Services.Erp.ErpExportService erp, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Artikel ans ERP uebergeben", ct);
            return await erp.ExportArticleAsync(id, ct);
        });

        api.MapPut("/articles/{id:guid}", async (Guid id, ArticleSaveRequest req, ArticleService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Artikel ändern", ct);
            return await svc.UpdateAsync(id, req, UserName(user), ct);
        });

        // ---------------------------------------------------------------- Benutzer, Rollen, Aufgaben (E12)
        api.MapGet("/me", async (UserService users, ClaimsPrincipal user, CancellationToken ct) =>
            UserService.ToInfo(await users.CurrentAsync(user, ct)));

        api.MapGet("/users", (UserService users, CancellationToken ct) => users.ListAsync(ct));

        api.MapPut("/users", async (UserSaveRequest req, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Admin, "Benutzer und Rollen verwalten", ct);
            return await users.SaveAsync(req, UserName(user), ct);
        });

        api.MapGet("/tasks", async (bool? done, TaskService tasks, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
            await tasks.MineAsync(await users.CurrentAsync(user, ct), done == true, ct));

        api.MapGet("/tasks/count", async (TaskService tasks, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
            new { count = await tasks.CountAsync(await users.CurrentAsync(user, ct), ct) });

        api.MapPost("/tasks/{id:guid}/done", async (Guid id, string? comment, TaskService tasks, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
            await tasks.DoneAsync(id, await users.CurrentAsync(user, ct), comment, ct));

        // ---------------------------------------------------------------- Umlauf-Vermerk (E5)
        api.MapPost("/issues", async (IssueCreateRequest req, IssueService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer | PdmRole.Reviewer, "Ausgaben vermerken", ct);
            return await svc.CreateAsync(req, UserName(user), ct);
        });

        api.MapGet("/issues/recipients", (IssueService svc, CancellationToken ct) => svc.RecipientsAsync(ct));

        api.MapGet("/issues/outstanding", (Guid? projectId, IssueService svc, CancellationToken ct) => svc.OutstandingAsync(projectId, ct));

        api.MapGet("/documents/{id:guid}/issues", (Guid id, IssueService svc, CancellationToken ct) => svc.ForDocumentAsync(id, ct));

        api.MapGet("/projects/{id:guid}/drawing-list", (Guid id, IssueService svc, CancellationToken ct) => svc.DrawingListAsync(id, ct));

        // ---------------------------------------------------------------- Beziehungen: Ziele und Quellen (E10)
        api.MapGet("/documents/{id:guid}/relations", (Guid id, RelationService svc, CancellationToken ct) => svc.ForDocumentAsync(id, ct));

        api.MapGet("/articles/{id:guid}/relations", (Guid id, RelationService svc, CancellationToken ct) => svc.ForArticleAsync(id, ct));

        api.MapPost("/relations", async (RelationCreateRequest req, RelationService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Verknüpfen", ct);
            return await svc.CreateAsync(req, UserName(user), ct);
        });

        api.MapDelete("/relations/{id:guid}", async (Guid id, RelationService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer, "Verknüpfung lösen", ct);
            await svc.DeleteAsync(id, UserName(user), ct);
            return Results.NoContent();
        });

        // ---------------------------------------------------------------- Struktur und Stueckliste (E9)
        api.MapGet("/documents/{id:guid}/structure", (Guid id, int? version, StructureService svc, CancellationToken ct) =>
            svc.TreeAsync(id, version, ct));

        api.MapGet("/documents/{id:guid}/bom", (Guid id, string? mode, StructureService svc, CancellationToken ct) =>
        {
            BomMode m = BomMode.Structured;
            if (mode is not null && !Enum.TryParse(mode, ignoreCase: true, out m)) throw PdmException.BadRequest($"Unbekannte Stücklistenart '{mode}' (Structured oder PartsOnly).");
            return svc.BomAsync(id, m, ct);
        });

        // ---------------------------------------------------------------- Ableitungen und Auftraege (E4)
        api.MapPost("/derivatives", async (DeriveRequest req, DerivativeService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer | PdmRole.Reviewer, "Ableiten", ct);
            return (await svc.RequestAsync(req, UserName(user), ct)).Select(DerivativeService.ToInfo).ToList();
        });

        api.MapGet("/documents/{id:guid}/derivatives", (Guid id, DerivativeService svc, CancellationToken ct) => svc.DerivativesAsync(id, ct));

        api.MapGet("/jobs", (Guid? documentId, bool? open, int? take, JobStatus? status, DerivativeService svc, CancellationToken ct) =>
            svc.JobsAsync(documentId, open == true, take ?? 200, ct, status));

        api.MapPost("/jobs/retry", async (JobRetryRequest req, DerivativeService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer | PdmRole.Reviewer, "Aufträge wiederholen", ct);
            return (await svc.RetryAsync(req.JobIds, UserName(user), ct)).Select(DerivativeService.ToInfo).ToList();
        });

        api.MapGet("/workers", (DerivativeService svc, CancellationToken ct) => svc.WorkersAsync(ct));

        // Vorschau nachholen: Auftraege fuer HiCAD-Szenen ohne Vorschaubild (optional nur ein Projekt)
        api.MapPost("/previews/missing", async (Guid? projectId, DerivativeService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer | PdmRole.Reviewer, "Vorschau nachholen", ct);
            return (await svc.RequestMissingPreviewsAsync(projectId, UserName(user), ct)).Select(DerivativeService.ToInfo).ToList();
        });

        api.MapPost("/jobs/{id:guid}/cancel", async (Guid id, DerivativeService svc, UserService users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await users.RequireAsync(user, PdmRole.Designer | PdmRole.Reviewer, "Aufträge abbrechen", ct);
            await svc.CancelAsync(id, UserName(user), ct);
            return Results.NoContent();
        });

        // Worker: Auftrag holen (204 = nichts zu tun), Ergebnis oder Fehler melden
        api.MapPost("/worker/claim", async (ClaimRequest req, DerivativeService svc, ClaimsPrincipal user, CancellationToken ct) =>
            await svc.ClaimAsync(req, UserName(user), ct) is { } work ? Results.Ok(work) : Results.NoContent());

        api.MapPost("/worker/jobs/{id:guid}/complete", async (Guid id, JobResult result, DerivativeService svc, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var d = await svc.CompleteAsync(id, result, UserName(user), ct);
            return Results.Ok(new { derivativeId = d?.Id });
        });

        api.MapPost("/worker/jobs/{id:guid}/fail", async (Guid id, JobFailure failure, DerivativeService svc, CancellationToken ct) =>
        {
            await svc.FailAsync(id, failure, ct);
            return Results.NoContent();
        });

        // ---------------------------------------------------------------- Nummernkreise, Protokoll
        api.MapPost("/numbers/{key}/next", async (string key, NumberService numbers, CancellationToken ct) =>
            new NextNumberResponse(key.ToUpperInvariant(), await numbers.NextAsync(key, ct)));

        api.MapGet("/audit", async (Guid? documentId, int? take, PdmDbContext db, CancellationToken ct) =>
        {
            var query = db.AuditEntries.AsNoTracking();
            if (documentId is not null) query = query.Where(a => a.DocumentId == documentId);
            var entries = await query.OrderByDescending(a => a.Id).Take(Math.Clamp(take ?? 100, 1, 1000)).ToListAsync(ct);
            return entries.Select(a => new AuditEntryInfo(a.TimestampUtc, a.User, a.Action, a.DocumentId, a.Details)).ToList();
        });
    }

    private static async Task<IResult> UploadBlobAsync(string hash, HttpContext ctx, IBlobStore store, PdmDbContext db, TimeProvider time, CancellationToken ct)
    {
        if (!BlobHash.IsValid(hash)) throw PdmException.BadRequest("Ungültiger Hash (erwartet: SHA-256, 64 Kleinbuchstaben-Hex).");

        // CAD-Dateien können gross sein (Baugruppen > 40 MB): Größenlimit für diesen Endpunkt aufheben
        var sizeFeature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = null;

        long size;
        try
        {
            size = await store.PutAsync(hash, ctx.Request.Body, ct);
        }
        catch (BlobHashMismatchException ex)
        {
            throw new PdmException(StatusCodes.Status400BadRequest, PdmProblemCodes.HashMismatch, ex.Message);
        }

        if (await db.FileBlobs.AnyAsync(b => b.Hash == hash, ct)) return Results.Ok();
        db.FileBlobs.Add(new FileBlob { Hash = hash, Size = size, CreatedAtUtc = time.GetUtcNow().UtcDateTime });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Results.Ok();   // gleichzeitig von jemand anderem registriert - Inhalt ist identisch
        }
        return Results.Created($"/api/blobs/{hash}", null);
    }

    private static string UserName(ClaimsPrincipal user) =>
        user.Identity?.Name is { Length: > 0 } name
            ? name
            : throw new PdmException(StatusCodes.Status401Unauthorized, "unauthenticated", "Nicht angemeldet.");

    private static DocumentSummary ToSummary(Document d) => ArticleService.ToDocumentSummary(d);

    private static bool IsAdmin(PdmUser user) => user.Active && (user.Roles & PdmRole.Admin) != 0;
}
