using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Pdm.Contracts;

namespace Pdm.Client;

/// <summary>Fehler des PDM-Servers mit maschinenlesbarem Code (siehe <see cref="PdmProblemCodes"/>).</summary>
public sealed class PdmClientException(HttpStatusCode status, PdmProblem problem)
    : Exception(problem.Details is { Count: > 0 } d ? problem.Message + " " + string.Join("; ", d) : problem.Message)
{
    public HttpStatusCode Status { get; } = status;

    public PdmProblem Problem { get; } = problem;
}

/// <summary>
/// Zugriff auf den PDM-Server. Duenne, threadsichere Huelle um <see cref="HttpClient"/>.
/// Anmeldung erfolgt ueber den uebergebenen HttpClient (in Betrieb: Windows-Anmeldung, UseDefaultCredentials).
/// </summary>
public sealed class PdmClient(HttpClient http)
{
    /// <summary>Erzeugt einen Client mit Windows-Anmeldung des aktuellen Benutzers.</summary>
    public static PdmClient CreateWithWindowsLogin(Uri serverUri)
    {
        var handler = new HttpClientHandler { UseDefaultCredentials = true };
        return new PdmClient(new HttpClient(handler) { BaseAddress = serverUri, Timeout = TimeSpan.FromMinutes(30) });
    }

    // ------------------------------------------------------------------ Tresor

    public async Task<IReadOnlyList<string>> GetMissingBlobsAsync(IEnumerable<string> hashes, CancellationToken ct = default)
    {
        var response = await PostAsync<MissingBlobsResponse>("api/blobs/missing", new MissingBlobsRequest(hashes.Distinct().ToList()), ct).ConfigureAwait(false);
        return response.Missing;
    }

    public async Task UploadBlobAsync(string hash, string filePath, CancellationToken ct = default)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        using var content = new StreamContent(stream, 1 << 16);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await http.PutAsync("api/blobs/" + hash, content, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    public async Task DownloadBlobAsync(string hash, string targetPath, CancellationToken ct = default)
    {
        using var response = await http.GetAsync("api/blobs/" + hash, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        var dir = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = targetPath + ".pdmtmp";
        using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
        using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
        {
            await source.CopyToAsync(target, 1 << 16, ct).ConfigureAwait(false);
        }
        if (FileHash.Sha256(temp) != hash)
        {
            File.Delete(temp);
            throw new InvalidDataException($"Download beschaedigt: Hash von {targetPath} passt nicht zu {hash}.");
        }
        if (File.Exists(targetPath))
        {
            File.SetAttributes(targetPath, FileAttributes.Normal);
            File.Delete(targetPath);
        }
        File.Move(temp, targetPath);
    }

    // ------------------------------------------------------------------ Einchecken und Abfragen

    public Task<CheckInResult> CheckInAsync(CheckInRequest request, CancellationToken ct = default) =>
        PostAsync<CheckInResult>("api/checkin", request, ct);

    public Task<IReadOnlyList<DocumentSummary>> SearchAsync(string? query = null, string? folder = null, CancellationToken ct = default)
    {
        var url = "api/documents?q=" + Uri.EscapeDataString(query ?? "") + "&folder=" + Uri.EscapeDataString(folder ?? "");
        return GetAsync<IReadOnlyList<DocumentSummary>>(url, ct);
    }

    public Task<DocumentDetail> GetDocumentAsync(Guid id, CancellationToken ct = default) =>
        GetAsync<DocumentDetail>("api/documents/" + id, ct);

    public Task<IReadOnlyList<WhereUsedEntry>> GetWhereUsedAsync(Guid id, bool allVersions = false, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<WhereUsedEntry>>("api/documents/" + id + "/where-used?allVersions=" + (allVersions ? "true" : "false"), ct);

    public Task<DocumentSummary> LockAsync(Guid id, CancellationToken ct = default) =>
        PostAsync<DocumentSummary>("api/documents/" + id + "/lock", null, ct);

    public async Task<DocumentSummary> UnlockAsync(Guid id, CancellationToken ct = default)
    {
        using var response = await http.DeleteAsync("api/documents/" + id + "/lock", ct).ConfigureAwait(false);
        return await ReadAsync<DocumentSummary>(response).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<DocumentSummary>> ChangeStateAsync(LifecycleAction action, IEnumerable<Guid> documentIds, string? comment = null, CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<DocumentSummary>>("api/documents/lifecycle", new LifecycleRequest(documentIds.ToList(), action, comment), ct);

    public async Task<string> NextNumberAsync(string key, CancellationToken ct = default) =>
        (await PostAsync<NextNumberResponse>("api/numbers/" + Uri.EscapeDataString(key) + "/next", null, ct).ConfigureAwait(false)).Number;

    public Task<IReadOnlyList<AuditEntryInfo>> GetAuditAsync(Guid? documentId = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<AuditEntryInfo>>("api/audit" + (documentId is null ? "" : "?documentId=" + documentId), ct);

    // ------------------------------------------------------------------ HTTP-Hilfen

    private async Task<T> GetAsync<T>(string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, ct).ConfigureAwait(false);
        return await ReadAsync<T>(response).ConfigureAwait(false);
    }

    private async Task<T> PostAsync<T>(string url, object? body, CancellationToken ct)
    {
        using var content = new StringContent(body is null ? "{}" : JsonSerializer.Serialize(body, PdmJson.Options), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(url, content, ct).ConfigureAwait(false);
        return await ReadAsync<T>(response).ConfigureAwait(false);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(json, PdmJson.Options)
               ?? throw new InvalidDataException("Leere Antwort vom PDM-Server.");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var text = response.Content is null ? "" : await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        PdmProblem? problem = null;
        try { problem = JsonSerializer.Deserialize<PdmProblem>(text, PdmJson.Options); } catch (JsonException) { }
        throw new PdmClientException(response.StatusCode,
            problem is { Code.Length: > 0 } ? problem : new PdmProblem("http-" + (int)response.StatusCode, $"HTTP {(int)response.StatusCode}: {text}"));
    }
}
