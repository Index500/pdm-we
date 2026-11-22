using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Inventor;

/// <summary>
/// Kopieren mit neuer Nummer im Add-in (wie im Explorer): Ziel-Projekt, Zeichnungen mitkopieren, Tabelle mit
/// „Kopieren“, neuem Ordner und neuem Namen. Vorschlag (0.71.0): im selben Auftrag nur die Wurzel - die unveraenderten
/// Teile darunter werden weiterverwendet und behalten ihre Nummer; in einem anderen Auftrag alles aus dem Auftragsordner
/// des Originals. Umschalten mit den beiden Schaltflaechen über der Tabelle.
/// </summary>
internal sealed class CopyForm : Form
{
    private readonly CopyPlan _plan;
    private readonly string _sourceOrder;
    private readonly ComboBox _project = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly CheckBox _drawings = new() { Text = "Zeichnungen mitkopieren", Checked = true, AutoSize = true, Margin = new Padding(16, 6, 0, 0) };
    private readonly CheckBox _open = new() { Text = "Kopie danach öffnen", Checked = true, AutoSize = true, Margin = new Padding(16, 6, 0, 0) };
    private readonly Label _target = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(940, 0) };
    private readonly Button _reuseButton = new() { Text = "Nur die Baugruppe neu", AutoSize = true, Margin = new Padding(0, 0, 6, 0) };
    private readonly Button _allNewButton = new() { Text = "Alles neu nummerieren", AutoSize = true, Margin = new Padding(0, 0, 6, 0) };
    private readonly Label _preselect = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(560, 0), Margin = new Padding(4, 7, 0, 0) };
    private readonly DataGridView _grid = new()
    {
        Width = 940,
        Height = 330,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BackgroundColor = Color.White,
        SelectionMode = DataGridViewSelectionMode.CellSelect,
    };

    /// <summary>Unveraenderte Teile weiterverwenden, statt jedem eine neue Nummer zu geben (siehe <see cref="DocumentCopy.Preselect"/>).</summary>
    private bool _reuse;

    private CopyForm(CopyPlan plan, IReadOnlyList<ProjectInfo> projects, ProjectInfo? preselect)
    {
        _plan = plan;
        var root = plan.Files.First(f => f.IsRoot);
        _sourceOrder = root.FolderPath.Split('/', 2)[0];
        Text = "PDM W+E – Kopieren mit neuer Nummer";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = new Font("Segoe UI", 9.5f);
        Padding = new Padding(14);

        _grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Kopieren", FillWeight = 12 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Nummer", ReadOnly = true, FillWeight = 14 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Original", ReadOnly = true, FillWeight = 60 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Neuer Ordner", FillWeight = 50 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Neuer Name", FillWeight = 40 });
        foreach (var f in plan.Files) _grid.Rows.Add(false, f.Number, f.FolderPath + "/" + f.FileName, "", "");
        _grid.Rows[plan.Files.ToList().IndexOf(root)].Cells[0].ReadOnly = true;

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var head = new Label { AutoSize = true, Font = new Font("Segoe UI", 10f, FontStyle.Bold), Text = $"{root.Number}  {root.FolderPath}/{root.FileName}" };
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 10, 0, 4) };
        row.Controls.AddRange([new Label { AutoSize = true, Text = "Ziel-Projekt", Margin = new Padding(0, 6, 8, 0) }, _project, _drawings, _open]);
        var choice = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 4) };
        choice.Controls.AddRange([new Label { AutoSize = true, Text = "Vorauswahl", Margin = new Padding(0, 7, 8, 0) }, _reuseButton, _allNewButton, _preselect]);
        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(940, 0),
            ForeColor = Color.DimGray,
            Text = "Kopiert wird der eingecheckte Stand aus dem PDM. Nicht angehakte Dateien bleiben die Originale – die Kopie verwendet sie mit und sie behalten ihre Nummer. " +
                   "Im selben Auftrag ist deshalb nur das kopierte Element vorgewählt (Variante); in einem anderen Auftrag alles aus dem Auftragsordner. " +
                   "Bauteilnummer folgt dem neuen Namen, der Index der Kopien ist leer; Dateien mit EN- oder ZNG-Nummer bekommen beim Kopieren eine frische Nummer. Ordner und Namen lassen sich in der Tabelle ändern.",
        };
        var ok = new Button { Text = "Kopieren", AutoSize = true };
        var cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = false, Width = 940, Height = 36, Margin = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.AddRange([head, row, _target, choice, _grid, hint, buttons]);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;

        _project.DisplayMember = nameof(ProjectChoice.Text);
        var choices = projects.Where(p => p.Status == ProjectStatus.Open).OrderByDescending(p => p.Number).Select(p => new ProjectChoice(p)).ToList();
        _project.Items.AddRange(choices.ToArray<object>());
        _project.SelectedIndexChanged += (_, _) => Suggest();
        _drawings.CheckedChanged += (_, _) => Apply(drawingsOnly: true);
        _reuseButton.Click += (_, _) => { _reuse = true; Apply(); };
        _allNewButton.Click += (_, _) => { _reuse = false; Apply(); };
        ok.Click += (_, _) => { if (Validate(out _)) DialogResult = DialogResult.OK; };
        _project.SelectedItem = choices.FirstOrDefault(c => c.Project.Id == preselect?.Id) ?? choices.FirstOrDefault();
    }

    private sealed record ProjectChoice(ProjectInfo Project)
    {
        public string Text => $"{Project.Number}  {Project.Name}" + (Project.Customer is { } c ? $" ({c})" : "");
    }

    public string? OrderFolder { get; private set; }

    private void Suggest()
    {
        if (_project.SelectedItem is not ProjectChoice { Project: var project }) return;
        OrderFolder = LocalWorkspace.FindOrderFolder(project.Number);
        var targetOrder = OrderFolder is null ? null : Path.GetFileName(OrderFolder);
        _target.Text = OrderFolder is null
            ? $"Den Auftragsordner zu {project.Number} gibt es auf diesem Rechner nicht – bitte zuerst anlegen."
            : "Ziel: " + OrderFolder;
        _target.ForeColor = OrderFolder is null ? Color.Firebrick : Color.DimGray;
        var sourceNumber = DocumentCopy.ProjectNumberOf(_sourceOrder);
        for (var i = 0; i < _plan.Files.Count; i++)
        {
            var f = _plan.Files[i];
            _grid.Rows[i].Cells[3].Value = targetOrder is null ? "" : DocumentCopy.SuggestFolder(f.FolderPath, targetOrder);
            _grid.Rows[i].Cells[4].Value = DocumentCopy.SuggestName(f.FileName, sourceNumber, project.Number);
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
        var pre = DocumentCopy.Preselect(_plan, _sourceOrder, _reuse, _drawings.Checked);
        for (var i = 0; i < _plan.Files.Count; i++)
        {
            if (drawingsOnly && !_plan.Files[i].IsDrawing) continue;
            _grid.Rows[i].Cells[0].Value = pre.Contains(_plan.Files[i].DocumentId);
        }
        _preselect.Text = _reuse
            ? $"Vorschlag: {pre.Count} von {_plan.Files.Count} Datei(en) neu – die übrigen bleiben die Originale."
            : $"Vorschlag: {pre.Count} von {_plan.Files.Count} Datei(en) kopieren und neu nummerieren.";
    }

    private bool Validate(out IReadOnlyList<CopyItem> items)
    {
        _grid.EndEdit();
        items = Items();
        if (OrderFolder is null)
        {
            MessageBox.Show(this, _target.Text, "PDM W+E", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        var order = Path.GetFileName(OrderFolder);
        var wrong = items.Where(i => i.FileName.Length == 0 || !i.FolderPath.Split('/', 2)[0].Equals(order, StringComparison.OrdinalIgnoreCase)).ToList();
        if (wrong.Count == 0) return true;
        MessageBox.Show(this, $"Jede Kopie braucht einen Namen und einen Ordner im Auftragsordner „{order}“:\n\n" + string.Join("\n", wrong.Select(w => w.Source.FileName)),
            "PDM W+E", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return false;
    }

    private IReadOnlyList<CopyItem> Items()
    {
        var items = new List<CopyItem>();
        for (var i = 0; i < _plan.Files.Count; i++)
        {
            var cells = _grid.Rows[i].Cells;
            if (cells[0].Value is not true) continue;
            items.Add(new CopyItem(_plan.Files[i], ((cells[3].Value as string) ?? "").Trim().Replace('\\', '/').Trim('/'), ((cells[4].Value as string) ?? "").Trim()));
        }
        return items;
    }

    /// <returns>null = abgebrochen.</returns>
    public static (IReadOnlyList<CopyItem> Items, string OrderFolder, bool Open)? Ask(IWin32Window? owner, CopyPlan plan, IReadOnlyList<ProjectInfo> projects, ProjectInfo? preselect)
    {
        using var form = new CopyForm(plan, projects, preselect) { StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent };
        if (form.ShowDialog(owner) != DialogResult.OK || form.OrderFolder is null) return null;
        return (form.Items(), form.OrderFolder, form._open.Checked);
    }
}
