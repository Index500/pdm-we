using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Projekte (= Auftraege) und ihre Zuordnung zu Dokumenten. Zuordnung automatisch ueber den ersten Ordner
/// des Tresorpfads: "25031 - Autohaus Günster .../06_Zeichnungen/..." oder "25031/01_Baugruppe" -> Projekt 25031.
/// </summary>
public sealed partial class ProjectService(PdmDbContext db, TimeProvider time)
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_\-]{0,31}$")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"^([A-Za-z0-9]+)(?:$|[\s_\-])")]
    private static partial Regex LeadingToken();

    /// <summary>
    /// Projektnummer aus dem ersten Ordner eines Tresorpfads (null, wenn keine erkennbar). Wiederholteile gehoeren
    /// keinem Auftrag (0.72.0): Ihr Ordner ergibt nie eine Projektnummer, auch wenn es ein gleichnamiges Projekt gaebe.
    /// </summary>
    public static string? NumberFromFolder(string folderPath)
    {
        var first = Document.NormalizeFolder(folderPath).Split('/').FirstOrDefault();
        if (string.IsNullOrEmpty(first) || RepeatParts.IsFolder(first)) return null;
        var m = LeadingToken().Match(first);
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    public async Task<Project> CreateAsync(ProjectSaveRequest req, string user, CancellationToken ct, bool isAdmin = true)
    {
        var number = Validate(req);
        var team = Team(req.Team);
        if (team is { Length: > 0 } && !isAdmin) throw TeamForbidden();
        if (await db.Projects.AnyAsync(p => p.Number == number, ct))
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Duplicate, $"Projekt {number} existiert bereits.");
        }
        var now = time.GetUtcNow().UtcDateTime;
        var attributes = Clean(req.Attributes);
        attributes.TryAdd(ProjectSettings.DrawingNumbersKey, "ja");   // 0.57.0: neue Projekte nummerieren ihre Zeichnungen fortlaufend
        var project = new Project
        {
            Id = Guid.NewGuid(),
            Number = number,
            Name = req.Name.Trim(),
            Customer = string.IsNullOrWhiteSpace(req.Customer) ? null : req.Customer.Trim(),
            Status = req.Status,
            Attributes = attributes,
            CreatedAtUtc = now,
            Team = team is { Length: > 0 } ? team : null,
            CreatedBy = user,
        };
        db.Projects.Add(project);
        db.AuditEntries.Add(new AuditEntry { TimestampUtc = now, User = user, Action = "ProjectCreate", Details = $"Projekt {number} {project.Name}" });
        await db.SaveChangesAsync(ct);

        // Bereits vorhandene Dokumente im Projektordner nachtraeglich zuordnen
        await AssignUnassignedAsync(project, ct);
        return project;
    }

    public async Task<Project> UpdateAsync(Guid id, ProjectSaveRequest req, string user, CancellationToken ct, bool isAdmin = true)
    {
        var number = Validate(req);
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw PdmException.NotFound("Projekt nicht gefunden.");
        if (number != project.Number)
        {
            throw PdmException.BadRequest("Die Projektnummer kann nicht geändert werden (Dokumente sind darüber zugeordnet).");
        }
        project.Name = req.Name.Trim();
        project.Customer = string.IsNullOrWhiteSpace(req.Customer) ? null : req.Customer.Trim();
        project.Status = req.Status;
        project.Attributes = Clean(req.Attributes);
        var details = $"Projekt {number} {project.Name}";
        if (Team(req.Team) is { } team && !string.Equals(team, project.Team ?? "", StringComparison.OrdinalIgnoreCase))
        {
            if (!isAdmin) throw TeamForbidden();
            details += $", Team: {(team.Length == 0 ? "alle" : team.Replace(";", ", "))}";
            project.Team = team.Length == 0 ? null : team;
        }
        db.AuditEntries.Add(new AuditEntry { TimestampUtc = time.GetUtcNow().UtcDateTime, User = user, Action = "ProjectUpdate", Details = details });
        await db.SaveChangesAsync(ct);
        return project;
    }

    /// <summary>Team normalisiert (";"-Liste, ohne Doppelte), null = nicht angegeben (unveraendert).</summary>
    private static string? Team(IReadOnlyList<string>? team) =>
        team is null ? null : string.Join(";", team.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));

    private static PdmException TeamForbidden() =>
        new(StatusCodes.Status403Forbidden, PdmProblemCodes.Forbidden, "Das Projektteam legt der Admin fest.");

    /// <summary>Projekt fuer einen Tresorordner (null, wenn keines passt).</summary>
    public async Task<Project?> FindForFolderAsync(string folderPath, Dictionary<string, Project?> cache, CancellationToken ct)
    {
        var number = NumberFromFolder(folderPath);
        if (number is null) return null;
        if (!cache.TryGetValue(number, out var project))
        {
            project = await db.Projects.FirstOrDefaultAsync(p => p.Number == number, ct);
            cache[number] = project;
        }
        return project;
    }

    private async Task AssignUnassignedAsync(Project project, CancellationToken ct)
    {
        var candidates = await db.Documents.Where(d => d.ProjectId == null && d.PathKey.StartsWith(project.Number)).ToListAsync(ct);
        var assigned = candidates.Where(d => NumberFromFolder(d.FolderPath) == project.Number).ToList();
        foreach (var doc in assigned) doc.ProjectId = project.Id;
        // Artikel dieser Dokumente (auch die Szenenteile einer HiCAD-Szene) gleich mit (Probelauf 14.11.2026: "Artikel (0)")
        var ids = assigned.Select(d => d.Id).ToList();
        if (ids.Count > 0)
        {
            var articles = await db.Articles.Where(a => a.ProjectId == null && a.MainDocumentId != null && ids.Contains(a.MainDocumentId.Value)).ToListAsync(ct);
            foreach (var a in articles) a.ProjectId = project.Id;
        }
        await db.SaveChangesAsync(ct);
    }

    private static string Validate(ProjectSaveRequest req)
    {
        var number = (req.Number ?? "").Trim().ToUpperInvariant();
        var errors = new List<string>();
        if (!NumberPattern().IsMatch(number)) errors.Add("Projektnummer: 1–32 Zeichen, Buchstaben/Ziffern/'-'/'_', z. B. 25031.");
        if (string.IsNullOrWhiteSpace(req.Name)) errors.Add("Projektbezeichnung fehlt.");
        if (ProjectSettings.CheckSubfolder(ProjectSettings.OrderSubfolder(req.Attributes)) is { } subfolder) errors.Add("Ablage: " + subfolder);
        if (errors.Count > 0) throw PdmException.BadRequest("Projekt ist ungültig.", errors);
        return number;
    }

    private static Dictionary<string, string> Clean(IReadOnlyDictionary<string, string>? values) =>
        values is null
            ? new Dictionary<string, string>()
            : values.Where(v => !string.IsNullOrWhiteSpace(v.Key) && v.Value is not null)
                    .ToDictionary(v => v.Key.Trim(), v => v.Value.Trim());

    public static ProjectInfo ToInfo(Project p, int documentCount) =>
        new(p.Id, p.Number, p.Name, p.Customer, p.Status, p.Attributes, documentCount, p.CreatedAtUtc, p.CreatedBy, p.TeamList);

    /// <summary>Datum fuer Felder im deutschen Format (Ortszeit des Servers).</summary>
    public static string FormatDate(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.GetCultureInfo("de-DE"));
}
