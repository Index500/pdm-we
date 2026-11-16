using System.Drawing;
using System.Windows.Forms;

namespace Pdm.Inventor;

/// <summary>Rueckfrage „Zur Prüfung“ mit dem Aenderungstext fuer die Indextabelle (wie im HiCAD-Plugin).</summary>
internal static class SubmitDialog
{
    /// <returns>null = abgebrochen, "" = ohne Text (beim ersten Index setzt das PDM „Erstausgabe“).</returns>
    public static string? Ask(IWin32Window? owner)
    {
        using var form = new Form
        {
            Text = "PDM W+E – Zur Prüfung",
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
        var question = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(440, 0),
            Text = "Das aktive Dokument zur Prüfung geben?\n\nDer kommende Index und die PDM-Felder werden in die iProperties geschrieben, " +
                   "das Dokument wird gespeichert und eingecheckt. Danach ist es bis zur Freigabe oder Zurückweisung schreibgeschützt.",
        };
        var label = new Label { AutoSize = true, Text = "Änderung (für die Indextabelle im Plankopf):", Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Margin = new Padding(0, 12, 0, 2) };
        var box = new TextBox { Width = 440, MaxLength = 120 };
        var hint = new Label { AutoSize = true, MaximumSize = new Size(440, 0), ForeColor = Color.DimGray, Text = "Leer lassen beim ersten Index – dann steht „Erstausgabe“ in der Tabelle." };
        var ok = new Button { Text = "Zur Prüfung", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = false, Width = 440, Height = 36, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.AddRange([question, label, box, hint, buttons]);
        form.Controls.Add(layout);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        return form.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
    }
}
