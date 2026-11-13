using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>Einstellungen fuer Rollen (Abschnitt "Pdm:Roles").</summary>
public sealed class RoleOptions
{
    /// <summary>Rollen fuer neue Benutzer bei der ersten Anmeldung, z. B. "Designer" oder "Designer, Reviewer".</summary>
    public PdmRole NewUserRoles { get; set; } = PdmRole.Designer;
}

/// <summary>
/// Benutzer und Rollen (E12). Benutzer entstehen bei der ersten Anmeldung. Solange es keinen aktiven Admin gibt, wird der
/// naechste angemeldete Benutzer Admin mit allen Rollen - so sperrt sich nach dem Update niemand aus (auf dem CAD-Rechner
/// ist das der, der den Explorer zuerst oeffnet). Admin darf alles.
/// </summary>
public sealed class UserService(PdmDbContext db, TimeProvider time, IOptions<RoleOptions> options, ILogger<UserService> log)
{
    private readonly Dictionary<string, PdmUser> _cache = new(StringComparer.OrdinalIgnoreCase);

    public static string Key(string login) => login.Trim().ToUpperInvariant();

    /// <summary>Angemeldeter Benutzer; legt ihn bei der ersten Anmeldung an.</summary>
    public async Task<PdmUser> CurrentAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        var login = principal.Identity?.Name;
        if (string.IsNullOrWhiteSpace(login)) throw new PdmException(StatusCodes.Status401Unauthorized, "unauthorized", "Nicht angemeldet.");
        if (_cache.TryGetValue(login, out var cached)) return cached;
        var key = Key(login);
        var user = await db.Users.FirstOrDefaultAsync(u => u.LoginKey == key, ct);
        var now = time.GetUtcNow().UtcDateTime;
        if (user is null)
        {
            var hasAdmin = await db.Users.AnyAsync(u => u.Active && ((int)u.Roles & (int)PdmRole.Admin) != 0, ct);
            user = new PdmUser
            {
                Id = Guid.NewGuid(),
                Login = login.Trim(),
                LoginKey = key,
                DisplayName = login[(login.LastIndexOf('\\') + 1)..],
                Roles = hasAdmin ? options.Value.NewUserRoles : PdmRole.Admin | PdmRole.Designer | PdmRole.Reviewer,
                CreatedAtUtc = now,
                LastSeenUtc = now,
            };
            db.Users.Add(user);
            db.AuditEntries.Add(new AuditEntry
            {
                TimestampUtc = now, User = user.Login, Action = "UserCreated",
                Details = $"{user.Login} bei der ersten Anmeldung angelegt: {Texts.Roles(user.Roles)}",
            });
            try
            {
                await db.SaveChangesAsync(ct);
                log.LogInformation("Benutzer {Login} angelegt ({Roles})", user.Login, user.Roles);
            }
            catch (DbUpdateException)
            {
                // Gleichzeitige erste Anfrage desselben Benutzers: der andere war schneller
                db.ChangeTracker.Clear();
                user = await db.Users.FirstAsync(u => u.LoginKey == key, ct);
            }
        }
        else if (user.LastSeenUtc is null || now - user.LastSeenUtc > TimeSpan.FromMinutes(5))
        {
            user.LastSeenUtc = now;
            await db.SaveChangesAsync(ct);
        }
        _cache[login] = user;
        return user;
    }

    /// <summary>Recht pruefen: Der Benutzer braucht eine der Rollen (Admin darf alles), sonst 403 mit verstaendlicher Meldung.</summary>
    public async Task<PdmUser> RequireAsync(ClaimsPrincipal principal, PdmRole anyOf, string what, CancellationToken ct)
    {
        var user = await CurrentAsync(principal, ct);
        if (!ToInfo(user).Has(anyOf))
        {
            throw new PdmException(StatusCodes.Status403Forbidden, PdmProblemCodes.Forbidden,
                user.Active
                    ? $"{what} braucht die Rolle {Texts.Roles(anyOf, " oder ")}. Rollen von {user.DisplayName}: {Texts.Roles(user.Roles)}. Rollen vergibt der Admin."
                    : $"Der Benutzer {user.Login} ist gesperrt.");
        }
        return user;
    }

    /// <summary>Recht fuer einen Statuswechsel: Pruefen/Freigeben/Zurueckweisen/Ungueltig = Pruefer, sonst Konstrukteur.</summary>
    public static PdmRole RoleFor(LifecycleAction action) => action switch
    {
        LifecycleAction.Release or LifecycleAction.Reject or LifecycleAction.Obsolete => PdmRole.Reviewer,
        _ => PdmRole.Designer,
    };

    public async Task<List<UserInfo>> ListAsync(CancellationToken ct) =>
        (await db.Users.AsNoTracking().OrderBy(u => u.DisplayName).ToListAsync(ct)).Select(ToInfo).ToList();

    /// <summary>Benutzer anlegen oder aendern (Admin). Der letzte aktive Admin kann sich nicht selbst entmachten.</summary>
    public async Task<UserInfo> SaveAsync(UserSaveRequest request, string admin, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Login) || !request.Login.Contains('\\'))
        {
            throw PdmException.BadRequest("Anmeldename wie in Windows angeben, z. B. WAGNER\\mmuster.");
        }
        var key = Key(request.Login);
        var user = await db.Users.FirstOrDefaultAsync(u => u.LoginKey == key, ct);
        var now = time.GetUtcNow().UtcDateTime;
        var before = user is null ? "neu" : $"{Texts.Roles(user.Roles)}{(user.Active ? "" : ", gesperrt")}";
        if (user is not null && (user.Roles & PdmRole.Admin) != 0 && user.Active
            && ((request.Roles & PdmRole.Admin) == 0 || !request.Active)
            && !await db.Users.AnyAsync(u => u.Id != user.Id && u.Active && ((int)u.Roles & (int)PdmRole.Admin) != 0, ct))
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.InvalidTransition,
                "Es muss mindestens einen aktiven Admin geben. Zuerst einem anderen Benutzer die Rolle Admin geben.");
        }
        if (user is null)
        {
            user = new PdmUser { Id = Guid.NewGuid(), Login = request.Login.Trim(), LoginKey = key, CreatedAtUtc = now };
            db.Users.Add(user);
        }
        user.DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? user.Login[(user.Login.LastIndexOf('\\') + 1)..] : request.DisplayName.Trim();
        user.Roles = request.Roles;
        user.Active = request.Active;
        db.AuditEntries.Add(new AuditEntry
        {
            TimestampUtc = now, User = admin, Action = "UserChanged",
            Details = $"{user.Login}: {before} → {Texts.Roles(user.Roles)}{(user.Active ? "" : ", gesperrt")}",
        });
        await db.SaveChangesAsync(ct);
        _cache.Clear();
        return ToInfo(user);
    }

    public static UserInfo ToInfo(PdmUser u) => new(u.Login, u.DisplayName, u.Roles, u.Active, u.CreatedAtUtc, u.LastSeenUtc);
}
