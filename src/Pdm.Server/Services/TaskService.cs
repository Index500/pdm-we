using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Aufgaben im Freigabeablauf (E12): "Zur Pruefung" erzeugt eine Pruefaufgabe (Rolle Pruefer oder gewaehlte Person),
/// Freigeben bzw. Zurueckweisen erledigt sie, Zurueckweisen gibt dem Einreicher eine Aufgabe "Ueberarbeiten", die mit dem
/// naechsten "Zur Pruefung" erledigt ist. Alles in der Transaktion des Statuswechsels.
/// </summary>
public sealed class TaskService(PdmDbContext db, TimeProvider time)
{
    /// <summary>Nach dem Statuswechsel (ohne Speichern): Aufgaben anlegen bzw. erledigen.</summary>
    public async Task OnLifecycleAsync(LifecycleAction action, IReadOnlyList<Document> docs, string user, string? assignTo, string? comment, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var ids = docs.Select(d => d.Id).ToList();
        switch (action)
        {
            case LifecycleAction.Submit:
                foreach (var t in await OpenTasksAsync(ids, WorkTaskKind.Rework, ct)) Close(t, user, now, "erneut zur Prüfung gegeben");
                db.Tasks.Add(new WorkTask
                {
                    Id = Guid.NewGuid(),
                    Kind = WorkTaskKind.Review,
                    Title = "Prüfen: " + Title(docs),
                    Comment = Trim(comment, 1024),
                    AssignedRole = assignTo is null ? PdmRole.Reviewer : null,
                    AssignedTo = assignTo,
                    CreatedBy = user,
                    CreatedAtUtc = now,
                    Documents = ids.Select(id => new WorkTaskDocument { DocumentId = id }).ToList(),
                });
                break;

            case LifecycleAction.Release or LifecycleAction.Reject:
                var result = action == LifecycleAction.Release ? "freigegeben" : "zurückgewiesen";
                foreach (var task in await OpenTasksAsync(ids, WorkTaskKind.Review, ct))
                {
                    // Erledigt, sobald kein Dokument der Aufgabe mehr in Pruefung ist (Teile koennen getrennt freigegeben werden)
                    var taskDocIds = task.Documents.Select(d => d.DocumentId).ToList();
                    var stillInReview = await db.Documents.Where(d => taskDocIds.Contains(d.Id) && !ids.Contains(d.Id))
                        .AnyAsync(d => d.State == LifecycleState.InReview, ct);
                    if (!stillInReview) Close(task, user, now, result + (string.IsNullOrWhiteSpace(comment) ? "" : ": " + comment.Trim()));
                    if (action == LifecycleAction.Reject)
                    {
                        var rejected = taskDocIds.Intersect(ids).ToList();
                        db.Tasks.Add(new WorkTask
                        {
                            Id = Guid.NewGuid(),
                            Kind = WorkTaskKind.Rework,
                            Title = "Überarbeiten: " + Title(docs.Where(d => rejected.Contains(d.Id)).ToList()),
                            Comment = Trim($"Zurückgewiesen von {Short(user)}" + (string.IsNullOrWhiteSpace(comment) ? "" : ": " + comment.Trim()), 1024),
                            AssignedTo = task.CreatedBy,
                            CreatedBy = user,
                            CreatedAtUtc = now,
                            Documents = rejected.Select(id => new WorkTaskDocument { DocumentId = id }).ToList(),
                        });
                    }
                }
                break;
        }
    }

    private async Task<List<WorkTask>> OpenTasksAsync(IReadOnlyList<Guid> documentIds, WorkTaskKind kind, CancellationToken ct) =>
        await db.Tasks.Include(t => t.Documents)
            .Where(t => t.Status == WorkTaskStatus.Open && t.Kind == kind && t.Documents.Any(d => documentIds.Contains(d.DocumentId)))
            .ToListAsync(ct);

    private static void Close(WorkTask task, string user, DateTime now, string result)
    {
        task.Status = WorkTaskStatus.Done;
        task.DoneBy = user;
        task.DoneAtUtc = now;
        task.Result = Trim(result, 256);
    }

    // ------------------------------------------------------------------ ToDo

