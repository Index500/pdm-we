using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services.Erp;

/// <summary>Ein Eintrag im Ausgangskorb, wie ihn die Oberflaeche zeigt.</summary>
public sealed record ErpOutboxItem(
    Guid Id,
    Guid ArticleId,
    string ArticleNumber,
    string Status,
    string Trigger,
    int Attempts,
    DateTime CreatedAtUtc,
    DateTime NextAttemptUtc,
    DateTime? SentAtUtc,
    string? LastError);

/// <summary>
/// Ausgangskorb der ERP-Uebergabe.
///
/// Die Freigabe merkt hier nur vor (in derselben Transaktion — ohne Freigabe
/// kein Eintrag, genau wie bei den Ableitungen). Gesendet wird danach im
/// Hintergrund, mit wachsendem Abstand zwischen den Versuchen.
///
/// Warum nicht die vorhandene Job-Tabelle: Die ist fest auf Ableitungen
/// zugeschnitten (Dokument, Version, Format) und wird vom Worker-Prozess
/// abgeholt. Die ERP-Uebergabe braucht keinen Worker mit CAD-Installation,
/// nur einen HTTP-Aufruf.
/// </summary>
public sealed class ErpOutbox(PdmDbContext db, TimeProvider time, IOptions<ErpOptions> options, ILogger<ErpOutbox> log)
{
    private readonly ErpOptions _options = options.Value;

    /// <summary>Nach so vielen vergeblichen Versuchen bleibt der Eintrag liegen.</summary>
    public const int MaxAttempts = 8;

    /// <summary>
    /// Wartezeit vor dem naechsten Versuch: 1, 2, 4, 8 … Minuten, hoechstens eine Stunde.
    /// Ein kurzer Ausfall ist so schnell aufgeholt, ein laengerer belastet nichts.
    /// </summary>
    public static TimeSpan Backoff(int attempts) =>
        TimeSpan.FromMinutes(Math.Min(60, Math.Pow(2, Math.Max(0, attempts - 1))));

    /// <summary>
    /// Merkt die Artikel der freigegebenen Dokumente vor.
    ///
    /// Aufruf INNERHALB der Freigabe-Transaktion; <c>SaveChanges</c> macht der
    /// Aufrufer.
    /// </summary>
    public async Task EnqueueForReleaseAsync(IEnumerable<Document> documents, CancellationToken ct)
    {
        if (!_options.Enabled) return;

        var docIds = documents.Select(d => d.Id).ToList();
        if (docIds.Count == 0) return;

        var artikel = await db.Articles
            .Where(a => a.MainDocumentId != null && docIds.Contains(a.MainDocumentId.Value))
            .Select(a => new { a.Id, a.Number })
            .ToListAsync(ct);
        if (artikel.Count == 0) return;

        var ids = artikel.Select(a => a.Id).ToList();
        var schonVorgemerkt = await db.ErpOutbox
            .Where(o => ids.Contains(o.ArticleId) && o.Status == ErpOutboxStatus.Queued)
            .Select(o => o.ArticleId)
            .ToListAsync(ct);

        var jetzt = time.GetUtcNow().UtcDateTime;
        foreach (var a in artikel.Where(a => !schonVorgemerkt.Contains(a.Id)))
        {
            db.ErpOutbox.Add(new ErpOutboxEntry
            {
                Id = Guid.NewGuid(),
                ArticleId = a.Id,
                ArticleNumber = a.Number,
                Trigger = "Release",
                CreatedAtUtc = jetzt,
                NextAttemptUtc = jetzt,
            });
        }
    }

