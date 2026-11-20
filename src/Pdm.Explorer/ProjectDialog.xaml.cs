using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Benutzer in der Teamliste des Projekts.</summary>
public sealed partial class TeamRow(UserInfo user, bool member) : ObservableObject
{
    public UserInfo User { get; } = user;

    public string Label => $"{User.DisplayName} ({Texts.ShortUser(User.Login)})";

    [ObservableProperty] private bool _member = member;
}

public partial class ProjectDialog : Window
{
    private readonly ProjectInfo? _existing;
    private readonly List<TeamRow> _team;
    private readonly bool _isAdmin;

    public ProjectDialog(ProjectInfo? existing, IReadOnlyList<UserInfo> users, bool isAdmin)
    {
        InitializeComponent();
        _existing = existing;
        _isAdmin = isAdmin;
        Heading.Text = existing is null ? "Neues Projekt" : $"Projekt {existing.Number} bearbeiten";
        NumberBox.Text = existing?.Number ?? "";
        NumberBox.IsEnabled = existing is null;
        NameBox.Text = existing?.Name ?? "";
        CustomerBox.Text = existing?.Customer ?? "";
        OrderNumberBox.Text = existing?.Attributes?.GetValueOrDefault(ProjectSettings.OrderNumberKey) ?? "";
        ShortKeyBox.Text = ProjectSettings.ShortKey(existing?.Attributes) ?? "";
        StatusBox.SelectedIndex = existing?.Status == ProjectStatus.Closed ? 1 : 0;
        ColorPdfBox.IsChecked = ProjectSettings.IsColorPdf(existing?.Attributes);
        var formats = ProjectSettings.ReleaseFormats(existing?.Attributes);
        foreach (var (box, format) in FormatBoxes()) box.IsChecked = formats is null || formats.Contains(format);
        FooterBox.IsChecked = ProjectSettings.IsPdfFooter(existing?.Attributes);
        CopyBox.IsChecked = ProjectSettings.IsOrderFolderCopy(existing?.Attributes);
        SubfolderBox.Text = ProjectSettings.OrderSubfolder(existing?.Attributes) ?? "";
        DrawingNumbersBox.IsChecked = existing is null || ProjectSettings.UsesDrawingNumbers(existing.Attributes);

        var team = existing?.Team ?? [];
        _team = users.Where(u => u.Active && u.Has(PdmRole.Designer) || team.Contains(u.Login, StringComparer.OrdinalIgnoreCase))
            .Select(u => new TeamRow(u, team.Contains(u.Login, StringComparer.OrdinalIgnoreCase))).ToList();
        TeamList.ItemsSource = _team;
        TeamList.IsEnabled = isAdmin;
        TeamHint.Text = (team.Count == 0 ? "Kein Team: alle Konstrukteure dürfen ändern. " : "Nur das Team (und der Admin) darf die Dokumente ändern; lesen dürfen alle, prüfen und freigeben die Prüfer. ")
                        + (isAdmin ? "Abgeschlossene Projekte kann nur noch der Admin ändern." : "Das Team legt der Admin fest.");
        Loaded += (_, _) => (existing is null ? NumberBox : NameBox).Focus();
    }

    public ProjectSaveRequest? Result { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NumberBox.Text) || string.IsNullOrWhiteSpace(NameBox.Text))
        {
            MessageBox.Show(this, "Projektnummer und Projektbezeichnung sind Pflichtfelder.", "Projekt", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (ProjectSettings.CheckSubfolder(SubfolderBox.Text) is { } problem)
        {
            MessageBox.Show(this, problem, "Projekt", MessageBoxButton.OK, MessageBoxImage.Information);
            SubfolderBox.Focus();
            return;
        }
        Result = new ProjectSaveRequest(
            NumberBox.Text.Trim(),
            NameBox.Text.Trim(),
            string.IsNullOrWhiteSpace(CustomerBox.Text) ? null : CustomerBox.Text.Trim(),
            StatusBox.SelectedIndex == 1 ? ProjectStatus.Closed : ProjectStatus.Open,
            Attributes(),
            _isAdmin ? _team.Where(t => t.Member).Select(t => t.User.Login).ToList() : null);   // null = Team unveraendert
        DialogResult = true;
    }

    private (System.Windows.Controls.CheckBox Box, DerivativeFormat Format)[] FormatBoxes() =>
        [(FormatPdf, DerivativeFormat.Pdf), (FormatDwg, DerivativeFormat.Dwg), (FormatStep, DerivativeFormat.Step), (FormatDxf, DerivativeFormat.Dxf)];

    /// <summary>Vorhandene Projektattribute mit den Ableitungs-Einstellungen; Standardwerte werden nicht gespeichert.</summary>
    private Dictionary<string, string> Attributes()
    {
        var attributes = _existing?.Attributes is { } a ? new Dictionary<string, string>(a) : new Dictionary<string, string>();
        void Set(string key, string? value)
        {
            if (value is null) attributes.Remove(key);
            else attributes[key] = value;
        }
        Set(ProjectSettings.OrderNumberKey, string.IsNullOrWhiteSpace(OrderNumberBox.Text) ? null : OrderNumberBox.Text.Trim());
        Set(ProjectSettings.ShortKeyKey, string.IsNullOrWhiteSpace(ShortKeyBox.Text) ? null : ShortKeyBox.Text.Trim());
        Set(ProjectSettings.ColorPdf, ColorPdfBox.IsChecked == true ? "ja" : null);
        var formats = FormatBoxes().Where(f => f.Box.IsChecked == true).Select(f => f.Format).ToList();
        Set(ProjectSettings.ReleaseFormatsKey, formats.Count == 4 ? null : ProjectSettings.FormatList(formats));
        Set(ProjectSettings.PdfFooterKey, FooterBox.IsChecked == true ? null : "nein");
        Set(ProjectSettings.OrderFolderCopyKey, CopyBox.IsChecked == true ? null : "nein");
        Set(ProjectSettings.OrderSubfolderKey, string.IsNullOrWhiteSpace(SubfolderBox.Text) ? null : SubfolderBox.Text.Trim());
        Set(ProjectSettings.DrawingNumbersKey, DrawingNumbersBox.IsChecked == true ? "ja" : "nein");
        return attributes;
    }
}
