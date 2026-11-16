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

    /// <summary>Serverinfo ohne Anmeldung (Version, Schnittstellenstand).</summary>
    public Task<ServerInfo> GetServerInfoAsync(CancellationToken ct = default) => GetAsync<ServerInfo>("api/info", ct);

    public Task<CheckInResult> CheckInAsync(CheckInRequest request, CancellationToken ct = default) =>
        PostAsync<CheckInResult>("api/checkin", request, ct);

    public Task<IReadOnlyList<DocumentSummary>> SearchAsync(string? query = null, string? folder = null, Guid? projectId = null, CancellationToken ct = default)
    {
        var url = "api/documents?q=" + Uri.EscapeDataString(query ?? "") + "&folder=" + Uri.EscapeDataString(folder ?? "")
                  + (projectId is null ? "" : "&projectId=" + projectId);
        return GetAsync<IReadOnlyList<DocumentSummary>>(url, ct);
    }

    /// <summary>Suche mit den Filtern einer Ansicht (E11): Status, Art, Klasse, Mappe, nur ausgecheckte.</summary>
    public Task<IReadOnlyList<DocumentSummary>> SearchAsync(DocumentFilter filter, CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<DocumentSummary>>("api/documents/search", filter, ct);

    /// <summary>Feldwerte (PDM-Wert, sonst Wert in der Datei) fuer Liste und Export.</summary>
    public Task<IReadOnlyList<DocumentFieldValues>> GetFieldValuesAsync(IEnumerable<Guid> documentIds, CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<DocumentFieldValues>>("api/documents/field-values", new FieldValuesRequest(documentIds.ToList()), ct);

    // ------------------------------------------------------------------ Arbeitsbereich, Merkliste (E13)

    /// <summary>Stand aller Dokumente unter einem Ordner (z. B. "25031 - Autohaus ...") fuer den Abgleich mit den lokalen Dateien.</summary>
    public Task<IReadOnlyList<WorkspaceEntry>> GetWorkspaceAsync(string folder, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<WorkspaceEntry>>("api/documents/workspace?folder=" + Uri.EscapeDataString(folder), ct);

    /// <summary>Vormerken: in die persoenliche Mappe "Merkliste".</summary>
    public async Task<int> BookmarkAsync(IEnumerable<Guid> documentIds, CancellationToken ct = default) =>
        (await PostAsync<CountResult>("api/bookmarks", new CollectionItemsRequest(documentIds.ToList()), ct).ConfigureAwait(false)).Added;

    // ------------------------------------------------------------------ Klassen, Ansichten, Mappen (E11)

    public Task<IReadOnlyList<ClassInfo>> GetClassesAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<ClassInfo>>("api/classes", ct);

    public Task<ClassInfo> SaveClassAsync(ClassSaveRequest request, CancellationToken ct = default) =>
        SendAsync<ClassInfo>(HttpMethod.Put, "api/classes", request, ct);

    public async Task SetDocumentClassAsync(Guid documentId, Guid? classId, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"api/documents/{documentId}/class")
        {
            Content = new StringContent(JsonSerializer.Serialize(new SetClassRequest(classId), PdmJson.Options), Encoding.UTF8, "application/json"),
        };
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<ViewInfo>> GetViewsAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<ViewInfo>>("api/views", ct);

    public Task<ViewInfo> SaveViewAsync(ViewSaveRequest request, CancellationToken ct = default) =>
        SendAsync<ViewInfo>(HttpMethod.Put, "api/views", request, ct);

    public async Task DeleteViewAsync(Guid id, CancellationToken ct = default)
    {
        using var response = await http.DeleteAsync($"api/views/{id}", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<CollectionInfo>> GetCollectionsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<CollectionInfo>>("api/collections", ct);

    public Task<CollectionInfo> SaveCollectionAsync(CollectionSaveRequest request, CancellationToken ct = default) =>
        SendAsync<CollectionInfo>(HttpMethod.Put, "api/collections", request, ct);

    public async Task DeleteCollectionAsync(Guid id, CancellationToken ct = default)
    {
        using var response = await http.DeleteAsync($"api/collections/{id}", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    public async Task<int> AddToCollectionAsync(Guid id, IEnumerable<Guid> documentIds, CancellationToken ct = default) =>
        (await PostAsync<CountResult>($"api/collections/{id}/add", new CollectionItemsRequest(documentIds.ToList()), ct).ConfigureAwait(false)).Added;

    public async Task<int> RemoveFromCollectionAsync(Guid id, IEnumerable<Guid> documentIds, CancellationToken ct = default) =>
        (await PostAsync<CountResult>($"api/collections/{id}/remove", new CollectionItemsRequest(documentIds.ToList()), ct).ConfigureAwait(false)).Removed;

    private sealed record CountResult(int Added, int Removed);

    /// <summary>Vorschaubild (PNG) der neuesten oder einer bestimmten Version; null, wenn keines vorhanden ist.</summary>
    public async Task<byte[]?> GetPreviewAsync(Guid documentId, int? version = null, CancellationToken ct = default)
    {
        using var response = await http.GetAsync("api/documents/" + documentId + "/preview" + (version is null ? "" : "?version=" + version), ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ Projekte und Felder

    public Task<IReadOnlyList<ProjectInfo>> GetProjectsAsync(string? query = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ProjectInfo>>("api/projects?q=" + Uri.EscapeDataString(query ?? ""), ct);

    public Task<ProjectInfo> CreateProjectAsync(ProjectSaveRequest request, CancellationToken ct = default) =>
        PostAsync<ProjectInfo>("api/projects", request, ct);

    public Task<ProjectInfo> UpdateProjectAsync(Guid id, ProjectSaveRequest request, CancellationToken ct = default) =>
        SendAsync<ProjectInfo>(HttpMethod.Put, "api/projects/" + id, request, ct);

    public Task<IReadOnlyList<FieldDefinitionInfo>> GetFieldDefinitionsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<FieldDefinitionInfo>>("api/fields", ct);

    public Task<IReadOnlyList<DocumentFieldInfo>> GetFieldsAsync(Guid documentId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DocumentFieldInfo>>("api/documents/" + documentId + "/fields", ct);

    public Task<IReadOnlyList<DocumentFieldInfo>> SetFieldsAsync(Guid documentId, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default) =>
        SendAsync<IReadOnlyList<DocumentFieldInfo>>(HttpMethod.Put, "api/documents/" + documentId + "/fields", new SetFieldsRequest(values), ct);

    public Task<DocumentDetail> GetDocumentAsync(Guid id, CancellationToken ct = default) =>
        GetAsync<DocumentDetail>("api/documents/" + id, ct);

    /// <summary>Zeichnungen eines Modells bzw. Modelle einer Zeichnung (mit Hinweis, ob die Zeichnung aktuell ist).</summary>
    public Task<IReadOnlyList<DrawingRelation>> GetDrawingsAsync(Guid id, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DrawingRelation>>($"api/documents/{id}/drawings", ct);

    /// <summary>Blaetter einer Zeichnung (neueste oder bestimmte Version).</summary>
    public Task<IReadOnlyList<SheetInfo>> GetSheetsAsync(Guid id, int? version = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<SheetInfo>>($"api/documents/{id}/sheets" + (version is null ? "" : $"?version={version}"), ct);

    public Task<IReadOnlyList<WhereUsedEntry>> GetWhereUsedAsync(Guid id, bool allVersions = false, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<WhereUsedEntry>>("api/documents/" + id + "/where-used?allVersions=" + (allVersions ? "true" : "false"), ct);

    public Task<DocumentSummary> LockAsync(Guid id, CancellationToken ct = default) =>
        PostAsync<DocumentSummary>("api/documents/" + id + "/lock", null, ct);

    public async Task<DocumentSummary> UnlockAsync(Guid id, CancellationToken ct = default)
    {
        using var response = await http.DeleteAsync("api/documents/" + id + "/lock", ct).ConfigureAwait(false);
        return await ReadAsync<DocumentSummary>(response).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<DocumentSummary>> ChangeStateAsync(LifecycleAction action, IEnumerable<Guid> documentIds, string? comment = null,
        CancellationToken ct = default, string? assignTo = null, string? changeNote = null) =>
        PostAsync<IReadOnlyList<DocumentSummary>>("api/documents/lifecycle", new LifecycleRequest(documentIds.ToList(), action, comment, assignTo, changeNote), ct);

    // ------------------------------------------------------------------ Papierkorb

    /// <summary>Nie freigegebene Dokumente in den Papierkorb legen.</summary>
    public async Task<int> DeleteDocumentsAsync(IEnumerable<Guid> documentIds, CancellationToken ct = default) =>
        (await PostAsync<TrashCount>("api/documents/delete", new TrashRequest(documentIds.ToList()), ct).ConfigureAwait(false)).Count;

    /// <summary>Umbenennen/Verschieben im PDM (DryRun: nur pruefen). Die Datei im Arbeitsordner verschiebt <c>DocumentRename</c> im Windows-Client.</summary>
    public Task<RenamePlan> RenameAsync(RenameRequest request, CancellationToken ct = default) =>
        PostAsync<RenamePlan>("api/documents/rename", request, ct);

    /// <summary>Export-Satz eines Projekts (freigegebene oder neueste Staende mit Ableitungen und Hinweisen).</summary>
    public Task<ExportPlan> GetExportPlanAsync(ExportPlanRequest request, CancellationToken ct = default) =>
        PostAsync<ExportPlan>("api/projects/export-plan", request, ct);

    // ------------------------------------------------------------------ Freigabepakete

    public Task<PackagePlan> GetPackagePlanAsync(IEnumerable<Guid> documentIds, CancellationToken ct = default) =>
        PostAsync<PackagePlan>("api/packages/plan", new PackagePlanRequest(documentIds.ToList()), ct);

    public Task<PackageInfo> CreatePackageAsync(PackageCreateRequest request, CancellationToken ct = default) =>
        PostAsync<PackageInfo>("api/packages", request, ct);

    public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(bool includeClosed = false, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<PackageInfo>>("api/packages" + (includeClosed ? "?all=true" : ""), ct);

    public Task<PackageInfo> ReleasePackageAsync(Guid id, string? comment = null, CancellationToken ct = default) =>
        PostAsync<PackageInfo>($"api/packages/{id}/release", new PackageActionRequest(comment), ct);

    public Task<PackageInfo> RejectPackageAsync(Guid id, string? comment = null, CancellationToken ct = default) =>
        PostAsync<PackageInfo>($"api/packages/{id}/reject", new PackageActionRequest(comment), ct);

    public Task<PackageInfo> WithdrawPackageAsync(Guid id, string? comment = null, CancellationToken ct = default) =>
        PostAsync<PackageInfo>($"api/packages/{id}/withdraw", new PackageActionRequest(comment), ct);

    /// <summary>Kopiersatz zu einem Dokument (referenzierte Dateien rekursiv, auf Wunsch Zeichnungen).</summary>
    public Task<CopyPlan> GetCopyPlanAsync(CopyPlanRequest request, CancellationToken ct = default) =>
        PostAsync<CopyPlan>("api/documents/copy-plan", request, ct);

    /// <summary>Welche der Pfade ("Ordner/Datei") gibt es im PDM schon?</summary>
    public async Task<IReadOnlyList<string>> ExistingPathsAsync(IEnumerable<string> paths, CancellationToken ct = default) =>
        (await PostAsync<PathsResponse>("api/documents/paths-exist", new PathsRequest(paths.ToList()), ct).ConfigureAwait(false)).Existing;

    public Task<IReadOnlyList<TrashEntry>> GetTrashAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<TrashEntry>>("api/trash", ct);

    public async Task<int> RestoreFromTrashAsync(IEnumerable<Guid> documentIds, CancellationToken ct = default) =>
        (await PostAsync<TrashCount>("api/trash/restore", new TrashRequest(documentIds.ToList()), ct).ConfigureAwait(false)).Count;

    /// <summary>Endgueltig loeschen (nur Admin).</summary>
    public async Task<int> PurgeTrashAsync(IEnumerable<Guid> documentIds, CancellationToken ct = default) =>
        (await PostAsync<TrashCount>("api/trash/purge", new TrashRequest(documentIds.ToList()), ct).ConfigureAwait(false)).Count;

    private sealed record TrashCount(int Count);

    // ------------------------------------------------------------------ Benutzer, Rollen, Aufgaben (E12)

    /// <summary>Angemeldeter Benutzer mit Rollen (legt ihn bei der ersten Anmeldung an).</summary>
    public Task<UserInfo> GetMeAsync(CancellationToken ct = default) => GetAsync<UserInfo>("api/me", ct);

    public Task<IReadOnlyList<UserInfo>> GetUsersAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<UserInfo>>("api/users", ct);

    /// <summary>Benutzer anlegen bzw. Rollen aendern (nur Admin).</summary>
    public Task<UserInfo> SaveUserAsync(UserSaveRequest request, CancellationToken ct = default) =>
        SendAsync<UserInfo>(HttpMethod.Put, "api/users", request, ct);

    /// <summary>Meine Aufgaben (ToDo): persoenlich oder ueber eine meiner Rollen; mit <paramref name="includeDone"/> auch die erledigten der letzten 14 Tage.</summary>
    public Task<IReadOnlyList<WorkTaskInfo>> GetTasksAsync(bool includeDone = false, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<WorkTaskInfo>>("api/tasks" + (includeDone ? "?done=true" : ""), ct);

    public async Task<int> GetTaskCountAsync(CancellationToken ct = default) =>
        (await GetAsync<TaskCount>("api/tasks/count", ct).ConfigureAwait(false)).Count;

    public Task<WorkTaskInfo> CompleteTaskAsync(Guid id, string? comment = null, CancellationToken ct = default) =>
        PostAsync<WorkTaskInfo>($"api/tasks/{id}/done" + (comment is null ? "" : "?comment=" + Uri.EscapeDataString(comment)), null, ct);

    private sealed record TaskCount(int Count);

    public async Task<string> NextNumberAsync(string key, CancellationToken ct = default) =>
        (await PostAsync<NextNumberResponse>("api/numbers/" + Uri.EscapeDataString(key) + "/next", null, ct).ConfigureAwait(false)).Number;

    public Task<IReadOnlyList<AuditEntryInfo>> GetAuditAsync(Guid? documentId = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<AuditEntryInfo>>("api/audit" + (documentId is null ? "" : "?documentId=" + documentId), ct);

    // ------------------------------------------------------------------ Artikel (E8)

    public Task<IReadOnlyList<ArticleSummary>> SearchArticlesAsync(string? query = null, Guid? projectId = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ArticleSummary>>("api/articles?take=500" + (string.IsNullOrWhiteSpace(query) ? "" : "&q=" + Uri.EscapeDataString(query))
                                                + (projectId is null ? "" : "&projectId=" + projectId), ct);

    public Task<ArticleDetail> GetArticleAsync(Guid id, CancellationToken ct = default) => GetAsync<ArticleDetail>($"api/articles/{id}", ct);

    public Task<ArticleSummary> UpdateArticleAsync(Guid id, ArticleSaveRequest request, CancellationToken ct = default) =>
        SendAsync<ArticleSummary>(HttpMethod.Put, $"api/articles/{id}", request, ct);

    // ------------------------------------------------------------------ Felder uebertragen (E6)

    /// <summary>Uebertragungsplan: welche PDM-Werte je Dokument in die Datei muessen.</summary>
    public Task<IReadOnlyList<TransferPlan>> GetTransferPlanAsync(IEnumerable<Guid> documentIds, CancellationToken ct = default, bool forSubmit = false,
        CadSystem writer = CadSystem.Inventor, string? changeNote = null) =>
        PostAsync<IReadOnlyList<TransferPlan>>("api/documents/transfer-plan", new TransferRequest(documentIds.ToList(), forSubmit, writer, changeNote), ct);

    // ------------------------------------------------------------------ Umlauf-Vermerk (E5)

    /// <summary>Ausgabe vermerken (an wen, wie, welcher Stand).</summary>
    public Task<IssueInfo> AddIssueAsync(IssueCreateRequest request, CancellationToken ct = default) =>
        PostAsync<IssueInfo>("api/issues", request, ct);

    /// <summary>Alle Ausgaben eines Dokuments mit Stand und Satz fuer die Anzeige.</summary>
    public Task<CirculationInfo> GetCirculationAsync(Guid documentId, CancellationToken ct = default) =>
        GetAsync<CirculationInfo>($"api/documents/{documentId}/issues", ct);

    /// <summary>Ueberholte Ausgaben (Empfaenger mit altem Stand), optional je Projekt.</summary>
    public Task<IReadOnlyList<IssueInfo>> GetOutstandingIssuesAsync(Guid? projectId = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<IssueInfo>>("api/issues/outstanding" + (projectId is null ? "" : $"?projectId={projectId}"), ct);

    /// <summary>Empfaenger-Vorschlaege: feste Liste plus bisher verwendete.</summary>
    public Task<IReadOnlyList<string>> GetRecipientsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<string>>("api/issues/recipients", ct);

    /// <summary>Zeichnungsliste eines Projekts.</summary>
    public Task<DrawingListInfo> GetDrawingListAsync(Guid projectId, CancellationToken ct = default) =>
        GetAsync<DrawingListInfo>($"api/projects/{projectId}/drawing-list", ct);

    // ------------------------------------------------------------------ Beziehungen (E10)

    /// <summary>Ziele und Quellen eines Dokuments.</summary>
    public Task<RelationsInfo> GetRelationsAsync(Guid documentId, CancellationToken ct = default) =>
        GetAsync<RelationsInfo>($"api/documents/{documentId}/relations", ct);

    /// <summary>Ziele und Quellen eines Artikels.</summary>
    public Task<RelationsInfo> GetArticleRelationsAsync(Guid articleId, CancellationToken ct = default) =>
        GetAsync<RelationsInfo>($"api/articles/{articleId}/relations", ct);

    /// <summary>Freie Verknuepfung anlegen (Datenblatt, Pruefbericht ...).</summary>
    public Task<RelationInfo> AddRelationAsync(RelationCreateRequest request, CancellationToken ct = default) =>
        PostAsync<RelationInfo>("api/relations", request, ct);

    /// <summary>Freie Verknuepfung loesen.</summary>
    public async Task RemoveRelationAsync(Guid relationId, CancellationToken ct = default)
    {
        using var response = await http.DeleteAsync($"api/relations/{relationId}", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ Struktur und Stueckliste (E9)

    /// <summary>Modellstruktur einer Baugruppe (Version, sonst die neueste).</summary>
    public Task<IReadOnlyList<StructureNode>> GetStructureAsync(Guid documentId, int? version = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<StructureNode>>($"api/documents/{documentId}/structure" + (version is null ? "" : $"?version={version}"), ct);

    /// <summary>Stueckliste der neuesten Version (strukturiert oder als Teileliste).</summary>
    public Task<BomInfo> GetBomAsync(Guid documentId, BomMode mode = BomMode.Structured, CancellationToken ct = default) =>
        GetAsync<BomInfo>($"api/documents/{documentId}/bom?mode={mode}", ct);

    // ------------------------------------------------------------------ Ableitungen und Auftraege (E4)

    /// <summary>Ableitungen anfordern; ohne Formate gilt der Standard je Dokumentart.</summary>
    public Task<IReadOnlyList<JobInfo>> RequestDerivativesAsync(IEnumerable<Guid> documentIds, IEnumerable<DerivativeFormat>? formats = null, CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<JobInfo>>("api/derivatives", new DeriveRequest(documentIds.ToList(), formats?.ToList()), ct);

    public Task<IReadOnlyList<DerivativeInfo>> GetDerivativesAsync(Guid documentId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DerivativeInfo>>($"api/documents/{documentId}/derivatives", ct);

    public Task<IReadOnlyList<JobInfo>> GetJobsAsync(Guid? documentId = null, bool openOnly = false, int take = 200, CancellationToken ct = default,
        JobStatus? status = null) =>
        GetAsync<IReadOnlyList<JobInfo>>($"api/jobs?take={take}" + (documentId is null ? "" : "&documentId=" + documentId) + (openOnly ? "&open=true" : "")
            + (status is null ? "" : "&status=" + status), ct);

    /// <summary>Fehlgeschlagene oder abgebrochene Auftraege erneut einreihen.</summary>
    public Task<IReadOnlyList<JobInfo>> RetryJobsAsync(IEnumerable<Guid> jobIds, CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<JobInfo>>("api/jobs/retry", new JobRetryRequest(jobIds.ToList()), ct);

    /// <summary>Vorschau nachholen: Auftraege fuer HiCAD-Szenen ohne Vorschaubild anlegen (null = alle Projekte).</summary>
    public Task<IReadOnlyList<JobInfo>> RequestMissingPreviewsAsync(Guid? projectId = null, CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<JobInfo>>("api/previews/missing" + (projectId is null ? "" : "?projectId=" + projectId), new { }, ct);

    /// <summary>Worker, die sich seit dem Serverstart gemeldet haben.</summary>
    public Task<IReadOnlyList<WorkerInfo>> GetWorkersAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<WorkerInfo>>("api/workers", ct);

    /// <summary>Ausgangskorb der ERP-Uebergabe: offene und gescheiterte Eintraege.</summary>
    public Task<IReadOnlyList<ErpOutboxInfo>> GetErpOutboxAsync(bool includeDone = false, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ErpOutboxInfo>>($"api/erp/outbox?includeDone={(includeDone ? "true" : "false")}", ct);

    /// <summary>Einen aufgegebenen Eintrag erneut einreihen.</summary>
    public async Task RetryErpOutboxAsync(Guid id, CancellationToken ct = default)
    {
        using var response = await http.PostAsync($"api/erp/outbox/{id}/retry", new StringContent("{}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    public async Task CancelJobAsync(Guid jobId, CancellationToken ct = default)
    {
        using var response = await http.PostAsync($"api/jobs/{jobId}/cancel", new StringContent("{}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    /// <summary>Worker: naechsten Auftrag holen (null = nichts zu tun).</summary>
    public async Task<JobWork?> ClaimJobAsync(string worker, IEnumerable<DerivativeFormat> formats, CancellationToken ct = default,
        IEnumerable<CadSystem>? cadSystems = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/worker/claim")
        {
            Content = new StringContent(JsonSerializer.Serialize(new ClaimRequest(worker, formats.ToList(), cadSystems?.ToList()), PdmJson.Options), Encoding.UTF8, "application/json"),
        };
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        return await ReadAsync<JobWork>(response).ConfigureAwait(false);
    }

    public async Task CompleteJobAsync(Guid jobId, JobResult result, CancellationToken ct = default) =>
        await PostAsync<JsonElement>($"api/worker/jobs/{jobId}/complete", result, ct).ConfigureAwait(false);

    public async Task FailJobAsync(Guid jobId, JobFailure failure, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/worker/jobs/{jobId}/fail")
        {
            Content = new StringContent(JsonSerializer.Serialize(failure, PdmJson.Options), Encoding.UTF8, "application/json"),
        };
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ HTTP-Hilfen

    private async Task<T> GetAsync<T>(string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, ct).ConfigureAwait(false);
        return await ReadAsync<T>(response).ConfigureAwait(false);
    }

    private Task<T> PostAsync<T>(string url, object? body, CancellationToken ct) => SendAsync<T>(HttpMethod.Post, url, body, ct);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(body is null ? "{}" : JsonSerializer.Serialize(body, PdmJson.Options), Encoding.UTF8, "application/json"),
        };
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        return await ReadAsync<T>(response).ConfigureAwait(false);
    }

    /// <summary>Kleine Inhalte (z. B. Vorschaubilder) direkt aus dem Speicher hochladen.</summary>
    public async Task UploadBlobAsync(string hash, byte[] content, CancellationToken ct = default)
    {
        using var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await http.PutAsync("api/blobs/" + hash, body, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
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
