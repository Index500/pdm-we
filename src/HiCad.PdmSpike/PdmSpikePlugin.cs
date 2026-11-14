using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Controls;
using ISD.CAD.Contexts;
using ISD.CAD.Data;
using ISD.Plugin;
using ISD.Scripting;
using ISD.Utilities;

namespace WE.Pdm.HiCad.Spike
{
    /// <summary>
    /// HiCAD-Plugin fuer den technischen PDM-Spike.
    ///
    /// Beantwortet die Spike-Fragen aus PDM-Konzept.md (Abschnitt 7.3):
    ///  - Laedt HiCAD ein eigenes .NET-Plugin mit eigener Oberflaeche?      (Frage 1)
    ///  - Welche Speicher-/Schliessen-Ereignisse kommen wann an?            (Frage 2)
    ///  - Lassen sich Teilestruktur + Attribute lesen und schreiben?        (Frage 3)
    ///  - Lassen sich referenzierte Teile (.KRA) mit Pfad ermitteln?        (Frage 4)
    ///  - Funktioniert die API mit der vorhandenen Lizenz?                  (Frage 6/7)
    ///
    /// Der Kontext wird so beschafft wie in ISDs eigenem Plugin HiCAD.Plugin.SmCost:
    /// GenericFactory&lt;ScriptContext&gt;.Create("UnconstrainedContext").
    /// </summary>
    public class PdmSpikePlugin : IPlugin, IDisposable
    {
        internal const string TestAttributeName = "PDM_SPIKE_TEST";

        private IPluginHost _host;
        private UnconstrainedContext _context;
        private SpikePanel _panel;
        private Menu _menu;
        private bool _eventsHooked;
        private int _hostThreadId;
        private SynchronizationContext _hostContext;

        public PdmSpikePlugin()
        {
            AutoExportOnSave = true;
        }

        // ---------------------------------------------------------------- IPlugin

        public string Name { get { return "PDM W+E Spike"; } }

        public string Description { get { return "Technischer Test der HiCAD-API fuer die Anbindung des PDM W+E"; } }

        public string Author { get { return "PDM W+E"; } }

        public Version Version { get { return new Version(0, 2, 0); } }

        public Control UserInterface
        {
            get
            {
                if (_panel == null)
                {
                    _panel = new SpikePanel(this);
                    SpikeLog.Info("Oberflaeche (UserInterface) wurde von HiCAD angefordert.");
                }
                return _panel;
            }
        }

        public Menu UserMenu
        {
            get
            {
                if (_menu == null)
                {
                    _menu = CreateMenu();
                    SpikeLog.Info("Menue (UserMenu) wurde von HiCAD angefordert.");
                }
                return _menu;
            }
        }

        public void Initialize(IPluginHost host)
        {
            _host = host;
            _hostThreadId = Thread.CurrentThread.ManagedThreadId;
            _hostContext = SynchronizationContext.Current;
            SpikeLog.Info("==== Plugin geladen: " + Name + " " + Version + " aus " + Assembly.GetExecutingAssembly().Location);
            SpikeLog.Info("Initialize auf Thread " + _hostThreadId + " (" + Thread.CurrentThread.GetApartmentState() +
                          "), SynchronizationContext=" + (_hostContext == null ? "keiner" : _hostContext.GetType().FullName));
            try
            {
                SpikeLog.Info("Host-Version: " + host.Version + ", Ready=" + host.Ready);
                if (host.Ready)
                {
                    OnHostReady(host, EventArgs.Empty);
                }
                else
                {
                    host.ReadyEvent += OnHostReady;
                }
            }
            catch (Exception ex)
            {
                SpikeLog.Error("Initialize", ex);
            }
        }

        public void Dispose()
        {
            try
            {
                if (_host != null) _host.ReadyEvent -= OnHostReady;
                UnhookEvents();
                SpikeLog.Info("Plugin beendet (Dispose).");
            }
            catch (Exception ex)
            {
                SpikeLog.Error("Dispose", ex);
            }
        }

        // ---------------------------------------------------------------- Optionen

        /// <summary>Nach jedem Speichern automatisch die Szene exportieren (simuliert einen Check-in).</summary>
        internal bool AutoExportOnSave { get; set; }

        // ---------------------------------------------------------------- Kontext & Ereignisse

        internal UnconstrainedContext Context
        {
            get
            {
                if (_context == null)
                {
                    ScriptContext created = GenericFactory<ScriptContext>.Create("UnconstrainedContext");
                    _context = created as UnconstrainedContext;
                    if (_context == null)
                    {
                        throw new InvalidOperationException("GenericFactory lieferte keinen UnconstrainedContext, sondern: " +
                            (created == null ? "null" : created.GetType().FullName));
                    }
                    SpikeLog.Info("Kontext erzeugt: " + _context.GetType().FullName +
                                  ", Version=" + _context.Version + ", Kontextversion=" + _context.ContextVersion);
                }
                return _context;
            }
        }

