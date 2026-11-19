using System.IO;
using System.Windows;
using System.Windows.Controls;
using Pdm.Client.Windows;

namespace Pdm.Explorer;

/// <summary>
/// "Neu aus Vorlage" (E13): Vorlagen aus der HiCAD-Installation (HeliosMusterdateien), den Inventor-Vorlagen und
/// ProgramData\PDM W+E\Vorlagen (eigene Vorlagen, z. B. Zeichnungsliste). Liste und Vorschlag fuer den Unterordner
/// kommen aus <see cref="CadTemplates"/> - das Inventor-Add-in zeigt dieselben Vorlagen.
/// </summary>
public partial class TemplateDialog : Window
{
    private readonly string _orderFolder;
    private string _suggested = "";

    public TemplateDialog(string orderFolder)
    {
        InitializeComponent();
        _orderFolder = orderFolder;
        _suggested = SubFolderBox.Text.Trim();
        TargetText.Text = "Ziel: " + orderFolder;
        List.ItemsSource = CadTemplates.Find();
        Loaded += (_, _) => List.Focus();
    }

    public TemplateFile? Chosen => List.SelectedItem as TemplateFile;

    public string SubFolder => SubFolderBox.Text.Trim().Trim('\\', '/');

    public bool OpenAfter => OpenBox.IsChecked == true;

    /// <summary>
    /// Unterordner zur gewaehlten Vorlage vorschlagen (Zeichnung nach 06_Zeichnungen, Bauteil und Baugruppe in dessen
    /// Unterordner) - was der Anwender selbst eingetragen hat, bleibt stehen.
    /// </summary>
    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        OkButton.IsEnabled = Chosen is not null;
        if (Chosen is not { } template) return;
        if (_suggested.Length > 0 && SubFolderBox.Text.Trim() != _suggested) return;
        _suggested = CadTemplates.SuggestSubFolder(_orderFolder, Path.GetExtension(template.Path));
        SubFolderBox.Text = _suggested;
    }

    private void List_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Chosen is not null) DialogResult = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = Chosen is not null;
}
