using System.Net.Http;
using System.Windows;
using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Zeile der Paketliste.</summary>
public sealed record PackageListRow(PackageInfo Info)
{
    public string Number => Info.Number;

    public string Title => Info.Title;

    public string StatusText => Info.Status switch
    {
        PackageStatus.InReview => "In Prüfung",
        PackageStatus.Released => "Freigegeben",
        PackageStatus.Rejected => "Zurückgewiesen",
        PackageStatus.Withdrawn => "Zurückgezogen",
        _ => Info.Status.ToString(),
    };

    public string CreatedBy => Texts.ShortUser(Info.CreatedBy);

    public string AssignedTo => Info.AssignedTo is null ? "alle" : Texts.ShortUser(Info.AssignedTo);

    public string Closed => Info.ClosedAtUtc is { } at
        ? $"{Texts.ShortUser(Info.ClosedBy)}, {at.ToLocalTime():dd.MM.yyyy HH:mm}{(Info.Comment is { } c ? " – " + c : "")}"
        : Info.Comment ?? "";
}

/// <summary>Freigabepakete: offene (und auf Wunsch abgeschlossene) Pakete, freigeben, zurueckweisen, zurueckziehen.</summary>
public partial class PackagesWindow : Window
{
    private readonly PdmClient _client;
    private readonly UserInfo? _me;

    /// <summary>Etwas freigegeben/zurueckgewiesen? Dann aktualisiert der Explorer Liste und Aufgaben.</summary>
    public bool Changed { get; private set; }

    public PackagesWindow(PdmClient client, UserInfo? me)
    {
        InitializeComponent();
        _client = client;
        _me = me;
        Loaded += (_, _) => _ = LoadAsync(null);
    }

    private PackageInfo? Current => (PackagesGrid.SelectedItem as PackageListRow)?.Info;

    private bool Has(PdmRole role) => _me is null || _me.Has(role);

    private async Task LoadAsync(Guid? select)
    {
        try
        {
            var list = await _client.GetPackagesAsync(AllBox.IsChecked == true);
            var rows = list.Select(p => new PackageListRow(p)).ToList();
            PackagesGrid.ItemsSource = rows;
            PackagesGrid.SelectedItem = rows.FirstOrDefault(r => r.Info.Id == select) ?? rows.FirstOrDefault();
            var open = list.Count(p => p.Status == PackageStatus.InReview);
            Summary.Text = open == 0 ? "Keine offenen Pakete" : $"{open} Paket(e) in Prüfung";
        }
        catch (Exception ex) when (ex is HttpRequestException or PdmClientException)
        {
            Summary.Text = "Server nicht erreichbar: " + ex.Message;
        }
        OnSelectionChanged(this, null!);
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = LoadAsync(Current?.Id);

    private void OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var p = Current;
        DocumentsGrid.ItemsSource = p?.Documents;
        var open = p?.Status == PackageStatus.InReview;
        ReleaseButton.IsEnabled = RejectButton.IsEnabled = open && Has(PdmRole.Reviewer);
        WithdrawButton.IsEnabled = open && (_me is null || _me.Has(PdmRole.Admin)
                                            || string.Equals(p!.CreatedBy, _me.Login, StringComparison.OrdinalIgnoreCase));
    }

    private async void OnRelease(object sender, RoutedEventArgs e)
    {
        if (Current is not { } p) return;
        if (MessageBox.Show($"Paket {p.Number} „{p.Title}“ mit {p.Documents.Count} Dokument(en) freigeben?\n\nAlle bekommen ihren nächsten Index; Ableitungen und ERP-Übergabe laufen wie bei jeder Freigabe.",
                "PDM W+E – Paket freigeben", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await RunAsync(p.Id, () => _client.ReleasePackageAsync(p.Id), "freigegeben");
    }

    private async void OnReject(object sender, RoutedEventArgs e)
    {
        if (Current is not { } p) return;
        var dialog = new NameDialog($"Paket {p.Number} zurückweisen", "Was ist zu ändern? Der Text geht als Aufgabe „Überarbeiten“ an den Einreicher.",
            null, false, false, false) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        await RunAsync(p.Id, () => _client.RejectPackageAsync(p.Id, dialog.NameText), "zurückgewiesen");
    }

    private async void OnWithdraw(object sender, RoutedEventArgs e)
    {
        if (Current is not { } p) return;
        if (MessageBox.Show($"Paket {p.Number} „{p.Title}“ zurückziehen? Die Dokumente gehen zurück in Arbeit.",
                "PDM W+E – Paket zurückziehen", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await RunAsync(p.Id, () => _client.WithdrawPackageAsync(p.Id), "zurückgezogen");
    }

    private async Task RunAsync(Guid id, Func<Task<PackageInfo>> action, string done)
    {
        IsEnabled = false;
        try
        {
            var result = await action();
            Changed = true;
            await LoadAsync(id);
            Summary.Text = $"Paket {result.Number} {done}";
        }
        catch (PdmClientException ex)
        {
            var details = ex.Problem.Details is { Count: > 0 } d ? "\n\n• " + string.Join("\n• ", d.Take(20)) : "";
            MessageBox.Show(ex.Problem.Message + details, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (HttpRequestException ex)
        {
            MessageBox.Show("Server nicht erreichbar: " + ex.Message, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsEnabled = true;
        }
    }
}
