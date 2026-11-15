using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Pdm.Server.Services.Erp;

/// <summary>Verkaufsartikel, wie ihn das ERP liefert.</summary>
public sealed record ErpArticle(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("articleNumber")] string? ArticleNumber,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("category")] string? Category);

/// <summary>Huelle aller ERP-Antworten: <c>{ "success": true, "data": … }</c>.</summary>
internal sealed record ErpEnvelope<T>(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("data")] T? Data);

/// <summary>Wird geworfen, wenn das ERP nicht erreichbar ist oder ablehnt.</summary>
public sealed class ErpException(string message, HttpStatusCode? status = null, Exception? inner = null)
    : Exception(message, inner)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>
/// Schmaler Zugang zur ERP-API. Nur das, was die Uebergabe braucht — kein
/// Versuch, die ganze API abzubilden.
///
/// Der Schluessel geht im Kopf <c>X-API-Key</c> mit; das ERP leitet daraus das
/// Dienstkonto und dessen Modulrechte ab. Ein 403 bedeutet also: dem Konto
/// fehlt ein Modulrecht, nicht etwa, dass der Schluessel falsch waere (das
/// waere 401).
/// </summary>
public sealed class ErpClient(HttpClient http, IOptions<ErpOptions> options, ILogger<ErpClient> log)
{
    private readonly ErpOptions _options = options.Value;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Sucht einen Artikel ueber seine Nummer.
    ///
    /// Das ERP bietet dafuer keinen eigenen Filter, deshalb wird die Liste
    /// geholt und hier verglichen. Bei den Mengen (einige hundert Artikel) ist
    /// das unkritisch; sollte es wachsen, gehoert ein Filter in die ERP-API.
    /// </summary>
    public async Task<ErpArticle?> FindArticleByNumberAsync(string number, CancellationToken ct)
    {
        var all = await GetAsync<List<ErpArticle>>("sales-articles", ct) ?? [];
        return all.FirstOrDefault(a =>
            string.Equals(a.ArticleNumber, number, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<ErpArticle> CreateArticleAsync(object body, CancellationToken ct)
        => await SendAsync<ErpArticle>(HttpMethod.Post, "sales-articles", body, ct)
           ?? throw new ErpException("ERP hat beim Anlegen keinen Artikel zurueckgegeben.");

    public async Task<ErpArticle> UpdateArticleAsync(string id, object body, CancellationToken ct)
        => await SendAsync<ErpArticle>(HttpMethod.Put, $"sales-articles/{id}", body, ct)
           ?? throw new ErpException("ERP hat beim Aktualisieren keinen Artikel zurueckgegeben.");

    private async Task<T?> GetAsync<T>(string pfad, CancellationToken ct)
        => await SendAsync<T>(HttpMethod.Get, pfad, null, ct);

    private async Task<T?> SendAsync<T>(HttpMethod methode, string pfad, object? body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new ErpException("Kein ERP-API-Schluessel hinterlegt (Pdm:Erp:ApiKey).");
        }

        using var anfrage = new HttpRequestMessage(methode, pfad);
        anfrage.Headers.Add("X-API-Key", _options.ApiKey);
        if (body is not null) anfrage.Content = JsonContent.Create(body, options: Json);

        HttpResponseMessage antwort;
        try
        {
            antwort = await http.SendAsync(anfrage, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new ErpException($"ERP nicht erreichbar ({http.BaseAddress}).", null, ex);
        }

        using (antwort)
        {
            if (!antwort.IsSuccessStatusCode)
            {
                var text = await antwort.Content.ReadAsStringAsync(ct);
                var hinweis = antwort.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "API-Schluessel ungueltig oder widerrufen.",
                    HttpStatusCode.Forbidden => "Dem ERP-Dienstkonto fehlt das Modulrecht fuer Artikel.",
                    _ => text.Length > 300 ? text[..300] : text,
                };
                log.LogWarning("ERP {Methode} {Pfad} → {Status}: {Hinweis}", methode, pfad, (int)antwort.StatusCode, hinweis);
                throw new ErpException($"ERP antwortete mit {(int)antwort.StatusCode}: {hinweis}", antwort.StatusCode);
            }

            var huelle = await antwort.Content.ReadFromJsonAsync<ErpEnvelope<T>>(Json, ct);
            return huelle is null ? default : huelle.Data;
        }
    }
}
