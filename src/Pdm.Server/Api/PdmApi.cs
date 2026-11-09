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
        api.MapPost("/checkin", (CheckInRequest req, CheckInService svc, ClaimsPrincipal user, CancellationToken ct) =>
            svc.CheckInAsync(req, UserName(user), ct));

        // ---------------------------------------------------------------- Dokumente
        api.MapGet("/documents", async (string? q, string? folder, int? take, PdmDbContext db, CancellationToken ct) =>
        {
            var query = db.Documents.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim().ToUpperInvariant();
                query = query.Where(d => d.PathKey.Contains(term) || d.Number.Contains(term));
            }
            if (!string.IsNullOrWhiteSpace(folder))
            {
                var prefix = (Document.NormalizeFolder(folder) + "/").ToUpperInvariant();
                query = query.Where(d => d.PathKey.StartsWith(prefix));
            }
            var docs = await query.OrderBy(d => d.FolderPath).ThenBy(d => d.FileName).Take(Math.Clamp(take ?? 200, 1, 1000)).ToListAsync(ct);
            return docs.Select(ToSummary).ToList();
        });

        api.MapGet("/documents/{id:guid}", async (Guid id, PdmDbContext db, CancellationToken ct) =>
        {
            var doc = await db.Documents.AsNoTracking()
                          .Include(d => d.Versions).ThenInclude(v => v.References).ThenInclude(r => r.ChildVersion!).ThenInclude(cv => cv.Document)
                          .AsSplitQuery()
                          .FirstOrDefaultAsync(d => d.Id == id, ct)
                      ?? throw PdmException.NotFound("Dokument nicht gefunden.");
            var versions = doc.Versions.OrderByDescending(v => v.VersionNumber).Select(v => new DocumentVersionInfo(
                v.VersionNumber, v.BlobHash, v.Size, v.CreatedBy, v.CreatedAtUtc, v.Comment, v.Properties,
                v.References.Select(r => new ReferenceInfo(r.ChildVersion!.DocumentId, r.ChildVersion.Document!.FolderPath,
                    r.ChildVersion.Document.FileName, r.ChildVersion.VersionNumber)).OrderBy(r => r.FileName).ToList(),
                v.ReleasedRevision)).ToList();
            return new DocumentDetail(ToSummary(doc), versions);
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

        api.MapPost("/documents/{id:guid}/lock", async (Guid id, PdmDbContext db, ClaimsPrincipal principal, TimeProvider time, CancellationToken ct) =>
        {
            var user = UserName(principal);
            var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct) ?? throw PdmException.NotFound("Dokument nicht gefunden.");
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

        api.MapDelete("/documents/{id:guid}/lock", async (Guid id, PdmDbContext db, ClaimsPrincipal principal, TimeProvider time, CancellationToken ct) =>
        {
            var user = UserName(principal);
            var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct) ?? throw PdmException.NotFound("Dokument nicht gefunden.");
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
        api.MapPost("/documents/lifecycle", async (LifecycleRequest req, LifecycleService svc, ClaimsPrincipal user, CancellationToken ct) =>
            (await svc.ApplyAsync(req, UserName(user), ct)).Select(ToSummary).ToList());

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

    private static DocumentSummary ToSummary(Document d) =>
        new(d.Id, d.Number, d.FolderPath, d.FileName, d.CadSystem, d.Kind, d.State, d.Revision, d.LatestVersion, d.LockedBy);
}