        private void OnHostReady(object sender, EventArgs e)
        {
            SpikeLog.Info("Host ist bereit (ReadyEvent).");
            try
            {
                HookEvents();
            }
            catch (Exception ex)
            {
                SpikeLog.Error("Ereignisse anmelden", ex);
            }
        }

        private void HookEvents()
        {
            if (_eventsHooked) return;
            // Die Ereignisse sind in der HiCAD-API STATISCH auf UnconstrainedContext.
            UnconstrainedContext.BeginSceneSave += OnBeginSceneSave;
            UnconstrainedContext.SceneSaved += OnSceneSaved;
            UnconstrainedContext.EndSceneSave += OnEndSceneSave;
            UnconstrainedContext.BeginRefPartSave += OnBeginRefPartSave;
            UnconstrainedContext.RefPartSaved += OnRefPartSaved;
            UnconstrainedContext.EndRefPartSave += OnEndRefPartSave;
            UnconstrainedContext.SceneSlotChanged += OnSceneSlotChanged;
            UnconstrainedContext.Closing += OnClosing;
            _eventsHooked = true;
            SpikeLog.Info("Ereignisse angemeldet: BeginSceneSave, SceneSaved, EndSceneSave, BeginRefPartSave, RefPartSaved, EndRefPartSave, SceneSlotChanged, Closing.");

            // Kontext einmal erzeugen, damit Lizenz-/Ladeprobleme frueh im Protokoll stehen.
            try
            {
                LogContextInfo();
            }
            catch (Exception ex)
            {
                SpikeLog.Error("Kontext erzeugen", ex);
            }
        }

        private void UnhookEvents()
        {
            if (!_eventsHooked) return;
            UnconstrainedContext.BeginSceneSave -= OnBeginSceneSave;
            UnconstrainedContext.SceneSaved -= OnSceneSaved;
            UnconstrainedContext.EndSceneSave -= OnEndSceneSave;
            UnconstrainedContext.BeginRefPartSave -= OnBeginRefPartSave;
            UnconstrainedContext.RefPartSaved -= OnRefPartSaved;
            UnconstrainedContext.EndRefPartSave -= OnEndRefPartSave;
            UnconstrainedContext.SceneSlotChanged -= OnSceneSlotChanged;
            UnconstrainedContext.Closing -= OnClosing;
            _eventsHooked = false;
        }

        private void OnBeginSceneSave(object sender, EventArgs e)
        {
            SpikeLog.Info("Ereignis BeginSceneSave - Szene: " + ActiveSceneName());
        }

        private void OnSceneSaved(object sender, EventArgs e)
        {
            SpikeLog.Info("Ereignis SceneSaved (Thread " + Thread.CurrentThread.ManagedThreadId + ") - Szene: " + ActiveSceneName());
            if (AutoExportOnSave)
            {
                RunExport("nach-speichern");
            }
        }

        private void OnEndSceneSave(object sender, EndSceneSaveEventArgs e)
        {
            SpikeLog.Info("Ereignis EndSceneSave - Erfolg=" + e.Success);
        }

        private void OnBeginRefPartSave(object sender, BeginRefPartSaveEventArgs e)
        {
            SpikeLog.Info("Ereignis BeginRefPartSave");
        }

        private void OnRefPartSaved(object sender, RefPartSavedEventArgs e)
        {
            string text = "?";
            try
            {
                Node node = e.Node;
                if (node != null)
                {
                    PartReference reference = node.Reference;
                    text = node.Name + (reference != null ? " -> " + reference.Location + " (Version " + reference.VersionNumber + ")" : "");
                }
            }
            catch (Exception ex)
            {
                text = "FEHLER: " + ex.Message;
            }
            SpikeLog.Info("Ereignis RefPartSaved - Teil: " + text);
        }

        private void OnEndRefPartSave(object sender, EndRefPartSaveEventArgs e)
        {
            SpikeLog.Info("Ereignis EndRefPartSave - Erfolg=" + e.Success);
        }

        private void OnSceneSlotChanged(object sender, EventArgs e)
        {
            SpikeLog.Info("Ereignis SceneSlotChanged - aktive Szene: " + ActiveSceneName());
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            // Bewusst NICHT abbrechen. Wir protokollieren nur, dass Abbrechen moeglich waere.
            SpikeLog.Info("Ereignis Closing (HiCAD wird beendet; Abbruch per e.Cancel waere moeglich, wird im Spike nicht genutzt).");
        }

        private string ActiveSceneName()
        {
            try
            {
                Scene scene = Context.ActiveScene;
                return scene == null ? "(keine)" : scene.Name;
            }
            catch (Exception ex)
            {
                return "FEHLER: " + ex.Message;
            }
        }

