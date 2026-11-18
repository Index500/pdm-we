using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Worker;

/// <summary>
/// Eine EIGENE, unsichtbare Inventor-Instanz fuer Ableitungen (Erweiterungsplan §4.3). Wird fuer mehrere Auftraege
/// wiederverwendet (Start dauert ~12 s) und nach Leerlauf beendet. Die Inventor-Sitzung des Anwenders bleibt unberuehrt:
/// CreateInstance startet immer einen neuen Inventor-Prozess.
/// </summary>
public sealed class InventorSession : IDisposable
{
    private const string PdfTranslator = "{0AC6FD96-2F4D-42CE-8BE0-8AEA580399E4}";
    private const string DwgTranslator = "{C24E3AC2-122E-11D5-8E91-0010B541CD80}";
    private const string StepTranslator = "{90AF7F40-0C01-11D5-8E83-0010B541CD80}";
    private const string GltfTranslator = "{856E3C5D-A1F4-4B86-A6C0-8B849C0C8BE0}";   // Inventor 2025: „Translator: glTF“

    /// <summary>Datei der leichten 3D-Ansicht neben dem STEP (0.55.0): "Name_3D.glb".</summary>
    public static string MeshPath(string stepTarget) => Path.Combine(Path.GetDirectoryName(stepTarget)!, Path.GetFileNameWithoutExtension(stepTarget) + "_3D.glb");
    private const int FileBrowseIoMechanism = 13059;   // kFileBrowseIOMechanism
    private const int PrintAllSheets = 14082;          // PrintRangeEnum.kPrintAllSheets (14081 = nur aktuelles Blatt)
    private const int SheetMetalDefinition = InventorFileReader.SheetMetalDefinitionType;

    private readonly StaWorker _sta = new("Pdm.Inventor");
    private readonly Action<string> _log;
    private dynamic? _app;
    private int _processId;

    public InventorSession(Action<string> log) => _log = log;

    public string? Version { get; private set; }

    public bool IsRunning => _app is not null;

    /// <summary>
    /// Erzeugt die Ableitung im Ordner von <paramref name="target"/>. Ergebnis: die erzeugten Dateien (meist genau
    /// <paramref name="target"/>; bei DWG aus mehrblaettrigen Zeichnungen eine Datei je Blatt) und die bestaetigten Dialoge.
    /// </summary>
    public ExportOutput Export(string source, DerivativeFormat format, string target, TimeSpan timeout, bool color = false)
    {
        EnsureStarted();
        using var watcher = new DialogWatcher(_processId, _log);
        var task = Task.Run(() => _sta.Invoke(() => { ExportCore(source, format, target, color); return 0; }));
        bool completed;
        try
        {
            completed = task.Wait(timeout);
        }
        catch (AggregateException ex)
        {
            throw ex.InnerException ?? ex;
        }
        if (!completed)
        {
            _log($"Zeitlimit ({timeout.TotalMinutes:0} min) überschritten, Inventor wird beendet.");
            Kill();
            throw new TimeoutException($"Inventor hat nach {timeout.TotalMinutes:0} Minuten nicht geantwortet. Gemeldete Dialoge: {string.Join(" | ", watcher.Messages)}");
        }
        var dir = Path.GetDirectoryName(target)!;
        var files = File.Exists(target)
            ? [target]
            : Directory.GetFiles(dir, Path.GetFileNameWithoutExtension(target) + "*" + Path.GetExtension(target)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) throw new InvalidOperationException("Inventor hat keine Datei erzeugt: " + Path.GetFileName(target));
        return new ExportOutput(files, watcher.Messages);
    }

    private void EnsureStarted()
    {
        if (_app is not null && IsAlive()) return;
        _app = null;
        var before = Process.GetProcessesByName("Inventor").Select(p => p.Id).ToHashSet();
        var sw = Stopwatch.StartNew();
        _sta.Invoke(() =>
        {
            var type = Type.GetTypeFromProgID("Inventor.Application") ?? throw new InvalidOperationException("Inventor ist auf diesem Rechner nicht installiert.");
            _app = Activator.CreateInstance(type)!;
            _app.Visible = false;
            while (!(bool)_app.Ready)
            {
                if (sw.Elapsed > TimeSpan.FromMinutes(3)) throw new TimeoutException("Inventor startet nicht.");
                Thread.Sleep(500);
            }
            _app.SilentOperation = true;
            Version = "Inventor " + (string)_app.SoftwareVersion.DisplayVersion;
            return 0;
        });
        _processId = Process.GetProcessesByName("Inventor").Select(p => p.Id).FirstOrDefault(id => !before.Contains(id));
        _log($"{Version} gestartet nach {sw.Elapsed.TotalSeconds:0.0} s (Prozess {_processId}).");
    }

    private bool IsAlive()
    {
        try { return _processId != 0 && !Process.GetProcessById(_processId).HasExited; }
        catch (ArgumentException) { return false; }
    }

