using Microsoft.Extensions.Options;

namespace Pdm.Server.Services.Erp;

/// <summary>
/// Sendet den Ausgangskorb im Hintergrund.
///
/// Laeuft nur, wenn die Anbindung eingeschaltet ist. Faellt das ERP aus,
/// sammeln sich die Eintraege an und gehen raus, sobald es wieder antwortet —
/// die Freigabe im PDM merkt davon nichts.
/// </summary>
public sealed class ErpOutboxSender(
    IServiceProvider services,
    IOptions<ErpOptions> options,
    ILogger<ErpOutboxSender> log) : BackgroundService
{
    /// <summary>Abstand zwischen zwei Durchlaeufen. Die Wartezeit je Eintrag regelt der Ausgangskorb selbst.</summary>
    private static readonly TimeSpan Takt = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            log.LogInformation("ERP-Uebergabe ist nicht eingeschaltet — der Ausgangskorb bleibt stehen.");
            return;
        }

        log.LogInformation("Ausgangskorb der ERP-Uebergabe gestartet (Takt {Takt}).", Takt);

        using var timer = new PeriodicTimer(Takt);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var bereich = services.CreateScope();
                var outbox = bereich.ServiceProvider.GetRequiredService<ErpOutbox>();
                var export = bereich.ServiceProvider.GetRequiredService<ErpExportService>();

                var (gesendet, gescheitert) = await outbox.ProcessDueAsync(export, stoppingToken);
                if (gesendet > 0 || gescheitert > 0)
                {
                    log.LogInformation("Ausgangskorb: {Gesendet} uebergeben, {Gescheitert} aufgegeben.", gesendet, gescheitert);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                // Ein Fehler darf den Sender nicht beenden — sonst bliebe der
                // Ausgangskorb bis zum naechsten Serverstart liegen.
                log.LogError(ex, "Durchlauf des ERP-Ausgangskorbs fehlgeschlagen.");
            }

            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
