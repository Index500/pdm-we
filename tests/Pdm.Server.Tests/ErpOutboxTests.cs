using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Pdm.Client;
using Pdm.Contracts;
using Pdm.Server.Data;
using Pdm.Server.Services;
using Pdm.Server.Services.Erp;

namespace Pdm.Server.Tests;

/// <summary>
/// Ausgangskorb der ERP-Uebergabe: Die Freigabe merkt vor, gesendet wird
/// danach. Faellt das ERP aus, darf die Freigabe davon nichts merken und der
/// Eintrag nicht verloren gehen.
/// </summary>
public sealed class ErpOutboxTests
{
    private const string Alice = "WAGNER\\alice";

    private static Dictionary<string, string> ErpAn => new()
    {
        ["Pdm:Erp:Enabled"] = "true",
        ["Pdm:Erp:ApiKey"] = "weapi_test",
        ["Pdm:Erp:BaseUrl"] = "http://localhost:3001/api/v1",
    };

    private static async Task<Guid> FreigegebenesTeilAsync(PdmTestServer server, TestWorkspace ws)
    {
        var client = server.ClientFor(Alice);
        var datei = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "PART v1");
        var ergebnis = await new CheckInBuilder(ws.Root)
            .AddFile(datei, CadSystem.Inventor, DocumentKind.Part,
                new Dictionary<string, string> { ["Part Number"] = "Blech_1000" })
            .ExecuteAsync(client);
        var id = ergebnis.Result.Files.Single().DocumentId;

