using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Pdm.Contracts;
using Pdm.Server.Data;
using Pdm.Server.Services;
using Pdm.Server.Services.Erp;

namespace Pdm.Server.Tests;

/// <summary>
/// Uebergabe freigegebener Artikel an das Wagner-ERP.
///
/// Das ERP wird hier nicht wirklich aufgerufen — ein gestellter HTTP-Handler
/// nimmt die Anfragen entgegen und merkt sich, was geschickt wurde. Geprueft
/// wird also genau das, was der Dienst dem ERP zumutet.
/// </summary>
public sealed class ErpExportTests
{
    /// <summary>Nimmt Anfragen entgegen und antwortet nach Drehbuch.</summary>
    private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> antwort) : HttpMessageHandler
    {
        public List<(HttpMethod Methode, string Pfad, string Rumpf)> Anfragen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var rumpf = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Anfragen.Add((request.Method, request.RequestUri!.AbsolutePath, rumpf));
            return antwort(request, rumpf);
        }
    }

    private static HttpResponseMessage Json(string inhalt, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(inhalt, Encoding.UTF8, "application/json") };

    private static (ErpExportService Dienst, StubHandler Handler) Aufbau(
        PdmDbContext db,
        Func<HttpRequestMessage, string, HttpResponseMessage> antwort,
        bool aktiv = true,
        string schluessel = "weapi_test")
    {
        var optionen = Options.Create(new ErpOptions
        {
            Enabled = aktiv,
            ApiKey = schluessel,
            BaseUrl = "http://localhost:3001/api/v1",
            ArticleCategory = "PDM",
        });
        var handler = new StubHandler(antwort);
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:3001/api/v1/") };
        var client = new ErpClient(http, optionen, NullLogger<ErpClient>.Instance);
        return (new ErpExportService(db, client, optionen, NullLogger<ErpExportService>.Instance), handler);
    }

    private static async Task<Article> ArtikelAnlegen(PdmDbContext db, LifecycleState status, string nummer = "A000042")
    {
        var artikel = new Article
        {
            Id = Guid.NewGuid(),
            Number = nummer,
            Name = "Diagonale Abstützung",
            Kind = ArticleKind.Part,
            State = status,
            Revision = "001",
            CreatedAtUtc = DateTime.UtcNow,
            CreatedBy = "WAGNER\\alice",
        };
        db.Articles.Add(artikel);
        await db.SaveChangesAsync();
        return artikel;
    }

    [Fact]
    public async Task Unbekannter_Artikel_wird_im_ERP_angelegt()
    {
        using var server = new PdmTestServer();
        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        var artikel = await ArtikelAnlegen(db, LifecycleState.Released);

        var (dienst, handler) = Aufbau(db, (req, _) => req.Method == HttpMethod.Get
            ? Json("""{"success":true,"data":[]}""")
            : Json("""{"success":true,"data":{"id":"erp-1","articleNumber":"A000042","name":"Diagonale Abstützung"}}""",
                HttpStatusCode.Created));

        var ergebnis = await dienst.ExportArticleAsync(artikel.Id, default);

        Assert.True(ergebnis.Created);
        Assert.Equal("A000042", ergebnis.ArticleNumber);

        var angelegt = handler.Anfragen.Single(a => a.Methode == HttpMethod.Post);
        using var rumpf = JsonDocument.Parse(angelegt.Rumpf);
        Assert.Equal("A000042", rumpf.RootElement.GetProperty("articleNumber").GetString());
        Assert.Equal("PDM", rumpf.RootElement.GetProperty("category").GetString());
        // Das PDM kennt keinen Verkaufspreis — 0 statt eines erfundenen Werts.
        Assert.Equal(0, rumpf.RootElement.GetProperty("unitPrice").GetInt32());
    }

    [Fact]
    public async Task Bekannter_Artikel_wird_aktualisiert_und_behaelt_seinen_Preis()
    {
        using var server = new PdmTestServer();
        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        var artikel = await ArtikelAnlegen(db, LifecycleState.Released);

        var (dienst, handler) = Aufbau(db, (req, _) => req.Method == HttpMethod.Get
            ? Json("""{"success":true,"data":[{"id":"erp-7","articleNumber":"A000042","name":"alt"}]}""")
            : Json("""{"success":true,"data":{"id":"erp-7","articleNumber":"A000042","name":"Diagonale Abstützung"}}"""));

        var ergebnis = await dienst.ExportArticleAsync(artikel.Id, default);

        Assert.False(ergebnis.Created);
        Assert.Equal("erp-7", ergebnis.ErpArticleId);

        var geaendert = handler.Anfragen.Single(a => a.Methode == HttpMethod.Put);
        Assert.Contains("/sales-articles/erp-7", geaendert.Pfad);
        // Der im ERP gepflegte Preis darf nicht ueberschrieben werden.
        Assert.DoesNotContain("unitPrice", geaendert.Rumpf);
    }

    [Fact]
    public async Task Zweimal_uebergeben_legt_nichts_doppelt_an()
    {
        using var server = new PdmTestServer();
        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        var artikel = await ArtikelAnlegen(db, LifecycleState.Released);

        var imErp = new List<string>();
        var (dienst, handler) = Aufbau(db, (req, _) =>
        {
            if (req.Method == HttpMethod.Get)
            {
                return Json(imErp.Count == 0
                    ? """{"success":true,"data":[]}"""
                    : """{"success":true,"data":[{"id":"erp-1","articleNumber":"A000042","name":"Diagonale Abstützung"}]}""");
            }
            if (req.Method == HttpMethod.Post) imErp.Add("A000042");
            return Json("""{"success":true,"data":{"id":"erp-1","articleNumber":"A000042","name":"Diagonale Abstützung"}}""");
        });

        var erst = await dienst.ExportArticleAsync(artikel.Id, default);
        var zweit = await dienst.ExportArticleAsync(artikel.Id, default);

        Assert.True(erst.Created);
        Assert.False(zweit.Created);
        Assert.Single(handler.Anfragen, a => a.Methode == HttpMethod.Post);
    }

    [Fact]
    public async Task Nicht_freigegebene_Artikel_gehen_nicht_ans_ERP()
    {
        using var server = new PdmTestServer();
        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        var artikel = await ArtikelAnlegen(db, LifecycleState.InWork);

        var (dienst, handler) = Aufbau(db, (_, _) => Json("""{"success":true,"data":[]}"""));

        var fehler = await Assert.ThrowsAsync<PdmException>(() => dienst.ExportArticleAsync(artikel.Id, default));
        Assert.Contains("nicht freigegeben", fehler.Message);
        Assert.Empty(handler.Anfragen);
    }

    [Fact]
    public async Task Ohne_Einschalten_passiert_nichts()
    {
        using var server = new PdmTestServer();
        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        var artikel = await ArtikelAnlegen(db, LifecycleState.Released);

        var (dienst, handler) = Aufbau(db, (_, _) => Json("""{"success":true,"data":[]}"""), aktiv: false);

        await Assert.ThrowsAsync<PdmException>(() => dienst.ExportArticleAsync(artikel.Id, default));
        Assert.Empty(handler.Anfragen);
    }

    [Fact]
    public async Task Fehlende_Modulrechte_im_ERP_werden_verstaendlich_gemeldet()
    {
        using var server = new PdmTestServer();
        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        var artikel = await ArtikelAnlegen(db, LifecycleState.Released);

        var (dienst, _) = Aufbau(db, (_, _) => Json("""{"success":false}""", HttpStatusCode.Forbidden));

        var fehler = await Assert.ThrowsAsync<ErpException>(() => dienst.ExportArticleAsync(artikel.Id, default));
        Assert.Equal(HttpStatusCode.Forbidden, fehler.Status);
        Assert.Contains("Modulrecht", fehler.Message);
    }

    [Fact]
    public async Task Ohne_Schluessel_wird_gar_nicht_erst_gesendet()
    {
        using var server = new PdmTestServer();
        using var bereich = server.Services.CreateScope();
        var db = bereich.ServiceProvider.GetRequiredService<PdmDbContext>();
        var artikel = await ArtikelAnlegen(db, LifecycleState.Released);

        var (dienst, handler) = Aufbau(db, (_, _) => Json("""{"success":true,"data":[]}"""), schluessel: "");

        var fehler = await Assert.ThrowsAsync<ErpException>(() => dienst.ExportArticleAsync(artikel.Id, default));
        Assert.Contains("API-Schluessel", fehler.Message);
        Assert.Empty(handler.Anfragen);
    }
}
