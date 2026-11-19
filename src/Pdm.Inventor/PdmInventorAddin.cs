using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Pdm.Client;
using Pdm.Client.Windows;
using Pdm.Contracts;
using Inv = Inventor;

namespace Pdm.Inventor;

/// <summary>
/// PDM-Add-in fuer Inventor 2025: Registerkarte „PDM W+E“ in Bauteil, Baugruppe und Zeichnung, dazu ein andockbares
/// Statusfenster. Einchecken direkt aus Inventor - wie „Speichern und einchecken“ im HiCAD-Plugin.
/// Inventor findet die Klasse ueber <see cref="ClassId"/> im Manifest PdmWE.Inventor.addin.
/// </summary>
[Guid(ClassId)]
[ComVisible(true)]
public sealed class PdmInventorAddin : Inv.ApplicationAddInServer
{
    public const string ClassId = "1224909a-0ad6-481d-aafa-34c370c4b084";

    private const string Client = "{" + ClassId + "}";

    private Inv.Application? _app;
    private Inv.ButtonDefinition? _newButton;
    private Inv.ButtonDefinition? _checkInButton;
    private Inv.ButtonDefinition? _statusButton;
    private Inv.ButtonDefinition? _explorerButton;
    private Inv.ButtonDefinition? _lockButton;
    private Inv.ButtonDefinition? _unlockButton;
    private Inv.ButtonDefinition? _fieldsButton;
    private Inv.ButtonDefinition? _submitButton;
    private Inv.ButtonDefinition? _renameButton;
    private Inv.ButtonDefinition? _copyButton;
    private Inv.ButtonDefinition? _deriveButton;
    private InventorThread? _thread;

    /// <summary>Pfade, deren Speichern der Anwender trotz Warnung gerade bestaetigt hat (eine Rueckfrage je Speichervorgang).</summary>
    private readonly Dictionary<string, DateTime> _saveConfirmed = new(StringComparer.OrdinalIgnoreCase);
    private Inv.ApplicationEvents? _events;
    private Inv.DockableWindow? _window;
    private StatusPanel? _panel;

    internal AddinSession? Session { get; private set; }

    internal InventorThread? Thread => _thread;

    /// <summary>Fuer Skripte und Probelaeufe: ApplicationAddIns.ItemById(...).Automation.CheckIn() ohne Meldungsfenster.</summary>
    public object? Automation => _automation ??= new AddinAutomation(this);

    private AddinAutomation? _automation;

