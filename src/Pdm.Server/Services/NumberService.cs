using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Nummernkreise. Jede Nummer wird genau einmal vergeben - auch bei gleichzeitigen Anfragen
/// (optimistische Sperre ueber <see cref="NumberSequence.Revision"/> mit Wiederholung).
/// </summary>
public sealed class NumberService(PdmDbContext db)
{
    /// <summary>Nummernkreis für Dokumentnummern (D000001, D000002 ...).</summary>
    public const string DocumentKey = "DOC";

    /// <summary>Artikelnummern A000001 … (Entscheidung 9).</summary>
    public const string ArticleKey = "ART";

    /// <summary>Freigabepakete P000001 …</summary>
    public const string PackageKey = "PKG";

    /// <summary>
    /// Naechste Nummer ausserhalb einer laufenden Transaktion (eigener SaveChanges-Aufruf).
    /// Format: Dokumente "D000001", Auftraege "&lt;Key&gt;_&lt;lfd. Nr. zweistellig&gt;" wie im bestehenden Schema (z. B. 25007_29).
    /// </summary>
    public async Task<string> NextAsync(string key, CancellationToken ct)
    {
        key = NormalizeKey(key);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var value = await ReserveAsync(key, ct);
                await db.SaveChangesAsync(ct);
                return Format(key, value);
            }
            catch (Exception ex) when (attempt < 20 && DbConflict.IsConflict(ex))
            {
                db.ChangeTracker.Clear();
                await Task.Delay(Random.Shared.Next(5, 25) * attempt, ct);
            }
        }
    }

    /// <summary>
    /// Reserviert eine Nummer innerhalb der aufrufenden Transaktion (ohne SaveChanges).
    /// Der Aufrufer speichert; bei Konkurrenz schlaegt sein SaveChanges fehl und er wiederholt den Vorgang.
    /// </summary>
    public async Task<string> ReserveInTransactionAsync(string key, CancellationToken ct)
    {
        key = NormalizeKey(key);
        return Format(key, await ReserveAsync(key, ct));
    }

    private async Task<long> ReserveAsync(string key, CancellationToken ct)
    {
        var seq = db.NumberSequences.Local.FirstOrDefault(s => s.Key == key)
                  ?? await db.NumberSequences.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (seq is null)
        {
            seq = new NumberSequence { Key = key, NextValue = 1, Revision = 0 };
            db.NumberSequences.Add(seq);
        }
        var value = seq.NextValue;
        seq.NextValue = value + 1;
        seq.Revision++;
        return value;
    }

    private static string NormalizeKey(string key)
    {
        key = key.Trim();
        if (key.Length is 0 or > 64 || key.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_')))
        {
            throw PdmException.BadRequest("Ungültiger Nummernkreis: nur Buchstaben, Ziffern, '-' und '_' (max. 64 Zeichen).");
        }
        return key.ToUpperInvariant();
    }

    private static string Format(string key, long value) => key switch
    {
        DocumentKey => "D" + value.ToString("000000", CultureInfo.InvariantCulture),
        ArticleKey => "A" + value.ToString("000000", CultureInfo.InvariantCulture),
        PackageKey => "P" + value.ToString("000000", CultureInfo.InvariantCulture),
        Pdm.Contracts.DrawingNumbers.Key => Pdm.Contracts.DrawingNumbers.Format(value),
        Pdm.Contracts.PartNumbers.Key => Pdm.Contracts.PartNumbers.Format(value),
        _ => key + "_" + value.ToString("00", CultureInfo.InvariantCulture),
    };
}
