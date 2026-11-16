using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ISD.Plugin;
using Pdm.Client;
using Pdm.Contracts;
using Pdm.Derivatives;

namespace Pdm.HiCad;

/// <summary>
/// Andockbares PDM-Fenster in HiCAD (E7): Stand der offenen Szene im PDM, Felder PDM gegen Szene, Knoepfe
/// "Felder übernehmen", "Speichern und einchecken", "Zur Prüfung". Aufbau im Code (keine XAML-Ressourcen in HiCAD),
/// Farben wie im Explorer (B-warm).
/// </summary>
internal sealed class PdmPanel : UserControl
{
    private static readonly Brush Bg = Hex("#FAF8F4"), Card = Hex("#FFFFFF"), Border = Hex("#EAE6DD"), Fg = Hex("#1C1917"),
        Muted = Hex("#57534E"), Subtle = Hex("#8A847B"), Primary = Hex("#0F4C81"), PrimarySoft = Hex("#E8F0F8"),
        Success = Hex("#2D6A4F"), SuccessSoft = Hex("#DEF0E4"), Accent = Hex("#B45309"), AccentSoft = Hex("#FDEEDC"), Danger = Hex("#B91C1C");

    private readonly PdmHiCadPlugin _plugin;
    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Fg, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _subtitle = new() { FontSize = 11, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Border _pill = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _pillText = new() { FontSize = 11, FontWeight = FontWeights.SemiBold };
    private readonly StackPanel _fields = new();
    private readonly TextBlock _status = new() { FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private readonly Button _refresh, _apply, _checkIn, _submit, _derive, _previews;
    private readonly TextBlock _jobsText = new() { FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private int _waitingJobs;
    private SceneStatus? _current;
    private bool _busy;
    private AutoDerivePolicy? _auto;
    private DispatcherTimer? _autoTimer;
    private bool _autoOffline;

    public PdmPanel(PdmHiCadPlugin plugin)
    {
        _plugin = plugin;
        Background = Bg;
        FontFamily = new FontFamily("Segoe UI");
        _pill.Child = _pillText;

        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = "PDM W+E", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Primary });
        header.Children.Add(_title);
        header.Children.Add(_subtitle);
        header.Children.Add(_pill);

        _refresh = MakeButton("Aktualisieren", false, () => _ = RunAsync("Lade ...", async () => { await RefreshCoreAsync(); _status.Text = ""; }));
        _apply = MakeButton("Felder übernehmen", false, () => _ = RunAsync("Übernehme Felder ...", ApplyAsync));
        _checkIn = MakeButton("Speichern und einchecken", true, () => _ = RunAsync("Checke ein ...", CheckInAsync));
        _submit = MakeButton("Zur Prüfung …", false, () => _ = RunAsync("Zur Prüfung ...", SubmitAsync));
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 4) };
        foreach (var b in new[] { _checkIn, _apply, _submit, _refresh }) buttons.Children.Add(b);

