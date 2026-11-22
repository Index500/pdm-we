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
/// Vorschlag (0.71.0): im selben Auftrag nur die Wurzel - die unveraenderten Teile darunter werden weiterverwendet und
/// behalten ihre Nummer; in einem anderen Auftrag alles aus dem Auftragsordner des Originals. Umschalten mit den beiden
/// Schaltflaechen über der Tabelle, einzelne Haken wie immer in der Tabelle selbst.
/// </summary>
public partial class CopyDialog : Window
{
    private readonly CopyPlan _plan;
    private readonly List<CopyRow> _rows;
    private readonly string _sourceOrder;

    /// <summary>Unveraenderte Teile weiterverwenden, statt jedem eine neue Nummer zu geben (siehe <see cref="DocumentCopy.Preselect"/>).</summary>
    private bool _reuse;

    public CopyDialog(CopyPlan plan, IEnumerable<ProjectItem> projects, ProjectInfo? preselect)
    {
        InitializeComponent();
        _plan = plan;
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
            r.Folder = targetOrder is null ? "" : DocumentCopy.SuggestFolder(r.Source.FolderPath, targetOrder);
            r.Name = DocumentCopy.SuggestName(r.Source.FileName, sourceNumber, project.Number);
        }
        // Derselbe Auftrag: eine Variante der Baugruppe - nur sie bekommt eine neue Nummer. Anderer Auftrag: alles kopieren.
        _reuse = targetOrder is not null && DocumentCopy.SameOrder(_sourceOrder, targetOrder);
        Apply();
    }

    /// <summary>
    /// Haken nach der Vorauswahl setzen und daneben sagen, was sie bedeutet. <paramref name="drawingsOnly"/>: nur die
    /// Zeichnungen - der Haken „Zeichnungen mitkopieren“ soll die Teile nicht anfassen, die von Hand gesetzt wurden.
    /// </summary>
    private void Apply(bool drawingsOnly = false)
    {
        var pre = DocumentCopy.Preselect(_plan, _sourceOrder, _reuse, DrawingsBox.IsChecked == true);
        foreach (var r in _rows.Where(r => !drawingsOnly || r.Source.IsDrawing)) r.Copy = pre.Contains(r.Source.DocumentId);
        PreselectText.Text = _reuse
            ? $"Vorschlag: {pre.Count} von {_plan.Files.Count} Datei(en) neu – die übrigen bleiben die Originale und werden mitverwendet."
            : $"Vorschlag: {pre.Count} von {_plan.Files.Count} Datei(en) kopieren und neu nummerieren.";
    }

    private void OnReuse(object sender, RoutedEventArgs e)
    {
        _reuse = true;
        Apply();
    }

    private void OnAllNew(object sender, RoutedEventArgs e)
    {
        _reuse = false;
        Apply();
    }

    private void OnDrawings(object sender, RoutedEventArgs e) => Apply(drawingsOnly: true);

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
