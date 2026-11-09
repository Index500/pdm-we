using Microsoft.EntityFrameworkCore;

namespace Pdm.Server.Services;

/// <summary>Erkennt Schreibkonflikte paralleler Anfragen, bei denen eine Wiederholung sinnvoll ist.</summary>
public static class DbConflict
{
    /// <summary>
    /// True bei optimistischem Sperrkonflikt oder Verletzung eines eindeutigen Index
    /// (PostgreSQL 23505 / SQLite UNIQUE), z. B. wenn zwei Anfragen gleichzeitig denselben Datensatz anlegen.
    /// </summary>
    public static bool IsConflict(Exception ex) => ex switch
    {
        DbUpdateConcurrencyException => true,
        DbUpdateException { InnerException: { } inner } =>
            inner.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase)
            || inner.Message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase)
            || inner.Message.Contains("23505", StringComparison.Ordinal),
        _ => false,
    };
}