        var fieldsCard = new Border
        {
            Background = Card, BorderBrush = Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 8, 0, 8),
            Child = new StackPanel { Children = { new TextBlock { Text = "Felder im Schriftkopf", FontWeight = FontWeights.SemiBold, Foreground = Fg, Margin = new Thickness(0, 0, 0, 6) }, _fields } },
        };

        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(new Border
        {
            Background = Card, BorderBrush = Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 12), Child = header,
        });
        // Ableitungen (E7): HiCAD-Auftraege werden hier, in der laufenden Sitzung, erzeugt
        _derive = MakeButton("Ableitungen erzeugen", false, () => _ = RunAsync("Erzeuge Ableitungen ...", DeriveAsync));
        _previews = MakeButton("Vorschau nachholen …", false, () => _ = RunAsync("Vorschau nachholen ...", RequestPreviewsAsync));
        var deriveCard = new Border
        {
            Background = Card, BorderBrush = Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Ableitungen (PDF, DWG, STEP)", FontWeight = FontWeights.SemiBold, Foreground = Fg, Margin = new Thickness(0, 0, 0, 4) },
                    _jobsText,
                    new WrapPanel { Children = { _derive, _previews } },
                },
            },
        };
        _derive.Margin = new Thickness(0, 6, 6, 0);
        _previews.Margin = new Thickness(0, 6, 0, 0);
        _previews.ToolTip = "Für HiCAD-Szenen, die ohne Vorschaubild eingecheckt wurden (vor Version 0.26.0), das Bild nachträglich erzeugen. Es entsteht keine neue Version.";

        root.Children.Add(buttons);
        root.Children.Add(fieldsCard);
        root.Children.Add(deriveCard);
        root.Children.Add(_status);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };

        try
        {
            PluginPane.SetInitialWidth(this, 380);
            PluginPane.SetInitialHeight(this, 560);
        }
        catch (Exception ex) { PluginLog.Error("Fenstergröße", ex); }
        Show(null);
        try { StartAutoDerive(); } catch (Exception ex) { PluginLog.Error("Automatik starten", ex); }
    }

    /// <summary>Von aussen (Szenenwechsel, Speichern): neu laden, wenn gerade nichts laeuft.</summary>
    public void RequestRefresh()
    {
        if (!_busy) _ = RunAsync(null, RefreshCoreAsync);
    }

    private async Task RefreshCoreAsync()
    {
        var session = _plugin.Session;
        _current = session is null ? null : await session.RefreshAsync();
        if (_plugin.Jobs is { } jobs)
        {
            try { _waitingJobs = await jobs.CountWaitingAsync(); }
            catch (Exception ex) { PluginLog.Error("Aufträge zählen", ex); _waitingJobs = 0; }
        }
        _jobsText.Text = _waitingJobs switch
        {
            0 => "Keine HiCAD-Aufträge offen. Ableitungen entstehen bei der Freigabe oder über „Ableitungen“ im Explorer.",
            1 => "1 Auftrag wartet auf HiCAD.",
            var n => $"{n} Aufträge warten auf HiCAD.",
        } + (_auto is { Enabled: true } a
            ? $" Automatisch nach {Minutes(a.IdleThreshold)} ohne Eingabe."
            : " Nur auf Knopfdruck.");
        Show(_current);
    }

    /// <summary>
    /// Vorschau nachholen (Version 0.48.0): Auftraege fuer alle HiCAD-Szenen ohne Vorschaubild anlegen und gleich abarbeiten.
    /// Jede Szene wird wie bei Ableitungen aus dem Tresor in einem eigenen Slot geladen; die Szenen des Anwenders bleiben unberuehrt.
    /// </summary>
    private async Task RequestPreviewsAsync()
    {
        var jobs = _plugin.Jobs ?? throw new InvalidOperationException("Keine Verbindung zum PDM.");
        var client = _plugin.Client ?? throw new InvalidOperationException("Keine Verbindung zum PDM.");
        var answer = MessageBox.Show(
            "Für alle HiCAD-Szenen im PDM, denen ein Vorschaubild fehlt (bei mehreren Blättern auch ein Bild je Blatt), werden die Bilder jetzt erzeugt.\n\n" +
            "HiCAD lädt dazu jede Szene kurz aus dem PDM in einen eigenen Bereich, macht ein Bild der gespeicherten Ansicht und jedes Blatts und schließt sie wieder. " +
            "Ihre offenen Szenen und die Dateien im Auftragsordner bleiben unverändert, es entsteht keine neue Version.\n\nJetzt starten?",
            "Vorschau nachholen", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) { _status.Text = "Abgebrochen."; return; }
        var requested = await client.RequestMissingPreviewsAsync();
        if (requested.Count == 0)
        {
            _status.Text = "Alle HiCAD-Szenen haben schon ihre Vorschau- und Blattbilder.";
            return;
        }
        _status.Text = requested.Count == 1 ? "Bilder für 1 Szene angefordert, erzeuge ..." : $"Bilder für {requested.Count} Szenen angefordert, erzeuge ...";
        await DeriveAsync();
    }

    private async Task DeriveAsync()
    {
        var jobs = _plugin.Jobs ?? throw new InvalidOperationException("Keine Verbindung zum PDM.");
        var lines = await jobs.RunAllAsync(m => _status.Text = m);
        await RefreshCoreAsync();
        _status.Text = lines.Count == 0 ? "Keine Aufträge für HiCAD." : string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Ableitungen ohne Klick (E7c): alle 15 s (nur wenn die Oberflaeche nichts zu tun hat) pruefen, ob der Anwender lange genug
    /// nichts eingegeben hat; dann wartende Auftraege abarbeiten, bis er wieder etwas tut.
    /// </summary>
    private void StartAutoDerive()
    {
        var idle = ClientSettings.AutoDeriveIdle();
        _auto = new AutoDerivePolicy(idle);
        PluginLog.Info(_auto.Enabled ? $"Ableitungen automatisch nach {Minutes(idle)} ohne Eingabe." : "Ableitungen nur auf Knopfdruck (HiCadAutoDeriveMinutes = 0).");
        if (!_auto.Enabled) return;
        _autoTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, Dispatcher) { Interval = TimeSpan.FromSeconds(15) };
        _autoTimer.Tick += (_, _) => AutoTick();
        _autoTimer.Start();
    }

    private void AutoTick()
    {
        try
        {
            if (_plugin.Jobs is null || _auto is null) return;
            if (!_auto.ShouldPoll(UserIdle.Idle(), _busy, UserIdle.HostBlocked(), DateTime.UtcNow)) return;
            _ = RunAsync(null, AutoDeriveAsync);
        }
        catch (Exception ex) { PluginLog.Error("Automatik", ex); }
    }

    private async Task AutoDeriveAsync()
    {
        var jobs = _plugin.Jobs!;
        try
        {
            _waitingJobs = await jobs.CountWaitingAsync();
            _autoOffline = false;
        }
        catch (Exception ex)
        {
            // Server nicht erreichbar: still weiter versuchen, nur einmal protokollieren
            if (!_autoOffline) PluginLog.Error("Automatik: Aufträge zählen", ex);
            _autoOffline = true;
            return;
        }
        if (_waitingJobs == 0) return;
        PluginLog.Info($"Automatik: {_waitingJobs} Auftrag/Aufträge, Leerlauf {UserIdle.Idle():hh\\:mm\\:ss}.");
        var started = DateTime.UtcNow;
        var lines = await jobs.RunAllAsync(m => _status.Text = "Automatisch: " + m,
            () => AutoDerivePolicy.ShouldContinue(UserIdle.Idle(), DateTime.UtcNow - started));
        await RefreshCoreAsync();
        if (lines.Count == 0) return;
        var stopped = _waitingJobs > 0 ? $"{Environment.NewLine}Unterbrochen (Eingabe) – der Rest folgt bei der nächsten Pause." : "";
        _status.Text = $"Automatisch erzeugt ({DateTime.Now:HH:mm}):{Environment.NewLine}{string.Join(Environment.NewLine, lines)}{stopped}";
        PluginLog.Info($"Automatik: {lines.Count} erledigt, {_waitingJobs} offen.");
    }

    private static string Minutes(TimeSpan t) => t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0.#} min" : $"{t.TotalSeconds:0} s";

    private async Task ApplyAsync()
    {
        var session = Require();
        var (changed, sheets) = await session.ApplyFieldsAsync(_current!, forSubmit: false);
        await RefreshCoreAsync();
        _status.Text = changed == 0
            ? $"Szene war schon aktuell; Schriftkopf auf {sheets} Blatt/Blättern neu ausgefüllt."
            : $"{changed} Wert(e) übernommen, Schriftkopf auf {sheets} Blatt/Blättern ausgefüllt. Speichern und einchecken nicht vergessen.";
    }

    private async Task CheckInAsync()
    {
        var session = Require(allowNew: true);
        var result = await session.CheckInAsync(_current!);
        await RefreshCoreAsync();
        var f = result.Result.Files[0];
        _status.Text = f.Created ? $"Neu im PDM: {f.DocumentNumber}, Version {f.Version}."
            : f.NewVersion ? $"Eingecheckt: {f.DocumentNumber}, neue Version {f.Version}." : $"{f.DocumentNumber}: unverändert (Version {f.Version}).";
    }

    private async Task SubmitAsync()
    {
        var session = Require();
        var question = $"{_current!.Entry!.Number} zur Prüfung geben?\n\nDer kommende Index und die PDM-Felder werden in die Szene und die Schriftköpfe geschrieben, " +
                       "die Szene wird gespeichert und eingecheckt. Danach ist sie bis zur Freigabe oder Zurückweisung schreibgeschützt.";
        if (AskChangeNote(question) is not { } note) return;
        var message = await session.SubmitAsync(_current, comment: null, changeNote: note.Length == 0 ? null : note);
        await RefreshCoreAsync();
        _status.Text = message;
    }

    /// <summary>
    /// Rueckfrage "Zur Pruefung" mit dem Aenderungstext fuer die Indextabelle. null = abgebrochen, "" = ohne Text
    /// (beim ersten Index setzt das PDM "Erstausgabe").
    /// </summary>
    private string? AskChangeNote(string question)
    {
        var box = new TextBox { Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(4, 3, 4, 3), MaxLength = 120 };
        var ok = new Button { Content = "Zur Prüfung", IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 4, 10, 4) };
        var cancel = new Button { Content = "Abbrechen", IsCancel = true, MinWidth = 90, Padding = new Thickness(10, 4, 10, 4) };
        var window = new Window
        {
            Title = "PDM W+E – Zur Prüfung", Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = false, Background = Bg, FontFamily = FontFamily,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, Foreground = Fg },
                    new TextBlock { Text = "Änderung (für die Indextabelle im Plankopf):", Margin = new Thickness(0, 12, 0, 0), Foreground = Fg, FontWeight = FontWeights.SemiBold },
                    box,
                    new TextBlock { Text = "Leer lassen beim ersten Index – dann steht „Erstausgabe“ in der Tabelle.", FontSize = 11, Foreground = Subtle, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { ok, cancel } },
                },
            },
        };
        try
        {
            if (_plugin.HostWindow is { } owner && owner != IntPtr.Zero) new System.Windows.Interop.WindowInteropHelper(window).Owner = owner;
        }
        catch (Exception ex) { PluginLog.Error("Dialog-Besitzer", ex); }
        ok.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => box.Focus();
        return window.ShowDialog() == true ? box.Text.Trim() : null;
    }

    private PdmSession Require(bool allowNew = false)
    {
        var session = _plugin.Session ?? throw new InvalidOperationException("Keine Verbindung zum PDM.");
        if (_current is null || _current.Problem is not null) throw new InvalidOperationException(_current?.Problem ?? "Bitte zuerst aktualisieren.");
        if (!allowNew && _current.Entry is null) throw new InvalidOperationException("Die Szene ist noch nicht im PDM. Bitte zuerst einchecken.");
        return session;
    }

    private async Task RunAsync(string? message, Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        SetEnabled(false);
        if (message is not null) _status.Text = message;
        try
        {
            await action();
        }
        catch (PdmClientException ex)
        {
            PluginLog.Error(message ?? "Aktualisieren", ex);
            _status.Text = "PDM: " + ex.Message;
        }
        catch (Exception ex)
        {
            PluginLog.Error(message ?? "Aktualisieren", ex);
            _status.Text = ex is InvalidOperationException ? ex.Message : "Fehler: " + ex.Message;
        }
        finally
        {
            _busy = false;
            SetEnabled(true);
        }
    }

    private void SetEnabled(bool enabled)
    {
        var s = _current;
        _refresh.IsEnabled = enabled;
        _checkIn.IsEnabled = enabled && s is { Problem: null } && (s.Entry is null || s.Entry.State == LifecycleState.InWork);
        _apply.IsEnabled = enabled && s is { Problem: null, Entry: not null, Plan.Allowed: true };
        _submit.IsEnabled = enabled && s is { Problem: null, Entry: { State: LifecycleState.InWork, LockedBy: null } };
        _derive.IsEnabled = enabled && _plugin.Jobs is not null && _waitingJobs > 0;
        _previews.IsEnabled = enabled && _plugin.Jobs is not null;
    }

    private void Show(SceneStatus? s)
    {
        _fields.Children.Clear();
        if (s is null)
        {
            // HiCAD meldet "bereit" erst, wenn eine Szene offen ist (Praxistest 16.11.2026); bis dahin wartet das Plugin nur
            var waiting = string.IsNullOrEmpty(PdmHiCadPlugin.ConnectionText);
            _title.Text = waiting ? "Wartet auf HiCAD" : "Nicht verbunden";
            _subtitle.Text = waiting
                ? "Das PDM-Fenster verbindet sich, sobald eine Szene offen ist (Öffnen oder Neu)."
                : PdmHiCadPlugin.ConnectionText;
            Pill("–", Muted, Bg);
        }
        else if (s.Problem is not null)
        {
            _title.Text = s.Path is null ? "Keine gespeicherte Szene" : System.IO.Path.GetFileName(s.Path);
            _subtitle.Text = s.Problem;
            Pill("außerhalb des PDM", Muted, Bg);
        }
        else if (s.Entry is null)
        {
            _title.Text = System.IO.Path.GetFileName(s.Path);
            _subtitle.Text = s.FolderPath;
            Pill("noch nicht im PDM", Accent, AccentSoft);
        }
        else
        {
            var e = s.Entry;
            _title.Text = $"{e.Number}  ·  {System.IO.Path.GetFileName(s.Path)}";
            _subtitle.Text = $"{s.FolderPath}  ·  Version {e.Version}" + (e.LockedBy is null ? "" : $"  ·  ausgecheckt von {e.LockedBy}");
            var local = s.FileIsLatest == false ? "lokal geändert" : "Datei aktuell";   // Scene.Modified ist schon nach dem Laden gesetzt
            var (fg, bg) = e.State switch
            {
                LifecycleState.Released => (Success, SuccessSoft),
                LifecycleState.InReview => (Accent, AccentSoft),
                _ => (Primary, PrimarySoft),
            };
            Pill(StateText(e.State) + "  ·  " + local, fg, bg);
            if (s.Plan is { Allowed: false }) _fields.Children.Add(Note(s.Plan.Reason ?? ""));
        }

        if (s is { Fields.Count: > 0 })
        {
            foreach (var f in s.Fields) _fields.Children.Add(FieldLine(f));
        }
        else if (s is { Entry: not null })
        {
            _fields.Children.Add(Note("Keine PDM-Werte für den Schriftkopf (z. B. Projekt fehlt oder Planinhalt leer)."));
        }
        else
        {
            _fields.Children.Add(Note("–"));
        }
        SetEnabled(!_busy);
    }

    private static UIElement FieldLine(FieldRow f)
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mark = new TextBlock { Text = f.Same ? "✓" : "≠", Foreground = f.Same ? Success : Danger, FontWeight = FontWeights.Bold };
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = f.Label, FontSize = 11, Foreground = Subtle });
        text.Children.Add(new TextBlock { Text = f.Pdm ?? "–", Foreground = Fg, TextWrapping = TextWrapping.Wrap });
        if (!f.Same) text.Children.Add(new TextBlock { Text = "in der Szene: " + (string.IsNullOrEmpty(f.InScene) ? "leer" : f.InScene), FontSize = 11, Foreground = Danger, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        grid.Children.Add(mark);
        grid.Children.Add(text);
        return grid;
    }

    private static TextBlock Note(string text) => new() { Text = text, FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap };

    private void Pill(string text, Brush fg, Brush bg)
    {
        _pillText.Text = text;
        _pillText.Foreground = fg;
        _pill.Background = bg;
    }

    private static string StateText(LifecycleState state) => state switch
    {
        LifecycleState.InWork => "In Arbeit",
        LifecycleState.InReview => "In Prüfung",
        LifecycleState.Released => "Freigegeben",
        _ => "Ungültig",
    };

    private static Button MakeButton(string text, bool primary, Action click)
    {
        var b = new Button
        {
            Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 5, 10, 5), Cursor = System.Windows.Input.Cursors.Hand,
            Background = primary ? Primary : Card, Foreground = primary ? Brushes.White : Fg, BorderBrush = primary ? Primary : Border,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static SolidColorBrush Hex(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
