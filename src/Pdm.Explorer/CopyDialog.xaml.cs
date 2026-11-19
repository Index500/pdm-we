using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Zeile im Kopierdialog: Quelle, ob kopiert wird, neuer Ordner und Name.</summary>
public sealed partial class CopyRow(CopySource source) : ObservableObject
{
    public CopySource Source { get; } = source;

    public string Original => Source.FolderPath + "/" + Source.FileName;

    /// <summary>Die Wurzel wird immer kopiert.</summary>
    public bool CanToggle => !Source.IsRoot;

    [ObservableProperty] private bool _copy;
    [ObservableProperty] private string _folder = "";
    [ObservableProperty] private string _name = "";
}

/// <summary>
/// Kopieren mit neuer Nummer: Ziel-Projekt (Auftragsordner auf diesem Rechner), welche Dateien kopiert werden und wie sie heissen.
/// Vorschlag: alles aus dem Auftragsordner des Originals wird kopiert, Teile aus anderen Ordnern (z. B. Normteile) bleiben Originale.
/// </summary>
public partial class CopyDialog : Window
{
    private readonly List<CopyRow> _rows;
    private readonly string _sourceOrder;

    public CopyDialog(CopyPlan plan, IEnumerable<ProjectItem> projects, ProjectInfo? preselect)
    {
        InitializeComponent();
        var root = plan.Files.First(f => f.IsRoot);
        _sourceOrder = root.FolderPath.Split('/', 2)[0];
        HintText.Text = $"{root.Number}  {root.FolderPath}/{root.FileName}  ·  {plan.Files.Count(f => !f.IsDrawing)} Datei(en) im Satz, {plan.Files.Count(f => f.IsDrawing)} Zeichnung(en)";
        _rows = plan.Files.Select(f => new CopyRow(f)).ToList();
        Grid.ItemsSource = _rows;
        var list = projects.Where(p => p.Project is not null).ToList();
        ProjectBox.ItemsSource = list;
        ProjectBox.SelectedItem = list.FirstOrDefault(p => p.Project!.Id == preselect?.Id) ?? list.FirstOrDefault();
    }

    /// <summary>Gewaehltes Ziel-Projekt und sein Auftragsordner auf diesem Rechner.</summary>
    public ProjectInfo? Project => (ProjectBox.SelectedItem as ProjectItem)?.Project;

    public string? OrderFolder { get; private set; }

    public IReadOnlyList<CopyItem> Items => _rows.Where(r => r.Copy)
        .Select(r => new CopyItem(r.Source, r.Folder.Trim().Replace(System.IO.Path.DirectorySeparatorChar, '/').Trim('/'), r.Name.Trim())).ToList();

    private void OnProjectChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (Project is not { } project) return;
        OrderFolder = LocalWorkspace.FindOrderFolder(project.Number);
        var targetOrder = OrderFolder is null ? null : System.IO.Path.GetFileName(OrderFolder);
        FolderText.Text = OrderFolder is null
            ? $"Den Auftragsordner zu {project.Number} gibt es auf diesem Rechner nicht – bitte zuerst anlegen (gesucht in: {string.Join("; ", LocalWorkspace.Roots())})."
            : "Ziel: " + OrderFolder;
        var sourceNumber = DocumentCopy.ProjectNumberOf(_sourceOrder);
        foreach (var r in _rows)
        {
            var inOrder = r.Source.FolderPath.Split('/', 2)[0].Equals(_sourceOrder, StringComparison.OrdinalIgnoreCase);
            // Simulationsdateien (AIP\FEA) rechnet die Kopie neu - sie sind nicht vorgewaehlt (0.68.0)
            r.Copy = r.Source.IsRoot
                || (inOrder && !DocumentCopy.IsSimulationFile(r.Source.FileName) && (!r.Source.IsDrawing || DrawingsBox.IsChecked == true));
            r.Folder = targetOrder is null ? "" : DocumentCopy.SuggestFolder(r.Source.FolderPath, targetOrder);
            r.Name = DocumentCopy.SuggestName(r.Source.FileName, sourceNumber, project.Number);
        }
    }

    private void OnDrawings(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows.Where(r => r.Source.IsDrawing)) r.Copy = DrawingsBox.IsChecked == true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Grid.CommitEdit();
        Grid.CommitEdit();
        if (OrderFolder is null)
        {
            MessageBox.Show(FolderText.Text, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var order = System.IO.Path.GetFileName(OrderFolder);
        var wrong = Items.Where(i => i.FileName.Length == 0 || !i.FolderPath.Split('/', 2)[0].Equals(order, StringComparison.OrdinalIgnoreCase)).ToList();
        if (wrong.Count > 0)
        {
            MessageBox.Show($"Jede Kopie braucht einen Namen und einen Ordner im Auftragsordner „{order}“:\n\n" + string.Join("\n", wrong.Select(w => w.Source.FileName)),
                "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }
}
