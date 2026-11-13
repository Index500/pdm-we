using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Benutzer und Rollen verwalten (nur Admin, E12).</summary>
public partial class UsersWindow : Window
{
    private readonly PdmClient _client;
    private readonly ObservableCollection<UserRow> _rows = new();

    public UsersWindow(PdmClient client, IReadOnlyList<UserInfo> users)
    {
        InitializeComponent();
        _client = client;
        foreach (var u in users) _rows.Add(new UserRow(u));
        Grid.ItemsSource = _rows;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var login = NewLogin.Text.Trim();
        if (!login.Contains('\\'))
        {
            MessageBox.Show(this, "Anmeldenamen wie in Windows eingeben, z. B. WAGNER\\mmuster.", "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_rows.Any(r => string.Equals(r.Login, login, StringComparison.OrdinalIgnoreCase))) return;
        _rows.Add(new UserRow(new UserInfo(login, login[(login.LastIndexOf('\\') + 1)..], PdmRole.Designer, true, DateTime.UtcNow, null)) { IsDirty = true });
        NewLogin.Clear();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var dirty = _rows.Where(r => r.IsDirty).ToList();
        try
        {
            foreach (var r in dirty)
            {
                var saved = await _client.SaveUserAsync(new UserSaveRequest(r.Login, r.DisplayName, r.Roles, r.Active));
                _rows[_rows.IndexOf(r)] = new UserRow(saved);
            }
            MessageBox.Show(this, $"{dirty.Count} Benutzer gespeichert.", "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (PdmClientException ex)
        {
            MessageBox.Show(this, ex.Problem.Message, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

public sealed partial class UserRow(UserInfo info) : ObservableObject
{
    public string Login { get; } = info.Login;

    [ObservableProperty] private string _displayName = info.DisplayName;
    [ObservableProperty] private bool _designer = (info.Roles & PdmRole.Designer) != 0;
    [ObservableProperty] private bool _reviewer = (info.Roles & PdmRole.Reviewer) != 0;
    [ObservableProperty] private bool _admin = (info.Roles & PdmRole.Admin) != 0;
    [ObservableProperty] private bool _active = info.Active;

    public string LastSeen => info.LastSeenUtc is { } t ? DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "–";

    public bool IsDirty { get; set; }

    public PdmRole Roles => (Designer ? PdmRole.Designer : 0) | (Reviewer ? PdmRole.Reviewer : 0) | (Admin ? PdmRole.Admin : 0);

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        IsDirty = true;
    }
}
