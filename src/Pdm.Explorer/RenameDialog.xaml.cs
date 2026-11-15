using System.IO;
using System.Windows;

namespace Pdm.Explorer;

/// <summary>Neuer Dateiname (Endung bleibt) und Zielordner im selben Auftragsordner.</summary>
public partial class RenameDialog : Window
{
    private readonly string _extension;
    private readonly string _orderFolder;

    public RenameDialog(string number, string folderPath, string fileName, IEnumerable<string> knownFolders)
    {
        InitializeComponent();
        _extension = Path.GetExtension(fileName);
        _orderFolder = folderPath.Split('/', 2)[0];
        HintText.Text = $"{number}  {folderPath}/{fileName}";
        ExtensionText.Text = _extension;
        NameBox.Text = Path.GetFileNameWithoutExtension(fileName);
        FolderBox.ItemsSource = knownFolders.Append(folderPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(f => f.Split('/', 2)[0].Equals(_orderFolder, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        FolderBox.Text = folderPath;
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    public string FileName => NameBox.Text.Trim() + _extension;

    public string FolderPath => (FolderBox.Text ?? "").Trim().Replace(Path.DirectorySeparatorChar, '/').Trim('/');

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (NameBox.Text.Trim().Length == 0) { NameBox.Focus(); return; }
        if (!FolderPath.Split('/', 2)[0].Equals(_orderFolder, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show($"Der Ordner muss im Auftragsordner „{_orderFolder}“ liegen (z. B. {_orderFolder}/02_Bauteile).", "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
            FolderBox.Focus();
            return;
        }
        DialogResult = true;
    }
}