    /// <summary>Offene Aufgaben fuer den Benutzer: persoenlich zugewiesen oder an eine seiner Rollen (Admin sieht Rollenaufgaben nur mit der Rolle).</summary>
    public async Task<List<WorkTaskInfo>> MineAsync(PdmUser user, bool includeDone, CancellationToken ct)
    {
        var roles = (int)user.Roles;
        var login = user.LoginKey;
        var query = db.Tasks.AsNoTracking().Include(t => t.Documents).ThenInclude(d => d.Document!).ThenInclude(d => d.Project)
            .Include(t => t.Documents).ThenInclude(d => d.Document!).ThenInclude(d => d.Article)
            .Where(t => (t.AssignedTo != null && t.AssignedTo.ToUpper() == login)
                        || (t.AssignedTo == null && t.AssignedRole != null && ((int)t.AssignedRole & roles) != 0));
        query = includeDone ? query.Where(t => t.Status == WorkTaskStatus.Open || t.DoneAtUtc > DateTime.UtcNow.AddDays(-14)) : query.Where(t => t.Status == WorkTaskStatus.Open);
        var tasks = await query.OrderBy(t => t.CreatedAtUtc).ToListAsync(ct);
        return tasks.Select(ToInfo).ToList();
    }

    public async Task<int> CountAsync(PdmUser user, CancellationToken ct)
    {
        var roles = (int)user.Roles;
        var login = user.LoginKey;
        return await db.Tasks.CountAsync(t => t.Status == WorkTaskStatus.Open
                                              && ((t.AssignedTo != null && t.AssignedTo.ToUpper() == login)
                                                  || (t.AssignedTo == null && t.AssignedRole != null && ((int)t.AssignedRole & roles) != 0)), ct);
    }

    /// <summary>Aufgabe von Hand erledigen (z. B. "Ueberarbeiten" ohne erneute Pruefung). Nur Zugewiesene, Rollenmitglieder, Ersteller oder Admin.</summary>
    public async Task<WorkTaskInfo> DoneAsync(Guid id, PdmUser user, string? comment, CancellationToken ct)
    {
        var task = await db.Tasks.Include(t => t.Documents).ThenInclude(d => d.Document!).ThenInclude(d => d.Project)
                       .Include(t => t.Documents).ThenInclude(d => d.Document!).ThenInclude(d => d.Article)
                       .FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw PdmException.NotFound("Aufgabe nicht gefunden.");
        var info = UserService.ToInfo(user);
        var allowed = (user.Roles & PdmRole.Admin) != 0
                      || string.Equals(task.AssignedTo, user.Login, StringComparison.OrdinalIgnoreCase)
                      || string.Equals(task.CreatedBy, user.Login, StringComparison.OrdinalIgnoreCase)
                      || (task.AssignedRole is { } r && info.Has(r));
        if (!allowed) throw new PdmException(StatusCodes.Status403Forbidden, PdmProblemCodes.Forbidden, "Diese Aufgabe gehört jemand anderem.");
        if (task.Status == WorkTaskStatus.Open)
        {
            Close(task, user.Login, time.GetUtcNow().UtcDateTime, "von Hand erledigt" + (string.IsNullOrWhiteSpace(comment) ? "" : ": " + comment.Trim()));
            await db.SaveChangesAsync(ct);
        }
        return ToInfo(task);
    }

    public static WorkTaskInfo ToInfo(WorkTask t) => new(t.Id, t.Kind, t.Status, t.Title, t.Comment, t.AssignedRole, t.AssignedTo, t.CreatedBy, t.CreatedAtUtc,
        t.DoneBy, t.DoneAtUtc, t.Result,
        t.Documents.Where(d => d.Document is not null).Select(d => ArticleService.ToDocumentSummary(d.Document!)).OrderBy(d => d.Number, StringComparer.Ordinal).ToList());

    private static string Title(IReadOnlyList<Document> docs) =>
        docs.Count == 0 ? "–" : docs.OrderBy(d => d.Kind == DocumentKind.Drawing ? 0 : 1).ThenBy(d => d.FileName).First().FileName
                                 + (docs.Count > 1 ? $" (+{docs.Count - 1})" : "");

    private static string Short(string user) => user[(user.LastIndexOf('\\') + 1)..];

    private static string? Trim(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();
}
