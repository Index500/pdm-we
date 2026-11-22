using System.IO;
using System.Windows;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>
/// Neuer Dateiname (Endung bleibt) und Zielordner. Erlaubt ist der eigene Auftragsordner - und der
/// Wiederholteil-Ordner (0.72.0): Dorthin verschoben wird das Teil auftragsübergreifend weiterverwendet.
/// </summary>
public partial class RenameDialog : Window
{
    private readonly string _extension;
    private readonly string _orderFolder;
    private readonly bool _wasRepeatPart;

    public RenameDialog(string number, string folderPath, string fileName, IEnumerable<string> knownFolders)
    {
        InitializeComponent();
        _extension = Path.GetExtension(fileName);
        _orderFolder = folderPath.Split('/', 2)[0];
        _wasRepeatPart = RepeatParts.IsFolder(_orderFolder);
        HintText.Text = $"{number}  {folderPath}/{fileName}";
        ExtensionText.Text = _extension;
        NameBox.Text = Path.GetFileNameWithoutExtension(fileName);
        FolderBox.ItemsSource = knownFolders.Append(folderPath).Append(RepeatParts.FolderName).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(f => Allowed(f.Split('/', 2)[0]))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        FolderBox.Text = folderPath;
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    public string FileName => NameBox.Text.Trim() + _extension;

    public string FolderPath => (FolderBox.Text ?? "").Trim().Replace(Path.DirectorySeparatorChar, '/').Trim('/');

    /// <summary>Das Teil wird mit diesem Ziel zum Wiederholteil (vorher gehörte es einem Auftrag).</summary>
    public bool BecomesRepeatPart => !_wasRepeatPart && RepeatParts.Contains(FolderPath);

    private bool Allowed(string first) =>
        first.Equals(_orderFolder, StringComparison.OrdinalIgnoreCase) || RepeatParts.IsFolder(first);

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (NameBox.Text.Trim().Length == 0) { NameBox.Focus(); return; }
        if (!Allowed(FolderPath.Split('/', 2)[0]))
        {
            MessageBox.Show($"Der Ordner muss im Auftragsordner „{_orderFolder}“ liegen (z. B. {_orderFolder}/02_Bauteile) "
                            + $"oder im Wiederholteil-Ordner „{RepeatParts.FolderName}“.", "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
            FolderBox.Focus();
            return;
        }
        if (BecomesRepeatPart && MessageBox.Show(
                $"„{FileName}“ wird ein Wiederholteil: Es gehört dann keinem Auftrag mehr, behält Nummer, Versionen und Index "
                + "und wird von allen Aufträgen dieselbe Datei verwendet. Eine spätere Änderung wirkt überall.\n\nVerschieben?",
                "PDM W+E – Wiederholteil", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return;
        }
        DialogResult = true;
    }
}
