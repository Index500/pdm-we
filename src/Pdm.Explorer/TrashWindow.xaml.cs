using System.Net.Http;
using System.Windows;
using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Papierkorb: gelöschte, nie freigegebene Dokumente ansehen, wiederherstellen oder (Admin) endgültig entfernen.</summary>
public partial class TrashWindow : Window
{
    private readonly PdmClient _client;
    private readonly bool _admin;

    /// <summary>Etwas wiederhergestellt? Dann aktualisiert der Explorer seine Liste.</summary>
    public bool Changed { get; private set; }

    public TrashWindow(PdmClient client, bool admin)
    {
        InitializeComponent();
        _client = client;
        _admin = admin;
        PurgeButton.Visibility = admin ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => _ = LoadAsync();
    }

    private List<TrashEntry> Marked => Grid.SelectedItems.OfType<TrashEntry>().ToList();

    private async Task LoadAsync()
    {
        try
        {
            var entries = await _client.GetTrashAsync();
            Grid.ItemsSource = entries;
            Summary.Text = entries.Count == 0 ? "Papierkorb ist leer" : $"{entries.Count} Dokument(e) im Papierkorb";
        }
        catch (Exception ex) when (ex is HttpRequestException or PdmClientException)
        {
            Summary.Text = "Server nicht erreichbar: " + ex.Message;
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        RestoreButton.IsEnabled = Grid.SelectedItems.Count > 0;
        PurgeButton.IsEnabled = _admin && Grid.SelectedItems.Count > 0;
    }

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        var marked = Marked;
        if (marked.Count == 0) return;
        await RunAsync(async () =>
        {
            var count = await _client.RestoreFromTrashAsync(marked.Select(m => m.Id));
            Changed = true;
            Summary.Text = $"{count} Dokument(e) wiederhergestellt";
        });
    }

    private async void OnPurge(object sender, RoutedEventArgs e)
    {
        var marked = Marked;
        if (marked.Count == 0) return;
        var names = string.Join("\n", marked.Take(8).Select(m => $"{m.Number} {m.FileName}")) + (marked.Count > 8 ? $"\n… und {marked.Count - 8} weitere" : "");
        var answer = MessageBox.Show(this,
            $"{marked.Count} Dokument(e) endgültig löschen?\n\n{names}\n\nDas lässt sich nicht rückgängig machen. Das Protokoll bleibt erhalten.",
            "PDM W+E – Endgültig löschen", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        await RunAsync(async () =>
        {
            var count = await _client.PurgeTrashAsync(marked.Select(m => m.Id));
            Summary.Text = $"{count} Dokument(e) endgültig gelöscht";
        });
    }

    private async Task RunAsync(Func<Task> work)
    {
        try
        {
            await work();
            var text = Summary.Text;
            await LoadAsync();
            Summary.Text = text;
        }
        catch (PdmClientException ex)
        {
            var details = ex.Problem.Details is { Count: > 0 } d ? "\n\n• " + string.Join("\n• ", d.Take(20)) : "";
            MessageBox.Show(this, ex.Problem.Message + details, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (HttpRequestException ex)
        {
            Summary.Text = "Server nicht erreichbar: " + ex.Message;
        }
    }
}
