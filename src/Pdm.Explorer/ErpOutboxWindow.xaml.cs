using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>
/// Übergabe ans ERP: was wartet, was unterwegs schiefging, was durch ist.
///
/// Gleiche Machart wie die Auftragsübersicht — aktualisiert sich selbst, damit
/// man beim Warten auf eine Übergabe nicht klicken muss.
/// </summary>
public partial class ErpOutboxWindow : Window
{
    private readonly PdmClient _client;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };

    public ErpOutboxWindow(PdmClient client)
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
            var selected = (Grid.SelectedItem as ErpOutboxRow)?.Info.Id;
            var eintraege = await _client.GetErpOutboxAsync(IncludeDone.IsChecked == true);
            var rows = eintraege.Select(e => new ErpOutboxRow(e)).ToList();
            Grid.ItemsSource = rows;
            Grid.SelectedItem = rows.FirstOrDefault(r => r.Info.Id == selected);

            Summary.Text = rows.Count == 0
                ? "Nichts zu übergeben"
                : $"{rows.Count(r => r.Info.Status == "Queued")} wartend · " +
                  $"{rows.Count(r => r.Info.Status == "Failed")} aufgegeben · " +
                  $"{rows.Count(r => r.Info.Status == "Done")} übergeben";
        }
        catch (Exception ex) when (ex is HttpRequestException or PdmClientException)
        {
            Summary.Text = "Server nicht erreichbar: " + ex.Message;
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = LoadAsync();

    // Erneut versuchen ergibt nur bei aufgegebenen Einträgen Sinn — wartende
    // kommen von allein wieder dran.
    private void OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        RetryButton.IsEnabled = Grid.SelectedItem is ErpOutboxRow { Info.Status: "Failed" };

    private async void OnRetry(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is not ErpOutboxRow row) return;
        try
        {
            await _client.RetryErpOutboxAsync(row.Info.Id);
            await LoadAsync();
        }
        catch (PdmClientException ex)
        {
            MessageBox.Show(this, ex.Problem.Message, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
