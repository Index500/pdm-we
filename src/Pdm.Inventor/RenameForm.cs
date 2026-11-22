using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Pdm.Inventor;

/// <summary>
/// Umbenennen / Verschieben im Add-in: neuer Dateiname (Endung bleibt) und Ordner im selben Auftragsordner - oder im
/// Wiederholteil-Ordner (0.72.0), womit das Teil auftragsübergreifend weiterverwendet wird.
/// </summary>
internal static class RenameForm
{
    /// <returns>null = abgebrochen, sonst (Ordner, Dateiname).</returns>
    public static (string Folder, string FileName)? Ask(IWin32Window? owner, string number, string folderPath, string fileName, IReadOnlyList<string> knownFolders)
    {
        var extension = Path.GetExtension(fileName);
        var order = folderPath.Split('/', 2)[0];
        using var form = new Form
        {
            Text = "PDM W+E – Umbenennen / Verschieben",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Font = new Font("Segoe UI", 9.5f),
            Padding = new Padding(14),
        };
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var head = new Label { AutoSize = true, MaximumSize = new Size(480, 0), Text = $"{number}  {folderPath}/{fileName}", Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
        var nameLabel = new Label { AutoSize = true, Text = "Dateiname", Margin = new Padding(0, 12, 0, 2) };
        var nameRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        var name = new TextBox { Width = 420, Text = Path.GetFileNameWithoutExtension(fileName) };
        nameRow.Controls.AddRange([name, new Label { AutoSize = true, Text = extension, Margin = new Padding(4, 6, 0, 0) }]);
        var folderLabel = new Label { AutoSize = true, Text = "Ordner (im Auftragsordner oder „Wiederholteile“)", Margin = new Padding(0, 10, 0, 2) };
        bool Allowed(string first) => first.Equals(order, StringComparison.OrdinalIgnoreCase) || Pdm.Contracts.RepeatParts.IsFolder(first);
        var folder = new ComboBox { Width = 480, DropDownStyle = ComboBoxStyle.DropDown };
        folder.Items.AddRange(knownFolders.Append(folderPath).Append(Pdm.Contracts.RepeatParts.FolderName).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(f => Allowed(f.Split('/', 2)[0])).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray<object>());
        folder.Text = folderPath;
        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(480, 0),
            ForeColor = Color.DimGray,
            Margin = new Padding(0, 10, 0, 0),
            Text = "Nummer, Versionen, Felder und Beziehungen bleiben; der neue Name gilt ab einer neuen Version. Baugruppen und Zeichnungen, " +
                   "die die Datei verwenden, bekommen die Referenz nachgezogen und werden eingecheckt. Inventor schließt dafür alle Dokumente " +
                   "(sie müssen gespeichert sein) und öffnet sie danach wieder.",
        };
        var ok = new Button { Text = "Weiter …", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = false, Width = 480, Height = 36, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.AddRange([head, nameLabel, nameRow, folderLabel, folder, hint, buttons]);
        form.Controls.Add(layout);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        form.Shown += (_, _) => { name.Focus(); name.SelectAll(); };
        while (form.ShowDialog(owner) == DialogResult.OK)
        {
            var newFolder = folder.Text.Trim().Replace('\\', '/').Trim('/');
            if (name.Text.Trim().Length == 0) continue;
            if (!Allowed(newFolder.Split('/', 2)[0]))
            {
                MessageBox.Show(form, $"Der Ordner muss im Auftragsordner „{order}“ oder im Wiederholteil-Ordner "
                                      + $"„{Pdm.Contracts.RepeatParts.FolderName}“ liegen.", "PDM W+E", MessageBoxButtons.OK, MessageBoxIcon.Information);
                continue;
            }
            // Aus einem Auftragsteil wird ein Teil fuer alle Auftraege: Das ist eine Entscheidung, keine Ablage - deshalb nachfragen.
            if (!Pdm.Contracts.RepeatParts.IsFolder(order) && Pdm.Contracts.RepeatParts.Contains(newFolder)
                && MessageBox.Show(form, $"„{name.Text.Trim() + extension}“ wird ein Wiederholteil: Es gehört dann keinem Auftrag mehr "
                                         + "und alle Aufträge verwenden dieselbe Datei. Eine spätere Änderung wirkt überall.\n\nVerschieben?",
                        "PDM W+E – Wiederholteil", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            {
                continue;
            }
            return (newFolder, name.Text.Trim() + extension);
        }
        return null;
    }
}
