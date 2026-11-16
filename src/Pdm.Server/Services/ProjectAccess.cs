using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Feinere Rechte je Projekt (zusaetzlich zu den Rollen):
/// <list type="bullet">
/// <item>Projekt mit Team: aendern duerfen nur die Team-Mitglieder und der Admin.</item>
/// <item>Abgeschlossenes Projekt: aendern darf nur noch der Admin.</item>
/// <item>Lesen duerfen alle; Pruefen/Freigeben/Zurueckweisen/Ungueltig regelt allein die Rolle Pruefer.</item>
/// </list>
/// Dokumente ohne Projekt (noch nicht zugeordnet) unterliegen nur den Rollen.
/// </summary>
public sealed class ProjectAccess(PdmDbContext db)
{
    /// <summary>Darf <paramref name="login"/> die Dokumente aendern? Sonst 403 mit einer Zeile je betroffenem Dokument.</summary>
    public async Task RequireDocumentsAsync(IEnumerable<Guid> documentIds, string login, string what, CancellationToken ct)
    {
        var ids = documentIds.Distinct().ToList();
        if (ids.Count == 0) return;
        var docs = await db.Documents.IgnoreQueryFilters().AsNoTracking().Where(d => ids.Contains(d.Id) && d.ProjectId != null)
            .Select(d => new { d.Number, d.FileName, ProjectId = d.ProjectId!.Value }).ToListAsync(ct);
        await RequireAsync(docs.Select(d => (d.ProjectId, $"{d.Number} {d.FileName}")), login, what, ct);
    }

    /// <summary>Wie <see cref="RequireDocumentsAsync"/>, mit Projekt und Bezeichnung je Eintrag (z. B. aus dem Check-in).</summary>
    public async Task RequireAsync(IEnumerable<(Guid ProjectId, string Label)> items, string login, string what, CancellationToken ct)
    {
        var list = items.ToList();
        if (list.Count == 0) return;
        var key = UserService.Key(login);
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.LoginKey == key, ct);
        if (user is { Active: true } && (user.Roles & PdmRole.Admin) != 0) return;

        var projectIds = list.Select(i => i.ProjectId).Distinct().ToList();
        var projects = await db.Projects.AsNoTracking().Where(p => projectIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var problems = new List<string>();
        foreach (var group in list.GroupBy(i => i.ProjectId))
        {
            if (!projects.TryGetValue(group.Key, out var project)) continue;
            var reason = Reason(project, login);
            if (reason is null) continue;
            var labels = group.Select(g => g.Label).Distinct().ToList();
            problems.Add($"Projekt {project.Number}: {reason} ({string.Join(", ", labels.Take(5))}{(labels.Count > 5 ? $" und {labels.Count - 5} weitere" : "")})");
        }
        if (problems.Count > 0)
        {
            throw new PdmException(StatusCodes.Status403Forbidden, PdmProblemCodes.Forbidden,
                $"{what} ist in diesem Projekt nicht erlaubt. Team und Status pflegt der Admin im Projekt.", problems);
        }
    }

    /// <summary>Warum <paramref name="login"/> im Projekt nicht aendern darf (null = darf).</summary>
    public static string? Reason(Project project, string login)
    {
        if (project.Status == ProjectStatus.Closed) return "abgeschlossen – ändern kann nur noch der Admin";
        var team = project.TeamList;
        if (team.Count > 0 && !team.Contains(login.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return $"ändern darf nur das Team ({string.Join(", ", team.Select(Short))})";
        }
        return null;
    }

    private static string Short(string login) => login[(login.LastIndexOf('\\') + 1)..];
}
