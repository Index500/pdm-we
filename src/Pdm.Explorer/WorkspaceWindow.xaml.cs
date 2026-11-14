using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Pdm.Client;
using Pdm.Client.Windows;

namespace Pdm.Explorer;

/// <summary>
/// Ansicht "Arbeitsbereich" (E13): Dateien im Auftragsordner gegenueber dem PDM - lokal geaendert, neu, veraltet, fehlend.
/// Neue und geaenderte Dateien lassen sich direkt einchecken.
/// </summary>
public partial class WorkspaceWindow : Window
{
    private readonly PdmClient _client;
    private readonly string _orderFolder;
    private IReadOnlyList<LocalFileState> _all = [];

    /// <summary>Wurde eingecheckt? Dann aktualisiert das Hauptfenster seine Liste.</summary>
    public bool CheckedIn { get; private set; }

    public WorkspaceWindow(PdmClient client, string orderFolder)
    {
        InitializeComponent();
        _client = client;
        _orderFolder = orderFolder;
        Heading.Text = "Arbeitsbereich · " + Path.GetFileName(orderFolder);
        FolderText.Text = orderFolder + "   (ohne „OldVersions“ und „Veraltet“)";
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        StatusText.Text = "Vergleiche die Dateien mit dem PDM ...";
        IsEnabled = false;
        try
        {
            var all = AllFiles.IsChecked == true;
            var progress = new Progress<string>(m => StatusText.Text = m);
            _all = await Task.Run(() => WorkspaceScan.ScanAsync(_client, _orderFolder, all, progress));
            Show();
            StatusText.Text = "Gleicher Inhalt = aktuell. Sonst entscheidet der Zeitpunkt: lokal neuer = geändert, älter = im PDM gibt es eine neuere Version.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Fehler: " + ex.Message;
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private new void Show()
    {
        var rows = _all.Where(s => HideCurrent.IsChecked != true || s.State != LocalState.Current).Select(s => new LocalRow(s)).ToList();
        Grid.ItemsSource = rows;
        int Count(LocalState st) => _all.Count(s => s.State == st);
        Summary.Text = $"{Count(LocalState.LocallyChanged)} geändert · {Count(LocalState.NotInPdm)} neu · {Count(LocalState.Outdated)} veraltet · "
                       + $"{Count(LocalState.MissingLocally)} fehlen lokal · {Count(LocalState.Current)} aktuell";
    }

    private void Filter_Click(object sender, RoutedEventArgs e) => Show();

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private void Show_Click(object sender, RoutedEventArgs e)
    {
        var path = (Grid.SelectedItem as LocalRow)?.Info.Path;
        Process.Start(new ProcessStartInfo("explorer.exe", path is null ? $"\"{_orderFolder}\"" : $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private async void CheckIn_Click(object sender, RoutedEventArgs e)
    {
        var files = Grid.SelectedItems.OfType<LocalRow>()
            .Where(r => r.Info.Path is not null && r.Info.State is LocalState.LocallyChanged or LocalState.NotInPdm)
            .Select(r => r.Info.Path!).ToList();
        if (files.Count == 0)
        {
            MessageBox.Show(this, "Bitte neue oder lokal geänderte Dateien markieren.", "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        IsEnabled = false;
        try
        {
            var root = Path.GetDirectoryName(_orderFolder)!;
            var progress = new Progress<string>(m => StatusText.Text = m);
            var summary = await Task.Run(async () =>
            {
                var plan = WorkspaceCheckIn.Prepare(root, files, progress);
                return await plan.Builder.ExecuteAsync(_client, "Aus dem Arbeitsbereich eingecheckt", progress: progress);
            });
            CheckedIn = true;
            StatusText.Text = $"{summary.Result.Files.Count} Datei(en) eingecheckt, {summary.NewVersions} neue Version(en).";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex is PdmClientException p ? p.Problem.Message : ex.Message, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsEnabled = true;
        }
        await LoadAsync();
    }
}

public sealed record LocalRow(LocalFileState Info)
{
    public LocalState State => Info.State;

    public string StateText => Info.State switch
    {
        LocalState.Current => "aktuell",
        LocalState.LocallyChanged => "lokal geändert",
        LocalState.Outdated => $"veraltet (PDM: V{Info.Pdm?.Version})",
        LocalState.NotInPdm => "nicht im PDM",
        _ => "fehlt lokal",
    };

    public Brush Strong => (Brush)new StateBrushConverter().Convert(Map, typeof(Brush), null!, System.Globalization.CultureInfo.CurrentCulture);

    public Brush Soft => (Brush)new StateSoftBrushConverter().Convert(Map, typeof(Brush), null!, System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Farben wie die Status-Etiketten: geaendert/neu = Stahl-Orange, veraltet = Tiefblau, aktuell = Gruen, fehlt = Grau.</summary>
    private Pdm.Contracts.LifecycleState Map => Info.State switch
    {
        LocalState.Current => Pdm.Contracts.LifecycleState.Released,
        LocalState.LocallyChanged or LocalState.NotInPdm => Pdm.Contracts.LifecycleState.InReview,
        LocalState.Outdated => Pdm.Contracts.LifecycleState.InWork,
        _ => Pdm.Contracts.LifecycleState.Obsolete,
    };

    public string LocalTime => Info.LocalWriteUtc is { } t ? t.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "";

    public string PdmTime => Info.Pdm is { } p ? DateTime.SpecifyKind(p.VersionCreatedAtUtc, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "";
}