    public void Activate(Inv.ApplicationAddInSite addInSiteObject, bool firstTime)
    {
        try
        {
            _app = addInSiteObject.Application;
            AddinLog.Info("==== PDM-Add-in " + typeof(PdmInventorAddin).Assembly.GetName().Version + " geladen aus " + Path.GetDirectoryName(typeof(PdmInventorAddin).Assembly.Location) + ", Inventor " + _app.SoftwareVersion.DisplayVersion);
            var server = AddinSettings.ServerUri();
            Session = new AddinSession(_app, PdmClient.CreateWithWindowsLogin(server));
            _thread = new InventorThread(_app);

            var defs = _app.CommandManager.ControlDefinitions;
            _newButton = Button(defs, "Neu mit\nPDM-Nummer", "PdmWE.New", "",
                "Das aktive, noch nicht gespeicherte Dokument mit der nächsten PDM-Nummer im Auftragsordner speichern – oder eine neue Datei aus einer Vorlage anlegen.");
            _checkInButton = Button(defs, "Speichern und\neinchecken", "PdmWE.CheckIn", "",
                "Aktives Dokument speichern und ins PDM einchecken – mit allen Teilen und Unterbaugruppen, bei Zeichnungen mit Modell.");
            _statusButton = Button(defs, "Status", "PdmWE.Status", "", "Statusfenster „PDM W+E“ ein- oder ausblenden.");
            _explorerButton = Button(defs, "PDM Explorer", "PdmWE.Explorer", "", "PDM W+E Explorer öffnen.");
            _lockButton = Button(defs, "Auschecken", "PdmWE.Lock", "", "Aktives Dokument im PDM für dich sperren, damit niemand sonst eincheckt.");
            _unlockButton = Button(defs, "Sperre\naufheben", "PdmWE.Unlock", "", "Deine Sperre des aktiven Dokuments aufheben.");
            _fieldsButton = Button(defs, "Felder\nübernehmen", "PdmWE.Fields", "",
                "PDM-Felder (Projekt, Kunde, Benennung, Index …) in die iProperties des aktiven Dokuments schreiben.");
            _submitButton = Button(defs, "Zur Prüfung …", "PdmWE.Submit", "",
                "Kommenden Index und PDM-Felder in die iProperties, speichern, einchecken und zur Prüfung geben.");
            _renameButton = Button(defs, "Umbenennen …", "PdmWE.Rename", "",
                "Aktives Dokument umbenennen oder in einen anderen Ordner des Auftrags verschieben – mit Historie; Baugruppen und Zeichnungen ziehen die Referenz nach.");
            _copyButton = Button(defs, "Kopieren …", "PdmWE.Copy", "",
                "Aktives Dokument mit Teilen und Zeichnungen unter neuen Namen kopieren (z. B. als Vorlage für einen neuen Auftrag) – die Kopien bekommen eigene Nummern.");
            _deriveButton = Button(defs, "Ableitungen", "PdmWE.Derive", "",
                "PDF, DWG, STEP bzw. DXF der neuesten eingecheckten Version anfordern. Der Worker erzeugt sie, das Statusfenster zeigt sie.");
            _newButton.OnExecute += _ => NewWithNumberActive();
            _renameButton.OnExecute += _ => RenameActive();
            _copyButton.OnExecute += _ => CopyActive();
            _deriveButton.OnExecute += _ => DeriveActive();
            _checkInButton.OnExecute += _ => CheckInActive();
            _lockButton.OnExecute += _ => LockActive();
            _unlockButton.OnExecute += _ => UnlockActive();
            _fieldsButton.OnExecute += _ => ApplyFieldsActive();
            _submitButton.OnExecute += _ => SubmitActive();
            _statusButton.OnExecute += _ => ToggleWindow();
            _explorerButton.OnExecute += _ => OpenExplorer();

            foreach (var ribbon in new[] { "Part", "Assembly", "Drawing", "ZeroDoc" }) AddToRibbon(ribbon);
            CreateWindow();

            _events = _app.ApplicationEvents;
            _events.OnActivateDocument += OnActivateDocument;
            _events.OnSaveDocument += OnSaveDocument;
            _events.OnCloseDocument += OnCloseDocument;
            _events.OnReady += OnReady;
            AddinLog.Info("Bereit, Server " + server);
        }
        catch (Exception ex)
        {
            AddinLog.Error("Start", ex);
        }
    }

