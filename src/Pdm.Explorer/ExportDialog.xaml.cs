using System.IO;
using System.Windows;
using Microsoft.Win32;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Projekt exportieren: Stand (freigegeben/neueste), Inhalt, Zielordner, ZIP.</summary>
public partial class ExportDialog : Window
{
    public ExportDialog(ProjectInfo project, string? defaultTarget)
    {
        InitializeComponent();
        Heading.Text = $"Projekt {project.Number} exportieren";
        TargetBox.Text = defaultTarget ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
    }

    public ExportScope Scope => LatestBox.IsChecked == true ? ExportScope.Latest : ExportScope.Released;

    public bool IncludeObsolete => ObsoleteBox.IsChecked == true;

    public bool DrawingList => DrawingListBox.IsChecked == true;

    public string Target => TargetBox.Text.Trim();

    public ExportOptions Options => new(CadBox.IsChecked == true, DerivativesBox.IsChecked == true, BomsBox.IsChecked == true, ZipBox.IsChecked == true);

    private void OnPick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Zielordner für den Export", InitialDirectory = Directory.Exists(Target) ? Target : null };
        if (dialog.ShowDialog(this) == true) TargetBox.Text = dialog.FolderName;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!Directory.Exists(Target))
        {
            MessageBox.Show(this, "Den Zielordner gibt es nicht.", "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (CadBox.IsChecked != true && DerivativesBox.IsChecked != true && BomsBox.IsChecked != true && DrawingListBox.IsChecked != true)
        {
            MessageBox.Show(this, "Bitte mindestens einen Inhalt wählen.", "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }
}
