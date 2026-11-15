using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services.Erp;

/// <summary>Was die Uebergabe getan hat — fuer Rueckmeldung und Protokoll.</summary>
public sealed record ErpExportResult(string ArticleNumber, string ErpArticleId, bool Created);

/// <summary>
/// Uebergibt einen freigegebenen Artikel an das ERP (Konzept §2, "Stuecklisten
/// und ERP-Anbindung").
///
/// Grundsaetze:
/// <list type="bullet">
/// <item>Nur <b>freigegebene</b> Artikel. Was in Arbeit ist, hat im ERP nichts zu suchen.</item>
/// <item><b>Das PDM fuehrt die Artikelnummer.</b> Sie wird als <c>articleNumber</c>
///   uebergeben; das ERP vergibt dann keine eigene.</item>
/// <item><b>Wiederholbar.</b> Zweimal uebergeben aendert nichts — gesucht wird
///   ueber die Nummer, vorhandene Artikel werden aktualisiert.</item>
/// <item><b>Der Preis bleibt dem ERP.</b> Beim Aktualisieren wird er nicht
///   angefasst: Das PDM kennt keine Verkaufspreise, und es waere aergerlich,
///   einen gepflegten Preis mit 0 zu ueberschreiben.</item>
/// </list>
/// </summary>
public sealed class ErpExportService(
    PdmDbContext db,
    ErpClient client,
    IOptions<ErpOptions> options,
    ILogger<ErpExportService> log)
{
    private readonly ErpOptions _options = options.Value;

    public async Task<ErpExportResult> ExportArticleAsync(Guid articleId, CancellationToken ct)
    {
        if (!_options.Enabled)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.NotSupported,
                "Die ERP-Uebergabe ist nicht eingeschaltet (Pdm:Erp:Enabled).");
        }

        var artikel = await db.Articles
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == articleId, ct)
            ?? throw PdmException.NotFound("Artikel nicht gefunden.");

        if (artikel.State != LifecycleState.Released)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.NotEditable,
                $"Artikel {artikel.Number} ist nicht freigegeben ({artikel.State}) — nur freigegebene Artikel gehen ans ERP.");
        }

        var vorhanden = await client.FindArticleByNumberAsync(artikel.Number, ct);

        if (vorhanden is null)
        {
            var angelegt = await client.CreateArticleAsync(new
            {
                articleNumber = artikel.Number,
                name = artikel.Name,
                description = Beschreibung(artikel),
                unit = _options.DefaultUnit,
                // Das PDM kennt keinen Verkaufspreis. 0 ist ehrlicher als ein
                // erfundener Wert; gepflegt wird er im ERP.
                unitPrice = 0,
                category = _options.ArticleCategory,
            }, ct);

            log.LogInformation("Artikel {Nummer} im ERP angelegt ({Id}).", artikel.Number, angelegt.Id);
            return new ErpExportResult(artikel.Number, angelegt.Id, Created: true);
        }

        var aktualisiert = await client.UpdateArticleAsync(vorhanden.Id, new
        {
            name = artikel.Name,
            description = Beschreibung(artikel),
            category = _options.ArticleCategory,
            // unitPrice fehlt hier absichtlich — siehe Klassenkommentar.
        }, ct);

        log.LogInformation("Artikel {Nummer} im ERP aktualisiert ({Id}).", artikel.Number, aktualisiert.Id);
        return new ErpExportResult(artikel.Number, aktualisiert.Id, Created: false);
    }

    /// <summary>
    /// Das ERP verlangt eine Beschreibung. Normbezeichnung zuerst (bei Normteilen
    /// das Aussagekraeftigste), sonst Werkstoff, sonst die Benennung.
    /// </summary>
    private static string Beschreibung(Article artikel)
    {
        if (!string.IsNullOrWhiteSpace(artikel.StandardDesignation)) return artikel.StandardDesignation!;
        if (!string.IsNullOrWhiteSpace(artikel.Material)) return $"{artikel.Name} ({artikel.Material})";
        return artikel.Name;
    }
}
