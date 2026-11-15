using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Gespeicherte Ansichten und Mappen (E11). Ansichten: persoenlich oder fuer alle (nur Admin), mit Projekt = gespeicherte
/// Suche am Projekt. Mappen: freie Sammlungen von Dokumenten, fuer alle sichtbar oder persoenlich.
/// </summary>
public sealed class ViewService(PdmDbContext db, TimeProvider time, ILogger<ViewService> log)
{
    // ------------------------------------------------------------------ Ansichten

    public async Task<List<ViewInfo>> ViewsAsync(string user, CancellationToken ct)
    {
        var key = UserService.Key(user);
        var views = await db.Views.AsNoTracking().ToListAsync(ct);
        return views.Where(v => v.Shared || UserService.Key(v.Owner) == key)
            .OrderBy(v => v.Shared ? 0 : 1).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(ToInfo).ToList();
    }

    public async Task<ViewInfo> SaveViewAsync(ViewSaveRequest request, PdmUser user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) throw PdmException.BadRequest("Name der Ansicht fehlt.");
        var isAdmin = (user.Roles & PdmRole.Admin) != 0;
        if (request.Shared && !isAdmin) throw new PdmException(StatusCodes.Status403Forbidden, PdmProblemCodes.Forbidden, "Ansichten für alle legt der Admin an.");
        SavedView view;
        if (request.Id is { } id)
        {
            view = await db.Views.FirstOrDefaultAsync(v => v.Id == id, ct) ?? throw PdmException.NotFound("Ansicht nicht gefunden.");
            if (!CanChange(view, user)) throw new PdmException(StatusCodes.Status403Forbidden, PdmProblemCodes.Forbidden, "Fremde Ansicht.");
        }
        else
        {
            view = db.Views.Add(new SavedView { Id = Guid.NewGuid(), Owner = user.Login }).Entity;
        }
        view.Name = request.Name.Trim();
        view.Shared = request.Shared;
        view.Query = string.IsNullOrWhiteSpace(request.Query) ? null : request.Query.Trim();
        view.State = request.State;
        view.Kind = request.Kind;
        view.ClassId = request.ClassId;
        view.ProjectId = request.ProjectId;
        view.LockedOnly = request.LockedOnly;
        view.HiddenColumns = request.HiddenColumns is { Count: > 0 } h ? string.Join(";", h) : null;
        view.Advanced = request.Advanced is { IsEmpty: false } a ? System.Text.Json.JsonSerializer.Serialize(a) : null;
        if (view.Advanced is { Length: > 4000 }) throw PdmException.BadRequest("Zu viele Suchbedingungen für eine Ansicht.");
        await db.SaveChangesAsync(ct);
        return ToInfo(view);
    }

    public async Task DeleteViewAsync(Guid id, PdmUser user, CancellationToken ct)
    {
        var view = await db.Views.FirstOrDefaultAsync(v => v.Id == id, ct) ?? throw PdmException.NotFound("Ansicht nicht gefunden.");
        if (!CanChange(view, user)) throw new PdmException(StatusCodes.Status403Forbidden, PdmProblemCodes.Forbidden, "Fremde Ansicht.");
        db.Views.Remove(view);
        await db.SaveChangesAsync(ct);
    }

    private static bool CanChange(SavedView view, PdmUser user) =>
        (user.Roles & PdmRole.Admin) != 0 || (!view.Shared && UserService.Key(view.Owner) == user.LoginKey);

    private static ViewInfo ToInfo(SavedView v) => new(v.Id, v.Name, v.Shared, v.Owner, v.Query, v.State, v.Kind, v.ClassId, v.ProjectId, v.LockedOnly,
        (v.HiddenColumns ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries), Advanced(v.Advanced));

    private static SearchCriteria? Advanced(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<SearchCriteria>(json); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Vorbelegung (einmalig, wenn es noch keine Ansicht gibt): "Offene Freigaben" fuer alle.</summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct)
    {
        if (await db.Views.AnyAsync(ct)) return;
        db.Views.Add(new SavedView { Id = Guid.NewGuid(), Name = "Offene Freigaben", Owner = "PDM", Shared = true, State = LifecycleState.InReview });
        db.Views.Add(new SavedView { Id = Guid.NewGuid(), Name = "Ausgecheckt", Owner = "PDM", Shared = true, LockedOnly = true });
        await db.SaveChangesAsync(ct);
        log.LogInformation("Ansichten: Vorbelegung „Offene Freigaben“, „Ausgecheckt“ angelegt");
    }

    // ------------------------------------------------------------------ Mappen

    public async Task<List<CollectionInfo>> CollectionsAsync(string user, CancellationToken ct)
    {
        var key = UserService.Key(user);
        var list = await db.Collections.AsNoTracking().Select(c => new { c, Count = c.Items.Count }).ToListAsync(ct);
        return list.Where(x => x.c.Shared || UserService.Key(x.c.Owner) == key)
            .OrderBy(x => x.c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new CollectionInfo(x.c.Id, x.c.Name, x.c.Description, x.c.Shared, x.c.Owner, x.Count)).ToList();
    }

    public async Task<CollectionInfo> SaveCollectionAsync(CollectionSaveRequest request, string user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) throw PdmException.BadRequest("Name der Mappe fehlt.");
        var c = request.Id is { } id
            ? await db.Collections.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PdmException.NotFound("Mappe nicht gefunden.")
            : db.Collections.Add(new Collection { Id = Guid.NewGuid(), Owner = user, CreatedAtUtc = time.GetUtcNow().UtcDateTime }).Entity;
        c.Name = request.Name.Trim();
        c.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        c.Shared = request.Shared;
        await db.SaveChangesAsync(ct);
        return new CollectionInfo(c.Id, c.Name, c.Description, c.Shared, c.Owner, await db.CollectionItems.CountAsync(i => i.CollectionId == c.Id, ct));
    }

    public async Task DeleteCollectionAsync(Guid id, string user, CancellationToken ct)
    {
        var c = await db.Collections.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PdmException.NotFound("Mappe nicht gefunden.");
        db.Collections.Remove(c);
        db.AuditEntries.Add(new AuditEntry { TimestampUtc = time.GetUtcNow().UtcDateTime, User = user, Action = "CollectionDeleted", Details = $"Mappe „{c.Name}“ gelöscht" });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Dokumente in die Mappe legen (doppelte werden uebergangen); Anzahl neu hinzugefuegt.</summary>
    public async Task<int> AddItemsAsync(Guid id, IReadOnlyList<Guid> documentIds, string user, CancellationToken ct)
    {
        if (!await db.Collections.AnyAsync(c => c.Id == id, ct)) throw PdmException.NotFound("Mappe nicht gefunden.");
        var existing = await db.CollectionItems.Where(i => i.CollectionId == id).Select(i => i.DocumentId).ToListAsync(ct);
        var valid = await db.Documents.Where(d => documentIds.Contains(d.Id)).Select(d => d.Id).ToListAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        var added = valid.Except(existing).Distinct().ToList();
        foreach (var d in added) db.CollectionItems.Add(new CollectionItem { CollectionId = id, DocumentId = d, AddedBy = user, AddedAtUtc = now });
        await db.SaveChangesAsync(ct);
        return added.Count;
    }

    public const string BookmarkName = "Merkliste";

    /// <summary>Vormerken (E13): in die persoenliche Mappe "Merkliste" des Benutzers (wird bei Bedarf angelegt).</summary>
    public async Task<int> BookmarkAsync(IReadOnlyList<Guid> documentIds, string user, CancellationToken ct)
    {
        var key = UserService.Key(user);
        var mine = (await db.Collections.Where(c => !c.Shared && c.Name == BookmarkName).ToListAsync(ct))
            .FirstOrDefault(c => UserService.Key(c.Owner) == key);
        if (mine is null)
        {
            mine = new Collection { Id = Guid.NewGuid(), Name = BookmarkName, Description = "Vorgemerkte Dokumente (persönlich)", Owner = user, Shared = false,
                CreatedAtUtc = time.GetUtcNow().UtcDateTime };
            db.Collections.Add(mine);
            await db.SaveChangesAsync(ct);
        }
        return await AddItemsAsync(mine.Id, documentIds, user, ct);
    }

    public async Task<int> RemoveItemsAsync(Guid id, IReadOnlyList<Guid> documentIds, CancellationToken ct)
    {
        var items = await db.CollectionItems.Where(i => i.CollectionId == id && documentIds.Contains(i.DocumentId)).ToListAsync(ct);
        db.CollectionItems.RemoveRange(items);
        await db.SaveChangesAsync(ct);
        return items.Count;
    }
}