    private void ExportCore(string source, DerivativeFormat format, string target, bool color = false)
    {
        dynamic app = _app!;
        if (File.Exists(target)) File.Delete(target);
        dynamic doc = app.Documents.Open(source, false);
        try
        {
            switch (format)
            {
                case DerivativeFormat.Pdf:
                    // Inventors eigene Standardoptionen (wie „Exportieren → PDF“), aber ALLE Blaetter: Der Standard
                    // ist kPrintCurrentSheet (nur Blatt 1) - so fehlte bei 25031 bisher Blatt 2 in der PDF.
                    // farbig je Projekt (ProjectSettings.ColorPdf); sonst Inventors Vorgabe wie bisher
                    if (color) Translate((object)app, (object)doc, PdfTranslator, target, ("Publish_All_Sheets", 1), ("Sheet_Range", PrintAllSheets), ("All_Color_AS_Black", 0));
                    else Translate((object)app, (object)doc, PdfTranslator, target, ("Publish_All_Sheets", 1), ("Sheet_Range", PrintAllSheets));
                    break;
                case DerivativeFormat.Dwg:
                    var ini = DwgIni((object)app, Path.Combine(Path.GetDirectoryName(target)!, "..", "exportdwg.ini"));
                    Translate((object)app, (object)doc, DwgTranslator, target, ("Export_Acad_IniFile", ini));   // mehrere Blaetter: _Blatt_1.dwg ...
                    break;
                case DerivativeFormat.Step:
                    Translate((object)app, (object)doc, StepTranslator, target, ("ApplicationProtocolType", 3));   // AP214
                    // 0.55.0: dazu die leichte 3D-Ansicht als GLB (Farben, Teile); scheitert sie, bleibt das STEP gueltig
                    try { Translate((object)app, (object)doc, GltfTranslator, MeshPath(target)); }
                    catch (Exception ex) { _log("  3D-Ansicht (glTF) nicht erzeugt: " + ex.Message); }
                    break;
                case DerivativeFormat.Dxf:
                    dynamic def = doc.ComponentDefinition;
                    if ((int)def.Type != SheetMetalDefinition) throw new InvalidOperationException("Kein Blechteil - DXF-Abwicklung nicht möglich.");
                    if (!(bool)def.HasFlatPattern)
                    {
                        def.Unfold();          // nur im Speicher, die Kopie wird nicht gespeichert
                        def.FlatPattern.ExitEdit();
                    }
                    def.DataIO.WriteDataToFile("FLAT PATTERN DXF?AcadVersion=2018&OuterProfileLayer=AUSSEN&InteriorProfilesLayer=INNEN&InvisibleLayers=IV_TANGENT;IV_BEND;IV_BEND_DOWN;IV_ROLL_TANGENT;IV_ROLL", target);
                    break;
            }
        }
        finally
        {
            try { doc.Close(true); } catch (COMException) { }   // true = ohne Speichern
        }
    }

    /// <summary>
    /// DWG-Einstellungen aus der Inventor-Vorlage (Design Data\DWG-DXF\exportdwg.ini), angepasst: keine Transmittal-Pakete
    /// (sonst entsteht keine einzelne DWG), alle Blaetter als Layouts in EINER Datei, AutoCAD 2018.
    /// </summary>
    private static string DwgIni(object application, string path)
    {
        dynamic app = application;
        string? template = null;
        try { template = Path.Combine((string)app.DesignProjectManager.ActiveDesignProject.DesignDataPath, "DWG-DXF", "exportdwg.ini"); } catch (COMException) { }
        if (template is null || !File.Exists(template))
        {
            var version = ((string)app.SoftwareVersion.DisplayVersion).Split(' ', '.')[0];
            template = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "Autodesk", $"Inventor {version}", "Design Data", "DWG-DXF", "exportdwg.ini");
        }
        var lines = File.Exists(template) ? File.ReadAllLines(template).ToList() : ["[EXPORT SELECT OPTIONS]", "[EXPORT DESTINATION]"];
        void Set(string section, string key, string value)
        {
            var i = lines.FindIndex(l => l.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
            if (i >= 0) { lines[i] = $"{key}={value}"; return; }
            var s = lines.FindIndex(l => l.Equals(section, StringComparison.OrdinalIgnoreCase));
            lines.Insert(s < 0 ? lines.Count : s + 1, $"{key}={value}");
        }
        Set("[EXPORT SELECT OPTIONS]", "AUTOCAD VERSION", "AutoCAD 2018");
        Set("[EXPORT SELECT OPTIONS]", "USE TRANSMITTAL", "No");
        Set("[EXPORT DESTINATION]", "SPACE", "Paper");
        var full = Path.GetFullPath(path);
        File.WriteAllLines(full, lines);
        return full;
    }