        await client.ChangeStateAsync(LifecycleAction.Submit, [id]);
        await client.ChangeStateAsync(LifecycleAction.Release, [id]);
        return id;
    }

    [Fact]
    public async Task Freigabe_merkt_den_Artikel_fuer_das_ERP_vor()
    {
        using var server = new PdmTestServer(ErpAn);
        using var ws = new TestWorkspace();
        await FreigegebenesTeilAsync(server, ws);

        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        var eintraege = await db.ErpOutbox.ToListAsync();

        var eintrag = Assert.Single(eintraege);
        Assert.Equal(ErpOutboxStatus.Queued, eintrag.Status);
        Assert.Equal("Release", eintrag.Trigger);
        Assert.Equal(0, eintrag.Attempts);
    }

    [Fact]
    public async Task Ohne_eingeschaltete_Anbindung_wird_nichts_vorgemerkt()
    {
        using var server = new PdmTestServer();   // Pdm:Erp:Enabled fehlt → aus
        using var ws = new TestWorkspace();
        await FreigegebenesTeilAsync(server, ws);

        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        Assert.Empty(await db.ErpOutbox.ToListAsync());
    }

    [Fact]
    public async Task Zweimal_freigeben_legt_nur_einen_offenen_Eintrag_an()
    {
        using var server = new PdmTestServer(ErpAn);
        using var ws = new TestWorkspace();
        var id = await FreigegebenesTeilAsync(server, ws);

        // Ueberarbeiten und erneut freigeben, bevor der Sender gelaufen ist
        var client = server.ClientFor(Alice);
        await client.ChangeStateAsync(LifecycleAction.Revise, [id]);
        await client.ChangeStateAsync(LifecycleAction.Submit, [id]);
        await client.ChangeStateAsync(LifecycleAction.Release, [id]);

        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        Assert.Single(await db.ErpOutbox.Where(o => o.Status == ErpOutboxStatus.Queued).ToListAsync());
    }

    // ── Senden ──────────────────────────────────────────────────────────────

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> antwort) : HttpMessageHandler
    {
        public int Aufrufe { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Aufrufe++;
            return Task.FromResult(antwort(request));
        }
    }

    private static ErpExportService ExportMit(PdmDbContext db, Handler handler)
    {
        var optionen = Options.Create(new ErpOptions { Enabled = true, ApiKey = "weapi_test" });
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:3001/api/v1/") };
        return new ErpExportService(db, new ErpClient(http, optionen, NullLogger<ErpClient>.Instance),
            optionen, NullLogger<ErpExportService>.Instance);
    }

    private static ErpOutbox OutboxMit(PdmDbContext db, TimeProvider zeit) =>
        new(db, zeit, Options.Create(new ErpOptions { Enabled = true, ApiKey = "weapi_test" }),
            NullLogger<ErpOutbox>.Instance);

    [Fact]
    public async Task Erfolgreiche_Uebergabe_schliesst_den_Eintrag_ab()
    {
        using var server = new PdmTestServer(ErpAn);
        using var ws = new TestWorkspace();
        await FreigegebenesTeilAsync(server, ws);

        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        var handler = new Handler(req => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(req.Method == HttpMethod.Get
                ? """{"success":true,"data":[]}"""
                : """{"success":true,"data":{"id":"erp-1","articleNumber":"A000001","name":"x"}}""",
                System.Text.Encoding.UTF8, "application/json"),
        });

        var (gesendet, gescheitert) = await OutboxMit(db, TimeProvider.System)
            .ProcessDueAsync(ExportMit(db, handler), default);

        Assert.Equal(1, gesendet);
        Assert.Equal(0, gescheitert);
        var eintrag = await db.ErpOutbox.AsNoTracking().SingleAsync();
        Assert.Equal(ErpOutboxStatus.Done, eintrag.Status);
        Assert.NotNull(eintrag.SentAtUtc);
    }

    [Fact]
    public async Task Ausgefallenes_ERP_laesst_den_Eintrag_liegen_und_verschiebt_den_naechsten_Versuch()
    {
        using var server = new PdmTestServer(ErpAn);
        using var ws = new TestWorkspace();
        await FreigegebenesTeilAsync(server, ws);

        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        var handler = new Handler(_ => throw new HttpRequestException("Verbindung abgelehnt"));

        var (gesendet, gescheitert) = await OutboxMit(db, TimeProvider.System)
            .ProcessDueAsync(ExportMit(db, handler), default);

        Assert.Equal(0, gesendet);
        Assert.Equal(0, gescheitert);   // noch nicht aufgegeben, nur verschoben

        var eintrag = await db.ErpOutbox.AsNoTracking().SingleAsync();
        Assert.Equal(ErpOutboxStatus.Queued, eintrag.Status);
        Assert.Equal(1, eintrag.Attempts);
        Assert.True(eintrag.NextAttemptUtc > DateTime.UtcNow);
        Assert.Contains("nicht erreichbar", eintrag.LastError);
    }

    [Fact]
    public async Task Nach_zu_vielen_Versuchen_wird_aufgegeben_und_kann_wiederholt_werden()
    {
        using var server = new PdmTestServer(ErpAn);
        using var ws = new TestWorkspace();
        await FreigegebenesTeilAsync(server, ws);

        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        var handler = new Handler(_ => throw new HttpRequestException("Verbindung abgelehnt"));
        var outbox = OutboxMit(db, TimeProvider.System);

        // Alle Versuche verbrauchen (Wartezeit jeweils wegnehmen)
        for (var i = 0; i < ErpOutbox.MaxAttempts; i++)
        {
            var offen = await db.ErpOutbox.SingleAsync();
            offen.NextAttemptUtc = DateTime.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
            await outbox.ProcessDueAsync(ExportMit(db, handler), default);
        }

        var aufgegeben = await db.ErpOutbox.AsNoTracking().SingleAsync();
        Assert.Equal(ErpOutboxStatus.Failed, aufgegeben.Status);
        Assert.Equal(ErpOutbox.MaxAttempts, aufgegeben.Attempts);

        await outbox.RetryAsync(aufgegeben.Id, default);

        var erneut = await db.ErpOutbox.AsNoTracking().SingleAsync();
        Assert.Equal(ErpOutboxStatus.Queued, erneut.Status);
        Assert.Equal(0, erneut.Attempts);
        Assert.Null(erneut.LastError);
    }

    [Fact]
    public void Wartezeit_waechst_und_bleibt_bei_einer_Stunde_stehen()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), ErpOutbox.Backoff(1));
        Assert.Equal(TimeSpan.FromMinutes(2), ErpOutbox.Backoff(2));
        Assert.Equal(TimeSpan.FromMinutes(8), ErpOutbox.Backoff(4));
        Assert.Equal(TimeSpan.FromMinutes(60), ErpOutbox.Backoff(12));
    }
}