        // ---------------------------------------------------------------- Aktionen

        /// <summary>
        /// Einstieg fuer alle Knoepfe und Menuepunkte: protokolliert den Klick sofort
        /// (so ist unterscheidbar, ob ein Klick ankommt) und fuehrt die Aktion auf dem
        /// HiCAD-Thread aus, falls die Oberflaeche auf einem anderen Thread laeuft.
        /// </summary>
        internal void RunFromUi(string label, Action action)
        {
            int thread = Thread.CurrentThread.ManagedThreadId;
            SpikeLog.Info("Klick: '" + label + "' (UI-Thread " + thread + ", HiCAD-Thread " + _hostThreadId + ")");
            if (thread != _hostThreadId && _hostContext != null)
            {
                SpikeLog.Info("  -> leite an HiCAD-Thread weiter");
                _hostContext.Post(delegate { Execute(label, action); }, null);
            }
            else
            {
                Execute(label, action);
            }
        }

        private static void Execute(string label, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                SpikeLog.Error(label, ex);
            }
        }

        /// <summary>Exportiert Struktur, Attribute und Referenzen der aktiven Szene als JSON.</summary>
        internal void RunExport(string reason)
        {
            try
            {
                Scene scene = Context.ActiveScene;
                if (scene == null)
                {
                    SpikeLog.Warn("Export (" + reason + "): keine aktive Szene.");
                    return;
                }

                var analyzer = new SceneAnalyzer();
                Dictionary<string, object> data = analyzer.Analyze(scene, Context);
                data["anlass"] = reason;

                Directory.CreateDirectory(SpikeLog.ExportDir);
                string baseName = SafeFileName(Path.GetFileNameWithoutExtension(scene.Name ?? "") );
                if (string.IsNullOrEmpty(baseName)) baseName = "unbenannt";
                string file = Path.Combine(SpikeLog.ExportDir, baseName + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + reason + ".json");
                File.WriteAllText(file, Json.Serialize(data), new UTF8Encoding(false));

                object stats;
                data.TryGetValue("statistik", out stats);
                var s = stats as Dictionary<string, object>;
                SpikeLog.Info("Export (" + reason + ") OK: " + analyzer.NodeCount + " Knoten, " + analyzer.ExternalFileCount +
                              " externe Referenzdateien, Dauer " + (s != null ? s["dauerMs"] : "?") + " ms -> " + file);
            }
            catch (Exception ex)
            {
                SpikeLog.Error("Export (" + reason + ")", ex);
            }
        }

        /// <summary>
        /// Schreibt ein Testattribut an das aktive Teil und liest es zurueck.
        /// Prueft, ob AttributeSet eine Kopie liefert (dann muss zurueckgeschrieben werden)
        /// oder direkt auf das Modell wirkt.
        /// </summary>
        internal void RunAttributeWriteTest()
        {
            try
            {
                Node node = Context.ActiveNode;
                if (node == null)
                {
                    SpikeLog.Warn("Schreibtest: kein aktives Teil. Bitte in HiCAD ein Teil aktivieren.");
                    return;
                }

                string value = "Spike " + DateTime.Now.ToString("s");
                SpikeLog.Info("Schreibtest an Teil '" + node.Name + "' (UID " + node.UID + "): setze " + TestAttributeName + " = '" + value + "'");

                AttributeSet set = node.AttributeSet;
                set.SetValue<string>(TestAttributeName, value);
                string inCopy = set.GetValue<string>(TestAttributeName);
                string direct = node.AttributeSet.GetValue<string>(TestAttributeName);
                SpikeLog.Info("  gelesen aus derselben AttributeSet-Instanz: '" + inCopy + "'");
                SpikeLog.Info("  frisch gelesen ueber node.AttributeSet:      '" + direct + "'  -> " +
                              (direct == value ? "wirkt DIREKT auf das Modell" : "AttributeSet ist eine KOPIE"));

                if (direct != value)
                {
                    if (TryAssignAttributeSet(node, set))
                    {
                        string after = node.AttributeSet.GetValue<string>(TestAttributeName);
                        SpikeLog.Info("  nach Zurueckschreiben (node.AttributeSet = set): '" + after + "' -> " +
                                      (after == value ? "Schreiben FUNKTIONIERT" : "Schreiben FEHLGESCHLAGEN"));
                    }
                    else
                    {
                        SpikeLog.Warn("  node.AttributeSet hat keinen oeffentlichen Setter - anderer Schreibweg noetig.");
                    }
                }

                SpikeLog.Info("  Teil geaendert-Flag: " + SafeBool(delegate { return node.Modified; }) +
                              ", Szene geaendert-Flag: " + SafeBool(delegate { return Context.ActiveScene.Modified; }));
                SpikeLog.Info("  Bitte in HiCAD die Attribute des Teils oeffnen und pruefen, ob " + TestAttributeName + " sichtbar ist.");
            }
            catch (Exception ex)
            {
                SpikeLog.Error("Schreibtest", ex);
            }
        }

