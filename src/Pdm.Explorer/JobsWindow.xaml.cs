using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Pdm.Client;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>
/// Jobuebersicht (wie in HELiOS): alle Ableitungsauftraege mit Filter und Suche, die gemeldeten Worker,
/// Wiederholen und Abbrechen, Sprung zum Dokument. Aktualisiert sich alle 5 Sekunden.
/// </summary>
public partial class JobsWindow : Window
{
    private const int Take = 500;

    private readonly PdmClient _client;
    private readonly Action<Guid>? _showDocument;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private IReadOnlyList<JobInfo> _jobs = [];
    private bool _loading;

    public JobsWindow(PdmClient client, Action<Guid>? showDocument = null)
    {
        InitializeComponent();
        _client = client;
        _showDocument = showDocument;
        _timer.Tick += (_, _) => _ = LoadAsync();
        Loaded += (_, _) => { _ = LoadAsync(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    private sealed record WorkerLine(string Text, Brush Brush);

    private JobStatus? StatusOnly => StatusFilter.SelectedIndex switch
    {
        2 => JobStatus.Failed,
        3 => JobStatus.Done,
        4 => JobStatus.Canceled,
        _ => null,
    };

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var all = await _client.GetJobsAsync(take: Take);
            // Gefiltert fragt der Server selbst, damit auch aeltere Fehler auftauchen, die nicht unter den neuesten 500 sind
            _jobs = StatusFilter.SelectedIndex switch
            {
                0 => all,
                1 => await _client.GetJobsAsync(openOnly: true, take: 1000),
                _ => await _client.GetJobsAsync(take: Take, status: StatusOnly),
            };
            var now = DateTime.UtcNow;
            Summary.Text = $"{all.Count(j => j.Status == JobStatus.Queued)} wartend · {all.Count(j => j.Status == JobStatus.Running)} laufend · " +
                           $"{all.Count(j => j.Status == JobStatus.Failed)} Fehler · {all.Count(j => j.Status == JobStatus.Done)} fertig" +
                           (all.Count >= Take ? $" (der letzten {Take})" : "");
            ShowRows(now);
            await LoadWorkersAsync(all, now);
        }
        catch (Exception ex) when (ex is HttpRequestException or PdmClientException)
        {
            Summary.Text = "Server nicht erreichbar: " + ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task LoadWorkersAsync(IReadOnlyList<JobInfo> all, DateTime now)
    {
        IReadOnlyList<WorkerInfo> workers;
        try { workers = await _client.GetWorkersAsync(); }
        catch (PdmClientException) { return; }   // aelterer Server ohne Worker-Liste
        var ok = (Brush)FindResource("Success");
        var off = (Brush)FindResource("SubtleFg");
        Workers.ItemsSource = workers.Select(w => new WorkerLine(JobOverview.WorkerText(w, now), JobOverview.IsActive(w, now) ? ok : off)).ToList();
        NoWorkers.Visibility = workers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var warning = JobOverview.Warning(all, workers, now);
        WarningText.Text = warning ?? "";
        WarningBox.Visibility = warning is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowRows(DateTime now)
    {
        var selected = Grid.SelectedItems.OfType<JobRow>().Select(r => r.Info.Id).ToHashSet();
        var rows = _jobs.Where(j => JobOverview.Matches(j, SearchText.Text))
            .Select(j => new JobRow(j) { DurationText = JobOverview.Duration(j, now) }).ToList();
        Grid.ItemsSource = rows;
        foreach (var r in rows.Where(r => selected.Contains(r.Info.Id))) Grid.SelectedItems.Add(r);
        UpdateButtons();
    }

    private IReadOnlyList<JobRow> SelectedRows => Grid.SelectedItems.OfType<JobRow>().ToList();

    private void UpdateButtons()
    {
        var rows = SelectedRows;
        CancelButton.IsEnabled = rows.Count > 0 && rows.All(r => r.Info.Status == JobStatus.Queued);
        RetryButton.IsEnabled = rows.Count > 0 && rows.All(r => r.Info.Status is JobStatus.Failed or JobStatus.Canceled);
        ShowButton.IsEnabled = _showDocument is not null && rows.Count == 1;
        if (rows.Count == 1)
        {
            var j = rows[0].Info;
            DetailTitle.Text = $"{j.DocumentNumber} {j.FileName}, Version {j.Version}, {Texts.Format(j.Format)}: {rows[0].StatusText}" +
                               (j.Worker is null ? "" : $" (Worker {j.Worker}, {j.Attempts} Versuch{(j.Attempts == 1 ? "" : "e")})");
            Detail.Text = j.Message ?? "";
        }
        else
        {
            DetailTitle.Text = rows.Count == 0 ? "Einen Auftrag wählen, um seine vollständige Meldung zu sehen." : $"{rows.Count} Aufträge gewählt.";
            Detail.Text = "";
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) _ = LoadAsync();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) ShowRows(DateTime.UtcNow);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void OnShowDocument(object sender, RoutedEventArgs e)
    {
        if (SelectedRows is [var row]) _showDocument?.Invoke(row.Info.DocumentId);
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as DependencyObject) is { } source && ItemsControl.ContainerFromElement(Grid, source) is DataGridRow { Item: JobRow row })
        {
            _showDocument?.Invoke(row.Info.DocumentId);
        }
    }

    private async void OnRetry(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows;
        if (rows.Count == 0) return;
        try
        {
            var jobs = await _client.RetryJobsAsync(rows.Select(r => r.Info.Id));
            DetailTitle.Text = jobs.Count == 1 ? "1 Auftrag wieder eingereiht." : $"{jobs.Count} Aufträge wieder eingereiht.";
            Detail.Text = "";
            await LoadAsync();
        }
        catch (PdmClientException ex)
        {
            ShowProblem(ex);
        }
    }

    private async void OnCancel(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows;
        if (rows.Count == 0) return;
        try
        {
            foreach (var row in rows) await _client.CancelJobAsync(row.Info.Id);
            await LoadAsync();
        }
        catch (PdmClientException ex)
        {
            ShowProblem(ex);
            await LoadAsync();
        }
    }

    private void ShowProblem(PdmClientException ex)
    {
        var details = ex.Problem.Details is { Count: > 0 } d ? "\n\n" + string.Join("\n", d) : "";
        MessageBox.Show(this, ex.Problem.Message + details, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