    private static void Translate(object application, object document, string translatorId, string target, params (string Name, object Value)[] options)
    {
        dynamic app = application;
        dynamic doc = document;
        dynamic addin = app.ApplicationAddIns.ItemById(translatorId);
        if (!(bool)addin.Activated) addin.Activate();
        dynamic objects = app.TransientObjects;
        dynamic context = objects.CreateTranslationContext();
        context.Type = FileBrowseIoMechanism;
        dynamic map = objects.CreateNameValueMap();
        try { addin.HasSaveCopyAsOptions(doc, context, map); } catch (COMException) { }   // Standardoptionen des Uebersetzers
        foreach (var (name, value) in options)
        {
            // Vorgabe ersetzt den Standardwert
            for (var i = (int)map.Count; i >= 1; i--)
            {
                if (string.Equals((string)map.Name(i), name, StringComparison.OrdinalIgnoreCase)) map.Remove(i);
            }
            map.Add(name, value);
        }
        dynamic medium = objects.CreateDataMedium();
        medium.FileName = target;
        addin.SaveCopyAs(doc, context, map, medium);
    }

    /// <summary>Inventor nach Leerlauf beenden (Lizenz und Speicher freigeben).</summary>
    public void Quit()
    {
        if (_app is null) return;
        try
        {
            _sta.Invoke(() =>
            {
                try { _app!.SilentOperation = false; _app.Quit(); } catch (COMException) { }
                Marshal.FinalReleaseComObject(_app!);
                _app = null;
                return 0;
            });
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException) { _app = null; }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        for (var i = 0; i < 60 && IsAlive(); i++) Thread.Sleep(500);
        if (IsAlive()) Kill();
        _log("Inventor beendet.");
    }

    private void Kill()
    {
        try { if (IsAlive()) Process.GetProcessById(_processId).Kill(); } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
        _app = null;
    }

    public void Dispose()
    {
        Quit();
        _sta.Dispose();
    }
}

public sealed record ExportOutput(IReadOnlyList<string> Files, IReadOnlyList<string> Dialogs);

/// <summary>
/// Dialog-Ueberwachung (Befund aus dem Inventor-Live-Test: Meldungen wie „Pfad zu lang“ halten Inventor trotz
/// SilentOperation an). Prueft jede Sekunde die Fenster des Inventor-Prozesses: Text protokollieren, dann mit OK bzw.
/// Abbrechen schliessen. Die Meldungen landen im Auftrag, damit man sieht, was passiert ist.
/// </summary>
public sealed class DialogWatcher : IDisposable
{
    private const int BmClick = 0x00F5;
    private const int WmClose = 0x0010;
    private readonly int _processId;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<IntPtr> _handled = new();
    private readonly List<string> _messages = new();

    public DialogWatcher(int processId, Action<string> log)
    {
        _processId = processId;
        _log = log;
        if (processId != 0) Task.Run(LoopAsync);
    }

    public IReadOnlyList<string> Messages { get { lock (_messages) return _messages.ToList(); } }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { Scan(); } catch (Exception ex) { _log("Dialog-Überwachung: " + ex.Message); }
            try { await Task.Delay(1000, _stop.Token); } catch (TaskCanceledException) { }
        }
    }

    private void Scan()
    {
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != _processId || !IsWindowVisible(hwnd) || _handled.Contains(hwnd)) return true;
            if (ClassName(hwnd) != "#32770") return true;      // Standard-Dialogfenster
            _handled.Add(hwnd);
            var text = DialogText(hwnd);
            lock (_messages) _messages.Add(text);
            _log("Inventor-Dialog: " + text);
            var button = FindButton(hwnd, "OK", "Ja", "Yes", "Schließen", "Close");
            if (button == IntPtr.Zero) button = FindButton(hwnd, "Abbrechen", "Cancel", "Nein", "No");
            if (button != IntPtr.Zero) SendMessage(button, BmClick, IntPtr.Zero, IntPtr.Zero);
            else PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);
    }

    private static string DialogText(IntPtr dialog)
    {
        var parts = new List<string> { WindowText(dialog) };
        EnumChildWindows(dialog, (child, _) =>
        {
            var cls = ClassName(child);
            if (cls is "Static" or "Edit" or "RichEdit20W") { var t = WindowText(child).Trim(); if (t.Length > 0) parts.Add(t); }
            return true;
        }, IntPtr.Zero);
        return string.Join(" – ", parts.Where(p => p.Length > 0).Distinct()).Replace("\r", " ").Replace("\n", " ");
    }

    private static IntPtr FindButton(IntPtr dialog, params string[] captions)
    {
        var found = IntPtr.Zero;
        EnumChildWindows(dialog, (child, _) =>
        {
            if (ClassName(child) != "Button") return true;
            var caption = WindowText(child).Replace("&", "");
            if (captions.Any(c => caption.Equals(c, StringComparison.OrdinalIgnoreCase))) { found = child; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string WindowText(IntPtr hwnd)
    {
        var sb = new StringBuilder(1024);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
}