    public void Deactivate()
    {
        try
        {
            if (_events is not null)
            {
                _events.OnActivateDocument -= OnActivateDocument;
                _events.OnSaveDocument -= OnSaveDocument;
                _events.OnCloseDocument -= OnCloseDocument;
                _events.OnReady -= OnReady;
            }
            _panel?.Dispose();
        }
        catch (Exception ex) { AddinLog.Error("Beenden", ex); }
        _events = null;
        _window = null;
        _app = null;
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    public void ExecuteCommand(int commandID) { }

    // ------------------------------------------------------------------ Befehle

    internal void CheckInActive() => Run("Einchecken", progress =>
    {
        var outcome = Session!.CheckIn(progress);
        var warnings = outcome.Warnings.Distinct().ToList();
        return outcome.Text + (warnings.Count > 0
            ? "\n\nHinweise:\n• " + string.Join("\n• ", warnings.Take(15)) + (warnings.Count > 15 ? $"\n… und {warnings.Count - 15} weitere" : "")
            : "");
    });

    /// <summary>
    /// Neu mit PDM-Nummer: Dialog mit Projekt, Vorlage und Unterordner; danach legt die Sitzung die Datei an (bzw.
    /// speichert das aktive, noch nicht gespeicherte Dokument) und checkt sie ein.
    /// </summary>
    internal void NewWithNumberActive()
    {
        if (Session is null) return;
        NewFileChoice? choice;
        try
        {
            var projects = Session.Projects();
            var unsaved = Session.UnsavedActive();
            choice = TemplateForm.Ask(Owner(), projects, Session.ActiveProject(projects), unsaved?.Name, unsaved?.Extension, Session.WorkingOrderFolder());
        }
        catch (Exception ex)
        {
            Fail("Neu mit PDM-Nummer", ex);
            return;
        }
        if (choice is not { } c) return;
        Run("Neu mit PDM-Nummer", progress => Session.NewWithNumber(c, progress));
    }

    internal void LockActive() => Run("Auschecken", _ => Session!.Lock(), quietSuccess: true);

    internal void UnlockActive() => Run("Sperre aufheben", _ => Session!.Unlock(), quietSuccess: true);

    internal void ApplyFieldsActive() => Run("Felder übernehmen", _ =>
    {
        var (changed, number) = Session!.ApplyFields();
        return changed == 0
            ? $"{number}: Die iProperties entsprechen schon den PDM-Feldern."
            : $"{number}: {changed} Feld(er) in die iProperties übernommen. Das Dokument ist geändert – zum Übernehmen ins PDM „Speichern und einchecken“.";
    });

    internal void SubmitActive()
    {
        if (Session is null) return;
        var note = SubmitDialog.Ask(Owner());
        if (note is null) return;
        Run("Zur Prüfung", progress => Session.Submit(note.Length == 0 ? null : note, progress));
    }

    // ------------------------------------------------------------------ Stufe 3: Ableitungen, Umbenennen, Kopieren

    internal void DeriveActive() => Run("Ableitungen", _ => Session!.RequestDerivatives());

    internal void OpenDerivative(DerivativeInfo derivative) => Run("Ableitung öffnen", _ =>
    {
        Session!.OpenDerivative(derivative);
        return derivative.FileName + " geöffnet.";
    }, quietSuccess: true);

    internal void RenameActive()
    {
        if (Session is null || _thread is null) return;
        RenamePlan plan;
        try
        {
            var (path, _) = Session.ReadActive();
            if (string.IsNullOrEmpty(path) || WorkspaceCheckIn.Locate(path) is not { } location)
            {
                throw new InvalidOperationException(string.IsNullOrEmpty(path) ? "Kein gespeichertes Dokument aktiv." : AddinSession.NotInOrderFolder);
            }
            var folders = Session.KnownFolders();
            var number = Status()?.Entry?.Number ?? "";
            if (RenameForm.Ask(Owner(), number, location.FolderPath, location.FileName, folders) is not { } target) return;
            (_, plan) = Session.RenamePreview(target.Folder, target.FileName);
            var text = $"{plan.Number}  {plan.OldFolderPath}/{plan.OldFileName}\n   →  {plan.FolderPath}/{plan.FileName}\n\n"
                       + (plan.Parents.Count == 0
                           ? "Keine Baugruppe/Zeichnung verwendet die Datei."
                           : "Referenz wird nachgezogen und neu eingecheckt in:\n" + string.Join("\n", plan.Parents.Select(p => $"   {p.Number}  {p.FolderPath}/{p.FileName}")))
                       + "\n\nInventor schließt dafür alle Dokumente und öffnet sie danach wieder.";
            if (MessageBox.Show(Owner(), text, "PDM W+E – Umbenennen / Verschieben", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        }
        catch (Exception ex)
        {
            Fail("Umbenennen", ex);
            return;
        }
        Run("Umbenennen", _ => Session.Rename(plan, _thread, _thread.Progress(Bar)));
    }

    internal void CopyActive()
    {
        if (Session is null || _thread is null) return;
        CopyPlan plan;
        (IReadOnlyList<CopyItem> Items, string OrderFolder, bool Open)? choice;
        try
        {
            plan = Session.CopyPlan();
            var projects = Session.Projects();
            var root = plan.Files.First(f => f.IsRoot);
            var current = projects.FirstOrDefault(p => root.FolderPath.StartsWith(p.Number, StringComparison.OrdinalIgnoreCase));
            choice = CopyForm.Ask(Owner(), plan, projects, current);
        }
        catch (Exception ex)
        {
            Fail("Kopieren", ex);
            return;
        }
        if (choice is not { } c) return;
        Run("Kopieren", _ => Session.Copy(plan, c.Items, Path.GetDirectoryName(c.OrderFolder)!, _thread, _thread.Progress(Bar), c.Open));
    }

    private DocumentStatus? Status()
    {
        if (Session is null) return null;
        var (path, dirty) = Session.ReadActive();
        try { return Task.Run(() => Session.StatusAsync(path, dirty)).GetAwaiter().GetResult(); }
        catch (Exception) { return null; }
    }

    private void Bar(string text)
    {
        try { _app!.StatusBarText = "PDM W+E: " + text; } catch (Exception) { }
    }

    private void Fail(string title, Exception ex)
    {
        var message = ErrorText(ex, title);
        if (ex is not (PdmClientException or InvalidOperationException)) AddinLog.Error(title, ex);
        else AddinLog.Info(title + " abgelehnt: " + message.Replace('\n', ' '));
        MessageBox.Show(Owner(), message, "PDM W+E – " + title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>
    /// Befehl ausfuehren: Sanduhr, Fortschritt in der Statusleiste, Ergebnis oder verstaendliche Fehlermeldung, danach Statusfenster
    /// neu. <paramref name="quietSuccess"/>: Erfolg nur in der Statusleiste (Auschecken braucht kein Meldungsfenster).
    /// </summary>
    private void Run(string title, Func<IProgress<string>, string> work, bool quietSuccess = false)
    {
        if (Session is null || _app is null) return;
        var cursor = Cursor.Current;
        var app = _app;
        void Bar(string text) { try { app.StatusBarText = "PDM W+E: " + text; } catch (COMException) { } }
        try
        {
            Cursor.Current = Cursors.WaitCursor;
            Bar(title + " …");
            var text = work(new SyncProgress(Bar));
            Bar(text.Split('\n')[0]);
            if (!quietSuccess) MessageBox.Show(Owner(), text, "PDM W+E – " + title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            var message = ErrorText(ex, title);
            if (ex is not (PdmClientException or InvalidOperationException)) AddinLog.Error(title, ex);
            else AddinLog.Info(title + " abgelehnt: " + message.Replace('\n', ' '));
            Bar(title + " nicht möglich.");
            MessageBox.Show(Owner(), message, "PDM W+E – " + title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            Cursor.Current = cursor;
            _panel?.RequestRefresh();
        }
    }

    internal static string ErrorText(Exception ex, string title) => ex switch
    {
        PdmClientException pce => pce.Problem.Message + (pce.Problem.Details is { Count: > 0 } d ? "\n\n• " + string.Join("\n• ", d.Take(15)) : ""),
        HttpRequestException or TimeoutException => "Der PDM-Server ist nicht erreichbar (" + AddinSettings.ServerUri() + ").\n\n" + ex.Message,
        InvalidOperationException => ex.Message,
        _ => title + " fehlgeschlagen: " + ex.Message,
    };

    internal void RefreshPanel() => _panel?.RequestRefresh();

    internal Inv.Document? ActiveDocument => _app?.ActiveDocument;

    internal string PanelText => (_window?.Visible == true ? "sichtbar: " : "ausgeblendet: ") + (_panel?.Summary ?? "");

    private void ToggleWindow()
    {
        if (_window is null) return;
        _window.Visible = !_window.Visible;
        WindowSetting.Save(_window.Visible);     // bleibt so, auch beim Wechsel von Bauteil zu Baugruppe und beim naechsten Start
        if (_window.Visible) _panel?.RequestRefresh();
    }

    private void OpenExplorer()
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), PdmPaths.ProductName, "Explorer", "PdmExplorer.exe");
        if (!File.Exists(exe))
        {
            MessageBox.Show(Owner(), "Der PDM W+E Explorer ist auf diesem Rechner nicht installiert.\n" + exe, "PDM W+E", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
    }

    // ------------------------------------------------------------------ Oberflaeche

    private static Inv.ButtonDefinition Button(Inv.ControlDefinitions defs, string text, string id, string glyph, string tip)
    {
        try
        {
            if (defs[id] is Inv.ButtonDefinition existing) return existing;
        }
        catch (Exception) { /* noch nicht vorhanden */ }
        return defs.AddButtonDefinition(text, id, Inv.CommandTypesEnum.kFileOperationsCmdType, Client, tip, tip,
            Icons.Create(glyph, 16), Icons.Create(glyph, 32), Inv.ButtonDisplayEnum.kAlwaysDisplayText);
    }

    private void AddToRibbon(string ribbonName)
    {
        try
        {
            var ribbon = _app!.UserInterfaceManager.Ribbons[ribbonName];
            var tabId = "PdmWE.Tab." + ribbonName;
            Inv.RibbonTab tab;
            try { tab = ribbon.RibbonTabs[tabId]; }
            catch (Exception) { tab = ribbon.RibbonTabs.Add("PDM W+E", tabId, Client, "", false, false); }
            var panelId = "PdmWE.Panel." + ribbonName;
            Inv.RibbonPanel panel;
            try { panel = tab.RibbonPanels[panelId]; }
            catch (Exception) { panel = tab.RibbonPanels.Add("PDM", panelId, Client, "", false); }
            // fehlende Schaltflaechen ergaenzen (Inventor kann die Gruppe einer frueheren Version noch kennen)
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (Inv.CommandControl c in panel.CommandControls)
            {
                try { present.Add(c.ControlDefinition.InternalName); } catch (Exception) { }
            }
            Inv.ButtonDefinition[] buttons = ribbonName == "ZeroDoc"
                ? [_newButton!, _statusButton!, _explorerButton!]
                : [_newButton!, _checkInButton!, _lockButton!, _unlockButton!, _fieldsButton!, _submitButton!, _renameButton!, _copyButton!, _deriveButton!, _statusButton!, _explorerButton!];
            foreach (var b in buttons.Where(b => !present.Contains(b.InternalName)))
            {
                var large = b == _newButton || b == _checkInButton || b == _submitButton;
                panel.CommandControls.AddButton(b, large, true, "", false);
            }
        }
        catch (Exception ex)
        {
            AddinLog.Error("Registerkarte " + ribbonName, ex);
        }
    }

    /// <summary>Statusfenster wie zuletzt ueber „Status“ gewaehlt (Standard: sichtbar).</summary>
    private void ShowWindowAsLastTime()
    {
        try
        {
            if (_window is null) return;
            var visible = WindowSetting.Load();
            if (_window.Visible != visible) _window.Visible = visible;
        }
        catch (Exception ex) { AddinLog.Error("Statusfenster einblenden", ex); }
    }

    private void OnReady(Inv.EventTimingEnum timing, Inv.NameValueMap context, out Inv.HandlingCodeEnum handling)
    {
        handling = Inv.HandlingCodeEnum.kEventNotHandled;
        ShowWindowAsLastTime();
        _panel?.RequestRefresh();
    }

    /// <summary>Ob das Statusfenster an ist (Schaltflaeche „Status“) (%LOCALAPPDATA%\PdmWE\Inventor\statusfenster.txt).</summary>
    private static class WindowSetting
    {
        private static string File => Path.Combine(AddinLog.Dir, "statusfenster.txt");

        public static bool Load()
        {
            try { return !System.IO.File.Exists(File) || System.IO.File.ReadAllText(File).Trim() != "aus"; }
            catch (Exception) { return true; }
        }

        public static void Save(bool visible)
        {
            try
            {
                Directory.CreateDirectory(AddinLog.Dir);
                System.IO.File.WriteAllText(File, visible ? "an" : "aus");
            }
            catch (Exception) { }
        }
    }

    private void CreateWindow()
    {
        try
        {
            const string id = "PdmWE.StatusWindow";
            try { _window = _app!.UserInterfaceManager.DockableWindows[id]; }
            catch (Exception) { _window = _app!.UserInterfaceManager.DockableWindows.Add(Client, id, "PDM W+E"); }
            _window.Clear();
            _panel = new StatusPanel(this);
            _panel.CreateControl();
            _window.AddChild(_panel.Handle);
            _window.ShowVisibilityCheckBox = true;
            _window.DockingState = Inv.DockingStateEnum.kDockRight;
            // Sichtbar erst bei OnReady: Inventor stellt sein Fensterlayout nach dem Laden der Add-ins wieder her
            // und wuerde ein jetzt eingeblendetes Fenster wieder verstecken.
            if (_app!.Ready) ShowWindowAsLastTime();
        }
        catch (Exception ex)
        {
            AddinLog.Error("Statusfenster", ex);
        }
    }

    private IWin32Window? Owner()
    {
        try { return new WindowHandle(new IntPtr(_app!.MainFrameHWND)); }
        catch (Exception) { return null; }
    }

    private sealed class WindowHandle(IntPtr handle) : IWin32Window
    {
        public IntPtr Handle { get; } = handle;
    }

    /// <summary>Fortschritt sofort auf dem aufrufenden Thread melden (Progress&lt;T&gt; wuerde in den Threadpool posten).</summary>
    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    // ------------------------------------------------------------------ Ereignisse

    /// <summary>
    /// Vor dem Speichern warnen, wenn die Arbeit nicht eingecheckt werden koennte (freigegeben, in Pruefung, von anderen
    /// ausgecheckt). Der Anwender entscheidet: „Nein“ bricht das Speichern ab. Eine Rueckfrage je Speichervorgang - Inventor
    /// meldet beim Speichern einer Baugruppe jede mitgespeicherte Datei einzeln.
    /// </summary>
    private void OnSaveDocument(Inv._Document doc, Inv.EventTimingEnum timing, Inv.NameValueMap context, out Inv.HandlingCodeEnum handling)
    {
        handling = Inv.HandlingCodeEnum.kEventNotHandled;
        if (timing == Inv.EventTimingEnum.kAfter)
        {
            _panel?.RequestRefresh();
            return;
        }
        if (timing != Inv.EventTimingEnum.kBefore || Session is null) return;
        try
        {
            var now = DateTime.UtcNow;
            foreach (var old in _saveConfirmed.Where(p => now - p.Value > TimeSpan.FromSeconds(30)).Select(p => p.Key).ToList()) _saveConfirmed.Remove(old);
            var paths = AddinSession.SavedWith((Inv.Document)doc).Where(p => !_saveConfirmed.ContainsKey(p)).ToList();
            if (paths.Count == 0) return;
            var warnings = Session.SaveWarnings(paths);
            foreach (var p in paths) _saveConfirmed[p] = now;
            if (warnings.Count == 0) return;
            AddinLog.Info("Warnung beim Speichern: " + string.Join(" | ", warnings));
            var answer = MessageBox.Show(Owner(),
                string.Join("\n\n", warnings.Take(10)) + (warnings.Count > 10 ? $"\n\n… und {warnings.Count - 10} weitere" : "") + "\n\nTrotzdem speichern?",
                "PDM W+E – Speichern", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
            {
                foreach (var p in paths) _saveConfirmed.Remove(p);
                handling = Inv.HandlingCodeEnum.kEventCanceled;
                AddinLog.Info("Speichern abgebrochen.");
            }
        }
        catch (Exception ex)
        {
            AddinLog.Error("Warnung beim Speichern", ex);    // Speichern nie am Add-in scheitern lassen
        }
    }

    /// <summary>
    /// Inventor merkt sich die Sichtbarkeit je Umgebung (Bauteil, Baugruppe, Zeichnung) - das Statusfenster soll aber ueberall
    /// gleich sein: an, solange es nicht ueber „Status“ ausgeschaltet wurde.
    /// </summary>
    private void OnActivateDocument(Inv._Document doc, Inv.EventTimingEnum timing, Inv.NameValueMap context, out Inv.HandlingCodeEnum handling)
    {
        handling = Inv.HandlingCodeEnum.kEventNotHandled;
        if (timing != Inv.EventTimingEnum.kAfter) return;
        ShowWindowAsLastTime();
        // Beim ersten Wechsel in eine Umgebung setzt Inventor deren Fensterlayout erst nach diesem Ereignis - nochmals danach
        try { if (_panel is { IsHandleCreated: true }) _panel.BeginInvoke(ShowWindowAsLastTime); } catch (InvalidOperationException) { }
        _panel?.RequestRefresh();
    }

    private void OnCloseDocument(Inv._Document doc, string fullDocumentName, Inv.EventTimingEnum timing, Inv.NameValueMap context, out Inv.HandlingCodeEnum handling)
    {
        handling = Inv.HandlingCodeEnum.kEventNotHandled;
        if (timing == Inv.EventTimingEnum.kAfter) _panel?.RequestRefresh();
    }
}
