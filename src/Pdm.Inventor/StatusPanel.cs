using System.Drawing;
using System.Net.Http;
using System.Windows.Forms;
using Pdm.Client;

namespace Pdm.Inventor;

/// <summary>
/// Statusfenster „PDM W+E“ (andockbar rechts in Inventor): Stand des aktiven Dokuments im PDM und Einchecken.
/// Lebt auf dem Inventor-Thread; Serverabfragen laufen im Hintergrund und kommen per BeginInvoke zurueck.
/// </summary>
internal sealed class StatusPanel : UserControl
{
    private static readonly Color Ok = Color.FromArgb(0x2D, 0x6A, 0x4F);
    private static readonly Color Warn = Color.FromArgb(0xB5, 0x6A, 0x00);
    private static readonly Color Bad = Color.FromArgb(0xB0, 0x2A, 0x2A);
    private static readonly Color Muted = Color.FromArgb(0x6B, 0x6B, 0x6B);

    private readonly PdmInventorAddin _addin;
    private readonly Label _file = new() { AutoSize = true, Font = new Font("Segoe UI", 10f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _state = new() { AutoSize = true, Font = new Font("Segoe UI", 9.5f) };
    private readonly Label _project = new() { AutoSize = true, Font = new Font("Segoe UI", 9f), ForeColor = Muted };
    private readonly Label _hint = new() { AutoSize = true, Font = new Font("Segoe UI", 9.5f), Margin = new Padding(0, 6, 0, 8) };
    private readonly Button _checkIn = new() { Text = "Speichern und einchecken", AutoSize = true, Padding = new Padding(6, 2, 6, 2) };
    private readonly Button _lock = new() { Text = "Auschecken", AutoSize = true, Padding = new Padding(6, 2, 6, 2), Enabled = false };
    private readonly Button _fields = new() { Text = "Felder übernehmen", AutoSize = true, Padding = new Padding(6, 2, 6, 2), Enabled = false };
    private readonly Button _submit = new() { Text = "Zur Prüfung …", AutoSize = true, Padding = new Padding(6, 2, 6, 2), Enabled = false };
    private readonly Button _refresh = new() { Text = "Aktualisieren", AutoSize = true, Padding = new Padding(6, 2, 6, 2) };
    private readonly Label _fieldsHint = new() { AutoSize = true, Font = new Font("Segoe UI", 9f), ForeColor = Warn, Margin = new Padding(0, 0, 0, 6) };
    private bool _lockedByMe;
    private readonly Label _server = new() { AutoSize = true, Font = new Font("Segoe UI", 8f), ForeColor = Muted, Margin = new Padding(0, 10, 0, 0) };
    private int _generation;

    public StatusPanel(PdmInventorAddin addin)
    {
        _addin = addin;
        BackColor = Color.White;
        Padding = new Padding(10);
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
        };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = new Padding(0) };
        buttons.Controls.AddRange([_checkIn, _lock, _fields, _submit, _refresh]);
        flow.Controls.AddRange([_file, _state, _project, _hint, _fieldsHint, buttons, _server]);
        Controls.Add(flow);
        flow.SizeChanged += (_, _) =>
        {
            var width = Math.Max(120, flow.ClientSize.Width - 8);
            foreach (var label in new[] { _file, _state, _project, _hint, _fieldsHint, _server }) label.MaximumSize = new Size(width, 0);
        };
        _checkIn.Click += (_, _) => _addin.CheckInActive();
        _lock.Click += (_, _) => { if (_lockedByMe) _addin.UnlockActive(); else _addin.LockActive(); };
        _fields.Click += (_, _) => _addin.ApplyFieldsActive();
        _submit.Click += (_, _) => _addin.SubmitActive();
        _refresh.Click += (_, _) => RequestRefresh();
        _server.Text = "Server " + AddinSettings.ServerUri();
    }

    /// <summary>Angezeigter Text (fuer die Automatisierung).</summary>
    internal string Summary => string.Join(" | ", new[] { _file, _state, _project, _hint, _fieldsHint }.Select(l => l.Text.Replace('\n', ' ')).Where(t => t.Length > 0));

