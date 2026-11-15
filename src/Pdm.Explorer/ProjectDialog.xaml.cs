using System.Windows;
using Pdm.Contracts;

namespace Pdm.Explorer;

public partial class ProjectDialog : Window
{
    private readonly ProjectInfo? _existing;

    public ProjectDialog(ProjectInfo? existing)
    {
        InitializeComponent();
        _existing = existing;
        Heading.Text = existing is null ? "Neues Projekt" : $"Projekt {existing.Number} bearbeiten";
        NumberBox.Text = existing?.Number ?? "";
        NumberBox.IsEnabled = existing is null;
        NameBox.Text = existing?.Name ?? "";
        CustomerBox.Text = existing?.Customer ?? "";
        StatusBox.SelectedIndex = existing?.Status == ProjectStatus.Closed ? 1 : 0;
        ColorPdfBox.IsChecked = ProjectSettings.IsColorPdf(existing?.Attributes);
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
        Result = new ProjectSaveRequest(
            NumberBox.Text.Trim(),
            NameBox.Text.Trim(),
            string.IsNullOrWhiteSpace(CustomerBox.Text) ? null : CustomerBox.Text.Trim(),
            StatusBox.SelectedIndex == 1 ? ProjectStatus.Closed : ProjectStatus.Open,
            Attributes());
        DialogResult = true;
    }

    /// <summary>Vorhandene Projektattribute mit der Einstellung „PDFs farbig“.</summary>
    private Dictionary<string, string> Attributes()
    {
        var attributes = _existing?.Attributes is { } a ? new Dictionary<string, string>(a) : new Dictionary<string, string>();
        if (ColorPdfBox.IsChecked == true) attributes[ProjectSettings.ColorPdf] = "ja";
        else attributes.Remove(ProjectSettings.ColorPdf);
        return attributes;
    }
}
