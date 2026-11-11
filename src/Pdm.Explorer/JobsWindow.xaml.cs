using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Auftragsuebersicht (wie die „Jobübersicht“ in HELiOS): alle Ableitungsauftraege, aktualisiert sich selbst.</summary>
public partial class JobsWindow : Window
{
    private readonly PdmClient _client;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };

    public JobsWindow(PdmClient client)
    {
        InitializeComponent();
        _client = client;
        _timer.Tick += (_, _) => _ = LoadAsync();
        Loaded += (_, _) => { _ = LoadAsync(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    private async Task LoadAsync()
    {
        try
        {
            var selected = (Grid.SelectedItem as JobRow)?.Info.Id;
            var jobs = await _client.GetJobsAsync(openOnly: OpenOnly.IsChecked == true, take: 300);
            var rows = jobs.Select(j => new JobRow(j)).ToList();
            Grid.ItemsSource = rows;
            Grid.SelectedItem = rows.FirstOrDefault(r => r.Info.Id == selected);
            Summary.Text = $"{rows.Count(r => r.Info.Status == JobStatus.Queued)} wartend · {rows.Count(r => r.Info.Status == JobStatus.Running)} laufend · " +
                           $"{rows.Count(r => r.Info.Status == JobStatus.Failed)} Fehler · {rows.Count(r => r.Info.Status == JobStatus.Done)} fertig";
        }
        catch (Exception ex) when (ex is HttpRequestException or PdmClientException)
        {
            Summary.Text = "Server nicht erreichbar: " + ex.Message;
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        CancelButton.IsEnabled = Grid.SelectedItem is JobRow { Info.Status: JobStatus.Queued };

    private async void OnCancel(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is not JobRow row) return;
        try
        {
            await _client.CancelJobAsync(row.Info.Id);
            await LoadAsync();
        }
        catch (PdmClientException ex)
        {
            MessageBox.Show(this, ex.Problem.Message, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
