using System.IO;
using System.Windows;
using System.Windows.Controls;
using Pdm.Contracts;

namespace Pdm.Explorer;

public sealed record TemplateFile(string Name, string Path, string Source);

/// <summary>
/// "Neu aus Vorlage" (E13): Vorlagen aus der HiCAD-Installation (HeliosMusterdateien), den Inventor-Vorlagen und
/// ProgramData\PDM W+E\Vorlagen (eigene Vorlagen, z. B. Zeichnungsliste).
/// </summary>
public partial class TemplateDialog : Window
{
    public TemplateDialog(string target)
    {
        InitializeComponent();
        TargetText.Text = "Ziel: " + target;
        List.ItemsSource = Find();
        Loaded += (_, _) => List.Focus();
    }

    public TemplateFile? Chosen => List.SelectedItem as TemplateFile;

    public string SubFolder => SubFolderBox.Text.Trim().Trim('\\', '/');

    public bool OpenAfter => OpenBox.IsChecked == true;

    /// <summary>Vorlagenordner in fester Reihenfolge; fehlende Ordner werden uebergangen.</summary>
    public static IReadOnlyList<TemplateFile> Find()
    {
        var result = new List<TemplateFile>();
        void Add(string folder, string source, string pattern = "*.*", SearchOption option = SearchOption.TopDirectoryOnly)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                foreach (var f in Directory.GetFiles(folder, pattern, option).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
                {
                    if (Path.GetFileName(f).StartsWith("~$", StringComparison.Ordinal)) continue;
                    result.Add(new TemplateFile(Path.GetFileNameWithoutExtension(f) + Path.GetExtension(f).ToLowerInvariant(), f, source));
                }
            }
            catch (Exception) { /* Ordner nicht lesbar: auslassen */ }
        }
        Add(Path.Combine(PdmPaths.DataDirectory, "Vorlagen"), "PDM W+E Vorlagen");
        Add(@"C:\HiCAD\HeliosMusterdateien", "HiCAD Musterdateien");
        var inventor = Directory.Exists(@"C:\Users\Public\Documents\Autodesk")
            ? Directory.GetDirectories(@"C:\Users\Public\Documents\Autodesk", "Inventor 20*").OrderByDescending(d => d).FirstOrDefault()
            : null;
        if (inventor is not null)
        {
            foreach (var pattern in new[] { "*.ipt", "*.iam", "*.idw" })
            {
                Add(Path.Combine(inventor, "Templates"), "Inventor-Vorlage (" + Path.GetFileName(inventor) + ")", pattern, SearchOption.AllDirectories);
            }
        }
        return result;
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => OkButton.IsEnabled = Chosen is not null;

    private void List_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Chosen is not null) DialogResult = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = Chosen is not null;
}
