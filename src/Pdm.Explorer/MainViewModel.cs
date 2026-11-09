using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Explorer;

public sealed record PropertyRow(string Name, string Value);

/// <summary>Logik des Explorers. Alle Serverzugriffe ueber <see cref="PdmClient"/> (gemeinsame Client-Bibliothek).</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly PdmClient _client;
    private IReadOnlyList<DocumentSummary> _selection = Array.Empty<DocumentSummary>();

    public MainViewModel(PdmClient client, Uri server)
    {
        _client = client;
        ServerText = $"Server: {server}   Benutzer: {Environment.UserDomainName}\\{Environment.UserName}";
    }

    public string ServerText { get; }

    public ObservableCollection<DocumentSummary> Documents { get; } = new();
    public ObservableCollection<DocumentVersionInfo> Versions { get; } = new();
    public ObservableCollection<PropertyRow> Properties { get; } = new();
    public ObservableCollection<ReferenceInfo> References { get; } = new();
    public ObservableCollection<WhereUsedEntry> WhereUsed { get; } = new();
    public ObservableCollection<AuditEntryInfo> Audit { get; } = new();

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _status = "Bereit.";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private DocumentSummary? _selected;
    [ObservableProperty] private string _detailTitle = "Kein Dokument ausgewählt";

    /// <summary>Mehrfachauswahl aus der Tabelle (z. B. Baugruppe mit Teilen freigeben).</summary>
    public void SetSelection(IReadOnlyList<DocumentSummary> selection)
    {
        _selection = selection;
        NotifyCommands();
    }

    partial void OnSelectedChanged(DocumentSummary? value) => _ = LoadDetailAsync(value);

    // ------------------------------------------------------------------ Suche

    [RelayCommand]
    private Task SearchAsync() => RunAsync("Suche ...", async () =>
    {
        var keepId = Selected?.Id;
        var result = await _client.SearchAsync(Query);
        Documents.Clear();
        foreach (var d in result) Documents.Add(d);
        Selected = Documents.FirstOrDefault(d => d.Id == keepId) ?? Documents.FirstOrDefault();
        Status = $"{result.Count} Dokument(e) gefunden.";
    });

    // ------------------------------------------------------------------ Sperren

    [RelayCommand(CanExecute = nameof(CanLock))]
    private Task LockAsync() => ForEachSelectedAsync("Ausgecheckt", d => _client.LockAsync(d.Id));

    [RelayCommand(CanExecute = nameof(CanUnlock))]
    private Task UnlockAsync() => ForEachSelectedAsync("Sperre aufgehoben", d => _client.UnlockAsync(d.Id));

    private bool CanLock() => _selection.Count > 0 && _selection.All(d => d.LockedBy is null && d.State == LifecycleState.InWork);

    private bool CanUnlock() => _selection.Count > 0 && _selection.All(d => d.LockedBy is not null);

    // ------------------------------------------------------------------ Freigabe- und Aenderungswesen

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private Task SubmitAsync() => ChangeStateAsync(LifecycleAction.Submit, "zur Prüfung gegeben");

    [RelayCommand(CanExecute = nameof(CanReviewAction))]
    private Task RejectAsync() => ChangeStateAsync(LifecycleAction.Reject, "zurückgewiesen");

    [RelayCommand(CanExecute = nameof(CanReviewAction))]
    private Task ReleaseAsync() => ChangeStateAsync(LifecycleAction.Release, "freigegeben");

    [RelayCommand(CanExecute = nameof(CanReleasedAction))]
    private Task ReviseAsync() => ChangeStateAsync(LifecycleAction.Revise, "neuer Index in Arbeit");

    [RelayCommand(CanExecute = nameof(CanReleasedAction))]
    private Task ObsoleteAsync() => ChangeStateAsync(LifecycleAction.Obsolete, "auf ungültig gesetzt");

    private bool CanSubmit() => _selection.Count > 0 && _selection.All(d => d.State == LifecycleState.InWork && d.LockedBy is null);

    private bool CanReviewAction() => _selection.Count > 0 && _selection.All(d => d.State == LifecycleState.InReview);

    private bool CanReleasedAction() => _selection.Count > 0 && _selection.All(d => d.State == LifecycleState.Released);

    private Task ChangeStateAsync(LifecycleAction action, string done) => RunAsync("Statuswechsel ...", async () =>
    {
        var ids = _selection.Select(d => d.Id).ToList();
        var result = await _client.ChangeStateAsync(action, ids);
        await RefreshAfterChangeAsync(result);
        Status = $"{result.Count} Dokument(e) {done}" + (action == LifecycleAction.Release ? $" (Index {string.Join(", ", result.Select(r => r.Revision).Distinct())})." : ".");
    });

    // ------------------------------------------------------------------ Herunterladen

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private Task DownloadAsync() => RunAsync("Lade herunter ...", async () =>
    {
        var doc = Selected!;
        var detail = await _client.GetDocumentAsync(doc.Id);
        var latest = detail.Versions.First();
        var dialog = new SaveFileDialog { FileName = doc.FileName, Title = $"{doc.Number} Version {latest.Version} speichern unter" };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        await _client.DownloadBlobAsync(latest.BlobHash, dialog.FileName);
        Status = $"{doc.FileName} (Version {latest.Version}) gespeichert: {dialog.FileName}";
    });

    private bool CanDownload() => Selected is { LatestVersion: > 0 };

    // ------------------------------------------------------------------ Details

    private int _loadToken;

    private async Task LoadDetailAsync(DocumentSummary? doc)
    {
        // Nur der zuletzt gestartete Ladevorgang darf die Anzeige fuellen (Auswahlwechsel und Aktualisierung
        // koennen sich ueberschneiden - sonst erscheinen Eintraege doppelt).
        var token = ++_loadToken;
        NotifyCommands();
        if (doc is null)
        {
            ClearDetails();
            DetailTitle = "Kein Dokument ausgewählt";
            return;
        }

        DetailTitle = $"{doc.Number}  {doc.FileName}   ({StateTextConverter.Text(doc.State)}, Index {doc.Revision}, Version {doc.LatestVersion})";
        try
        {
            var detailTask = _client.GetDocumentAsync(doc.Id);
            var whereUsedTask = _client.GetWhereUsedAsync(doc.Id);
            var auditTask = _client.GetAuditAsync(doc.Id);
            var detail = await detailTask;
            var whereUsed = await whereUsedTask;
            var audit = await auditTask;
            if (token != _loadToken) return;   // inzwischen neuer Ladevorgang gestartet

            ClearDetails();
            foreach (var v in detail.Versions) Versions.Add(v);
            var latest = detail.Versions.FirstOrDefault();
            if (latest is not null)
            {
                foreach (var p in latest.Properties.OrderBy(p => p.Key)) Properties.Add(new PropertyRow(p.Key, p.Value));
                foreach (var r in latest.References) References.Add(r);
            }
            foreach (var w in whereUsed) WhereUsed.Add(w);
            foreach (var a in audit) Audit.Add(a);
        }
        catch (Exception ex)
        {
            if (token == _loadToken) Status = "Fehler beim Laden der Details: " + ex.Message;
        }
    }

    private void ClearDetails()
    {
        Versions.Clear(); Properties.Clear(); References.Clear(); WhereUsed.Clear(); Audit.Clear();
    }

    // ------------------------------------------------------------------ Hilfen

    private Task ForEachSelectedAsync(string done, Func<DocumentSummary, Task<DocumentSummary>> action) => RunAsync("Bitte warten ...", async () =>
    {
        var results = new List<DocumentSummary>();
        foreach (var d in _selection) results.Add(await action(d));
        await RefreshAfterChangeAsync(results);
        Status = $"{done}: {results.Count} Dokument(e).";
    });

    /// <summary>Bittet die Ansicht, diese Dokumente (wieder) auszuwaehlen.</summary>
    public event Action<IReadOnlyList<DocumentSummary>>? SelectionRestoreRequested;

    private async Task RefreshAfterChangeAsync(IReadOnlyList<DocumentSummary> changed)
    {
        // Auswahl VOR dem Ersetzen merken: Die Tabelle verwirft die Auswahl ersetzter Zeilen.
        var selectedId = Selected?.Id;
        var selectedIds = _selection.Select(d => d.Id).ToList();

        foreach (var c in changed)
        {
            var index = Documents.ToList().FindIndex(d => d.Id == c.Id);
            if (index >= 0) Documents[index] = c;
        }

        var restored = Documents.Where(d => selectedIds.Contains(d.Id)).ToList();
        _selection = restored;
        Selected = Documents.FirstOrDefault(d => d.Id == selectedId) ?? restored.FirstOrDefault();
        SelectionRestoreRequested?.Invoke(restored);
        await LoadDetailAsync(Selected);
    }

    private async Task RunAsync(string busyText, Func<Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        Status = busyText;
        try
        {
            await work();
        }
        catch (PdmClientException ex)
        {
            Status = "Abgelehnt: " + ex.Problem.Message;
            var details = ex.Problem.Details is { Count: > 0 } d ? "\n\n• " + string.Join("\n• ", d) : "";
            MessageBox.Show(ex.Problem.Message + details, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (HttpRequestException ex)
        {
            Status = "Server nicht erreichbar: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            NotifyCommands();
        }
    }

    private void NotifyCommands()
    {
        LockCommand.NotifyCanExecuteChanged();
        UnlockCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
        RejectCommand.NotifyCanExecuteChanged();
        ReleaseCommand.NotifyCanExecuteChanged();
        ReviseCommand.NotifyCanExecuteChanged();
        ObsoleteCommand.NotifyCanExecuteChanged();
        DownloadCommand.NotifyCanExecuteChanged();
    }
}