        /// <summary>Entfernt das Testattribut wieder vom aktiven Teil.</summary>
        internal void RemoveTestAttribute()
        {
            try
            {
                Node node = Context.ActiveNode;
                if (node == null)
                {
                    SpikeLog.Warn("Testattribut entfernen: kein aktives Teil.");
                    return;
                }
                AttributeSet set = node.AttributeSet;
                if (!set.Contains(TestAttributeName))
                {
                    SpikeLog.Info("Testattribut ist am Teil '" + node.Name + "' nicht vorhanden.");
                    return;
                }
                set.Remove(TestAttributeName);
                if (node.AttributeSet.Contains(TestAttributeName))
                {
                    TryAssignAttributeSet(node, set);
                }
                SpikeLog.Info("Testattribut entfernt von Teil '" + node.Name + "': " +
                              (node.AttributeSet.Contains(TestAttributeName) ? "FEHLGESCHLAGEN" : "OK"));
            }
            catch (Exception ex)
            {
                SpikeLog.Error("Testattribut entfernen", ex);
            }
        }

        internal void LogContextInfo()
        {
            try
            {
                UnconstrainedContext ctx = Context;
                SpikeLog.Info("Kontext: Anwendung=" + ctx.Application + ", Version=" + ctx.Version + ", Kontextversion=" + ctx.ContextVersion);
                int slots = 0;
                int empty = 0;
                foreach (SceneSlot slot in ctx.SceneSlots)
                {
                    slots++;
                    string name;
                    try
                    {
                        if (slot.Scene == null) { empty++; continue; }
                        name = slot.Scene.Name;
                    }
                    catch (Exception ex)
                    {
                        name = "FEHLER: " + ex.Message;
                    }
                    SpikeLog.Info("  Szenen-Slot " + slots + ": " + name);
                }
                SpikeLog.Info("  Szenen-Slots gesamt: " + slots + ", davon leer: " + empty);
                SpikeLog.Info("  aktive Szene: " + ActiveSceneName());
                Node active = ctx.ActiveNode;
                SpikeLog.Info("  aktives Teil: " + (active == null ? "(keins)" : active.Name + " [" + active.Type + "]"));
            }
            catch (Exception ex)
            {
                SpikeLog.Error("Kontextinfo", ex);
            }
        }

        internal static void OpenOutputFolder()
        {
            try
            {
                Directory.CreateDirectory(SpikeLog.ExportDir);
                Process.Start("explorer.exe", "\"" + SpikeLog.Dir + "\"");
            }
            catch (Exception ex)
            {
                SpikeLog.Error("Ausgabeordner oeffnen", ex);
            }
        }

        // ---------------------------------------------------------------- Hilfen

        private static bool TryAssignAttributeSet(Node node, AttributeSet set)
        {
            PropertyInfo property = typeof(Node).GetProperty("AttributeSet");
            if (property == null || !property.CanWrite || property.GetSetMethod() == null) return false;
            property.SetValue(node, set, null);
            return true;
        }

        private static string SafeBool(Func<bool> getter)
        {
            try { return getter() ? "ja" : "nein"; }
            catch (Exception ex) { return "FEHLER: " + ex.Message; }
        }

        private static string SafeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }

        private Menu CreateMenu()
        {
            var menu = new Menu();
            var root = new MenuItem { Header = "PDM-Spike" };
            root.Items.Add(CreateMenuItem("Szene analysieren und exportieren", delegate { RunExport("manuell"); }));
            root.Items.Add(CreateMenuItem("Attribut-Schreibtest (aktives Teil)", delegate { RunAttributeWriteTest(); }));
            root.Items.Add(CreateMenuItem("Testattribut entfernen (aktives Teil)", delegate { RemoveTestAttribute(); }));
            root.Items.Add(CreateMenuItem("E7: Blaetter lesen", delegate { SheetProbe.List(Context); }));
            root.Items.Add(CreateMenuItem("E7: Blaetter schreiben + Schriftkopf (nur Kopie)", delegate { SheetProbe.WriteAndFill(Context); }));
            root.Items.Add(CreateMenuItem("E7: Export DWG/DXF/STEP (nur Kopie)", delegate { SheetProbe.Export(Context); }));
            root.Items.Add(CreateMenuItem("Kontextinfo protokollieren", delegate { LogContextInfo(); }));
            root.Items.Add(CreateMenuItem("Ausgabeordner oeffnen", delegate { OpenOutputFolder(); }));
            menu.Items.Add(root);
            return menu;
        }

        private MenuItem CreateMenuItem(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += delegate { RunFromUi("Menue: " + header, action); };
            return item;
        }
    }
}