    /// <summary>Faellige Eintraege senden. Gibt zurueck, wie viele erledigt und wie viele gescheitert sind.</summary>
    public async Task<(int Sent, int Failed)> ProcessDueAsync(ErpExportService export, CancellationToken ct)
    {
        if (!_options.Enabled) return (0, 0);

        var jetzt = time.GetUtcNow().UtcDateTime;
        var faellig = await db.ErpOutbox
            .Where(o => o.Status == ErpOutboxStatus.Queued && o.NextAttemptUtc <= jetzt)
            .OrderBy(o => o.CreatedAtUtc)
            .Take(50)
            .ToListAsync(ct);

        var gesendet = 0;
        var gescheitert = 0;

        foreach (var eintrag in faellig)
        {
            eintrag.Attempts++;
            try
            {
                await export.ExportArticleAsync(eintrag.ArticleId, ct);
                eintrag.Status = ErpOutboxStatus.Done;
                eintrag.SentAtUtc = time.GetUtcNow().UtcDateTime;
                eintrag.LastError = null;
                gesendet++;
            }
            catch (Exception ex) when (ex is ErpException or PdmException)
            {
                eintrag.LastError = ex.Message.Length > 3900 ? ex.Message[..3900] : ex.Message;

                if (eintrag.Attempts >= MaxAttempts)
                {
                    eintrag.Status = ErpOutboxStatus.Failed;
                    gescheitert++;
                    log.LogWarning("ERP-Uebergabe von {Nummer} nach {Versuche} Versuchen aufgegeben: {Fehler}",
                        eintrag.ArticleNumber, eintrag.Attempts, ex.Message);
                }
                else
                {
                    eintrag.NextAttemptUtc = time.GetUtcNow().UtcDateTime + Backoff(eintrag.Attempts);
                    log.LogInformation("ERP-Uebergabe von {Nummer} fehlgeschlagen (Versuch {Versuch}), naechster Versuch {Zeit}: {Fehler}",
                        eintrag.ArticleNumber, eintrag.Attempts, eintrag.NextAttemptUtc, ex.Message);
                }
            }
        }

        if (faellig.Count > 0) await db.SaveChangesAsync(ct);
        return (gesendet, gescheitert);
    }

    /// <summary>Einen aufgegebenen Eintrag erneut einreihen.</summary>
    public async Task RetryAsync(Guid id, CancellationToken ct)
    {
        var eintrag = await db.ErpOutbox.FirstOrDefaultAsync(o => o.Id == id, ct)
            ?? throw PdmException.NotFound("Eintrag nicht gefunden.");

        eintrag.Status = ErpOutboxStatus.Queued;
        eintrag.Attempts = 0;
        eintrag.NextAttemptUtc = time.GetUtcNow().UtcDateTime;
        eintrag.LastError = null;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Einen Artikel von Hand vormerken (ohne Freigabe-Transaktion).</summary>
    public async Task<ErpOutboxItem> EnqueueManualAsync(Guid articleId, CancellationToken ct)
    {
        var artikel = await db.Articles.FirstOrDefaultAsync(a => a.Id == articleId, ct)
            ?? throw PdmException.NotFound("Artikel nicht gefunden.");

        var offen = await db.ErpOutbox
            .FirstOrDefaultAsync(o => o.ArticleId == articleId && o.Status == ErpOutboxStatus.Queued, ct);
        if (offen is not null) return Zeige(offen);

        var jetzt = time.GetUtcNow().UtcDateTime;
        var eintrag = new ErpOutboxEntry
        {
            Id = Guid.NewGuid(),
            ArticleId = artikel.Id,
            ArticleNumber = artikel.Number,
            Trigger = "Manual",
            CreatedAtUtc = jetzt,
            NextAttemptUtc = jetzt,
        };
        db.ErpOutbox.Add(eintrag);
        await db.SaveChangesAsync(ct);
        return Zeige(eintrag);
    }

    /// <summary>Offene und gescheiterte Eintraege, neueste zuerst.</summary>
    public async Task<List<ErpOutboxItem>> ListAsync(bool includeDone, CancellationToken ct)
    {
        var abfrage = db.ErpOutbox.AsNoTracking().AsQueryable();
        if (!includeDone) abfrage = abfrage.Where(o => o.Status != ErpOutboxStatus.Done);
        var eintraege = await abfrage.OrderByDescending(o => o.CreatedAtUtc).Take(200).ToListAsync(ct);
        return eintraege.Select(Zeige).ToList();
    }

    private static ErpOutboxItem Zeige(ErpOutboxEntry o) => new(
        o.Id, o.ArticleId, o.ArticleNumber, o.Status.ToString(), o.Trigger,
        o.Attempts, o.CreatedAtUtc, o.NextAttemptUtc, o.SentAtUtc, o.LastError);
}