    /// <summary>Stand neu ermitteln (Inventor-Thread: Dokument lesen; Server im Hintergrund).</summary>
    public void RequestRefresh()
    {
        if (IsDisposed || _addin.Session is not { } session) return;
        var generation = ++_generation;
        (string? Path, bool Dirty) active;
        try { active = session.ReadActive(); }
        catch (Exception ex) { AddinLog.Error("Aktives Dokument", ex); return; }

        _file.Text = active.Path is { Length: > 0 } p ? System.IO.Path.GetFileName(p) : "PDM W+E";
        _state.Text = "Frage das PDM …";
        _state.ForeColor = Muted;
        _project.Text = "";
        _hint.Text = "";
        _fieldsHint.Text = "";
        _checkIn.Enabled = active.Path is { Length: > 0 };
        _lock.Enabled = _fields.Enabled = _submit.Enabled = false;

        _ = Task.Run(async () =>
        {
            DocumentStatus? status = null;
            string? error = null;
            try { status = await session.StatusAsync(active.Path, active.Dirty).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException or PdmClientException or TaskCanceledException)
            {
                error = ex is PdmClientException pce ? pce.Problem.Message : "Server nicht erreichbar: " + ex.Message;
            }
            catch (Exception ex)
            {
                AddinLog.Error("Status", ex);
                error = ex.Message;
            }
            try
            {
                if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { if (generation == _generation) Show(status, error); });
            }
            catch (InvalidOperationException) { }
        });
    }

    private void Show(DocumentStatus? status, string? error)
    {
        if (error is not null || status is null)
        {
            _state.Text = error ?? "Unbekannter Fehler.";
            _state.ForeColor = Bad;
            return;
        }
        if (status.Problem is not null)
        {
            _state.Text = status.Problem;
            _state.ForeColor = status.Path is null ? Muted : Warn;
            _checkIn.Enabled = false;
            return;
        }

        _project.Text = "Projektordner " + status.Location!.OrderFolder + " · " + status.Location.FolderPath;
        if (status.Entry is not { } e)
        {
            _state.Text = "Noch nicht im PDM";
            _state.ForeColor = Muted;
            _hint.Text = "„Speichern und einchecken“ legt die Datei mit allen Teilen im PDM an.";
            _hint.ForeColor = Muted;
            return;
        }

        _state.Text = $"{e.Number} · {AddinSession.StateText(e.State)} · Version {e.Version}" +
                      (status.LockedByMe ? "\nVon dir ausgecheckt" : e.LockedBy is { } by ? $"\nAusgecheckt von {by}" : "");
        _state.ForeColor = Color.Black;

        // Knoepfe nach Stand: nur „In Arbeit“ ist bearbeitbar; Sperre aufheben nur die eigene
        var inWork = e.State == Pdm.Contracts.LifecycleState.InWork;
        var lockedByOther = e.LockedBy is not null && !status.LockedByMe;
        _lockedByMe = status.LockedByMe;
        _lock.Text = status.LockedByMe ? "Sperre aufheben" : "Auschecken";
        _lock.Enabled = status.LockedByMe || (inWork && e.LockedBy is null);
        _fields.Enabled = inWork && !lockedByOther;
        _submit.Enabled = inWork && !lockedByOther;
        if (status.FieldsToTransfer > 0 && inWork)
        {
            _fieldsHint.Text = $"{status.FieldsToTransfer} PDM-Feld(er) fehlen im eingecheckten Stand – „Felder übernehmen“, dann einchecken.";
        }

        if (!inWork)
        {
            _hint.Text = e.State == Pdm.Contracts.LifecycleState.Released
                ? "Freigegeben – zum Ändern im PDM-Explorer „Neuer Index“."
                : $"{AddinSession.StateText(e.State)} – schreibgeschützt.";
            _hint.ForeColor = Muted;
        }
        else if (lockedByOther)
        {
            _hint.Text = $"Von {e.LockedBy} ausgecheckt – deine Änderungen lassen sich nicht einchecken.";
            _hint.ForeColor = Bad;
        }
        else if (status.Dirty)
        {
            _hint.Text = "Ungespeicherte Änderungen in Inventor.";
            _hint.ForeColor = Warn;
        }
        else if (status.FileIsLatest == false)
        {
            _hint.Text = "Datei ist lokal geändert – noch nicht eingecheckt.";
            _hint.ForeColor = Warn;
        }
        else
        {
            _hint.Text = "Datei entspricht der neuesten Version im PDM.";
            _hint.ForeColor = Ok;
        }
    }
}
