using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Inventor;

/// <summary>Was „Neu mit PDM-Nummer“ anlegt.</summary>
/// <param name="Project">Projekt, aus dessen Nummernkreis der Dateiname kommt.</param>
/// <param name="OrderFolder">Auftragsordner des Projekts auf diesem Rechner.</param>
/// <param name="SubFolder">Unterordner darin ("06_Zeichnungen/02_Bauteile"), leer = direkt im Auftragsordner.</param>
/// <param name="Template">Vorlage, aus der die neue Datei entsteht; null = das aktive, noch nicht gespeicherte Dokument.</param>
/// <param name="Benennung">Inhalt / Benennung - das Einzige, was von Hand kommt; die Nummer vergibt das PDM.</param>
/// <param name="Open">Neue Datei aus der Vorlage danach in Inventor oeffnen.</param>
internal sealed record NewFileChoice(ProjectInfo Project, string OrderFolder, string SubFolder, TemplateFile? Template, string Benennung, bool Open);

/// <summary>
/// „Neu mit PDM-Nummer“ im Add-in: Das aktive, noch nicht gespeicherte Dokument unter der naechsten Nummer im
/// Auftragsordner speichern, oder eine neue Datei aus einer Vorlage anlegen. Die Vorlagen sind dieselben wie im
/// Explorer (<see cref="CadTemplates"/>).
/// </summary>
internal sealed class TemplateForm : Form
{
    private readonly ComboBox _project = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly ComboBox _folder = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 620, Margin = new Padding(0, 6, 0, 0), DisplayMember = nameof(FolderChoice.Text) };
    private readonly Label _target = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(620, 0), Margin = new Padding(0, 4, 0, 0) };
    private readonly string? _workingFolder;
    private readonly RadioButton _active;
    private readonly RadioButton _fromTemplate = new() { Text = "Neu aus Vorlage:", AutoSize = true, Margin = new Padding(0, 10, 0, 2) };
    private readonly TextBox _filter = new() { Width = 620, Margin = new Padding(18, 0, 0, 4) };
    private readonly ListBox _list = new() { Width = 620, Height = 240, Margin = new Padding(18, 0, 0, 0), DisplayMember = nameof(TemplateChoice.Text) };
    private readonly TextBox _benennung = new() { Width = 420, MaxLength = 200 };
    private readonly ComboBox _subFolder = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 420 };
    private readonly CheckBox _open = new() { Text = "danach öffnen", Checked = true, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
    private readonly IReadOnlyList<TemplateChoice> _templates;
    private readonly string? _activeExtension;
    private string _suggested = "";

    private sealed record TemplateChoice(TemplateFile File)
    {
        public string Text => File.Name + "   –   " + File.Source;
    }

    private sealed record ProjectChoice(ProjectInfo Project)
    {
        public string Text => $"{Project.Number}  {Project.Name}" + (Project.Customer is { } c ? $" ({c})" : "");
    }

    /// <summary>Auftragsordner zur Auswahl: der, in dem gearbeitet wird, oder der des Projekts.</summary>
    private sealed record FolderChoice(string Path, bool Working)
    {
        public string Text => (Working ? "Hier wird gearbeitet:  " : "Auftragsordner des Projekts:  ") + Path;
    }

    private TemplateForm(IReadOnlyList<ProjectInfo> projects, ProjectInfo? preselect, string? activeName, string? activeExtension, string? workingFolder)
    {
        _activeExtension = activeExtension;
        _workingFolder = workingFolder;
        _active = new RadioButton
        {
            Text = activeName is null ? "Aktives Dokument speichern" : $"Aktives Dokument „{activeName}“ speichern",
            AutoSize = true,
            Enabled = activeName is not null,
            Checked = activeName is not null,
            Margin = new Padding(0, 12, 0, 0),
        };
        _fromTemplate.Checked = activeName is null;
        _templates = CadTemplates.Find(CadTemplates.InventorExtensions).Select(t => new TemplateChoice(t)).ToList();

        Text = "PDM W+E – Neu mit PDM-Nummer";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = new Font("Segoe UI", 9.5f);
        Padding = new Padding(14);

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var projectRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        projectRow.Controls.AddRange([new Label { AutoSize = true, Text = "Projekt", Margin = new Padding(0, 6, 8, 0) }, _project]);
        var nameRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
        nameRow.Controls.AddRange([new Label { AutoSize = true, Text = "Benennung", Margin = new Padding(0, 6, 8, 0) }, _benennung]);
        var subRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        subRow.Controls.AddRange([new Label { AutoSize = true, Text = "Unterordner", Margin = new Padding(0, 6, 8, 0) }, _subFolder]);
        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(620, 0),
            ForeColor = Color.DimGray,
            Margin = new Padding(0, 10, 0, 0),
            Text = "Bauteile und Baugruppen bekommen die nächste Bauteilnummer (EN-10001) als Dateinamen und als "
                   + "Bauteilnummer; jede Nummer wird nur einmal vergeben. Eine Zeichnung heißt wie das Modell, das sie "
                   + "zeigt (EN-10001.idw, eine zweite dazu EN-10001_2) – hat sie noch keine Ansicht, bekommt sie eine "
                   + "eigene Nummer. Alles andere bekommt die nächste Nummer des Projekts (25031_01). Von Hand kommt nur "
                   + "die Benennung – sie steht danach in den iProperties und im PDM. Die Datei wird im Auftragsordner "
                   + "angelegt und gleich eingecheckt; umbenennen geht später über „Umbenennen …“.",
        };
        var ok = new Button { Text = "Anlegen", AutoSize = true };
        var cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = false, Width = 620, Height = 36, Margin = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.AddRange([projectRow, _folder, _target, _active, _fromTemplate, _filter, _list, nameRow, subRow, _open, hint, buttons]);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;

        _project.DisplayMember = nameof(ProjectChoice.Text);
        var choices = projects.Where(p => p.Status == ProjectStatus.Open).OrderByDescending(p => p.Number).Select(p => new ProjectChoice(p)).ToList();
        _project.Items.AddRange(choices.ToArray<object>());
        _project.SelectedIndexChanged += (_, _) => ShowTarget();
        _folder.SelectedIndexChanged += (_, _) => FillSubFolders();
        _filter.TextChanged += (_, _) => FillList();
        _list.SelectedIndexChanged += (_, _) => { _fromTemplate.Checked = true; Suggest(); };
        _list.DoubleClick += (_, _) => { if (Chosen() is not null) ok.PerformClick(); };
        _active.CheckedChanged += (_, _) => { Modes(); Suggest(); };
        _fromTemplate.CheckedChanged += (_, _) => { Modes(); Suggest(); };
        ok.Click += (_, _) => { if (Check()) DialogResult = DialogResult.OK; };
        FillList();
        Modes();
        _project.SelectedItem = choices.FirstOrDefault(c => c.Project.Id == preselect?.Id) ?? choices.FirstOrDefault();
        if (_project.SelectedItem is null) ShowTarget();     // kein offenes Projekt: Hinweis statt leerem Ziel
    }

    public string? OrderFolder => (_folder.SelectedItem as FolderChoice)?.Path;

    /// <summary>Ist der gewaehlte Ordner der, in dem gerade gearbeitet wird?</summary>
    private bool AtWork => (_folder.SelectedItem as FolderChoice)?.Working == true;

    private ProjectInfo? Project => (_project.SelectedItem as ProjectChoice)?.Project;

    private TemplateFile? Chosen() => _fromTemplate.Checked ? (_list.SelectedItem as TemplateChoice)?.File : null;

    /// <summary>Endung der Datei, die entsteht - aus der Vorlage bzw. aus dem aktiven Dokument.</summary>
    private string Extension() => Chosen() is { } t ? Path.GetExtension(t.Path).ToLowerInvariant() : _activeExtension ?? "";

    private void Modes()
    {
        _filter.Enabled = _list.Enabled = _fromTemplate.Checked;
        _open.Enabled = _fromTemplate.Checked;
    }

    private void FillList()
    {
        var filter = _filter.Text.Trim();
        var selected = (_list.SelectedItem as TemplateChoice)?.File.Path;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var t in _templates.Where(t => filter.Length == 0 || t.File.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)))
        {
            var index = _list.Items.Add(t);
            if (t.File.Path == selected) _list.SelectedIndex = index;
        }
        _list.EndUpdate();
    }

    /// <summary>
    /// Auftragsordner zur Wahl stellen (0.66.0, Entscheidung 19): zuerst der, in dem gerade gearbeitet wird, dann der
    /// des Projekts. Gibt es nur einen, bleibt die Liste stehen und zeigt ihn.
    /// </summary>
    private void ShowTarget()
    {
        var working = _workingFolder is null ? null : Path.GetFullPath(_workingFolder);
        _folder.Items.Clear();
        if (Project is { } p)
        {
            foreach (var path in CadTemplates.TargetFolders(p, working))
            {
                _folder.Items.Add(new FolderChoice(path, string.Equals(path, working, StringComparison.OrdinalIgnoreCase)));
            }
            if (_folder.Items.Count > 0) _folder.SelectedIndex = 0;
        }
        _folder.Enabled = _folder.Items.Count > 1;
        _target.Text = Project is not { } project
            ? "Es gibt kein offenes Projekt – bitte zuerst im Explorer eins anlegen."
            : OrderFolder is null
                ? $"Den Auftragsordner zu {project.Number} gibt es auf diesem Rechner nicht – bitte zuerst anlegen."
                : _folder.Items.Count > 1
                    ? "Die neue Datei gehört dorthin, wo gerade gearbeitet wird – oben umstellbar."
                    : "";
        _target.ForeColor = OrderFolder is null ? Color.Firebrick : Color.DimGray;
        FillSubFolders();
    }

    private void FillSubFolders()
    {
        _subFolder.Items.Clear();
        if (OrderFolder is { } folder) _subFolder.Items.AddRange(CadTemplates.SubFolders(folder).ToArray<object>());
        _suggested = "";                                    // anderer Ordner, anderer Vorschlag
        _subFolder.Text = "";
        Suggest();
    }

    /// <summary>Unterordner zur Art der Datei vorschlagen; was der Anwender selbst eingetragen hat, bleibt stehen.</summary>
    private void Suggest()
    {
        if (OrderFolder is null || Extension().Length == 0) return;
        if (_suggested.Length > 0 && _subFolder.Text.Trim() != _suggested) return;
        _suggested = CadTemplates.SuggestSubFolder(OrderFolder, Extension(), flatIfMissing: AtWork);
        _subFolder.Text = _suggested;
    }

    private bool Check()
    {
        if (Project is null || OrderFolder is null)
        {
            MessageBox.Show(this, _target.Text, "PDM W+E", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        if (_fromTemplate.Checked && Chosen() is null)
        {
            MessageBox.Show(this, "Bitte eine Vorlage wählen.", "PDM W+E", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        return true;
    }

    /// <param name="activeName">Dateiname-Vorschlag des aktiven, noch nicht gespeicherten Dokuments; null = es gibt keins.</param>
    /// <returns>null = abgebrochen.</returns>
    /// <param name="workingFolder">Auftragsordner, in dem gerade gearbeitet wird (0.66.0); null = nur der des Projekts.</param>
    public static NewFileChoice? Ask(IWin32Window? owner, IReadOnlyList<ProjectInfo> projects, ProjectInfo? preselect, string? activeName,
        string? activeExtension, string? workingFolder)
    {
        using var form = new TemplateForm(projects, preselect, activeName, activeExtension, workingFolder)
        {
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
        };
        if (form.ShowDialog(owner) != DialogResult.OK || form.OrderFolder is null || form.Project is not { } project) return null;
        return new NewFileChoice(project, form.OrderFolder, form._subFolder.Text.Trim().Replace('\\', '/').Trim('/'),
            form.Chosen(), form._benennung.Text.Trim(), form._open.Checked);
    }
}
