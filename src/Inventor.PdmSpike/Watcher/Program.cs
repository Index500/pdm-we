using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Inv = Inventor;

namespace WE.Pdm.Inventor.Spike
{
    /// <summary>
    /// Externer Ereignis-Beobachter fuer Inventor (PDM-Spike).
    ///
    /// Haengt sich per COM an ein laufendes Inventor und protokolliert die Ereignisse, die ein PDM-Add-in
    /// spaeter nutzen wuerde: Oeffnen, Neu, Aktivieren, Speichern (vorher/nachher), Speichern-unter-Dialog,
    /// Schliessen, Referenzaufloesung (OnFileResolution) und Beenden.
    /// Nach jedem Speichern werden iProperties, Datei-Hash und - bei Baugruppen - die strukturierte
    /// Stueckliste aus Inventor gelesen und als JSON abgelegt (simulierter Check-in).
    ///
    /// Der Beobachter veraendert NICHTS in Inventor: Alle Ereignisse werden mit kEventNotHandled beantwortet.
    /// Laeuft mit .NET Framework (kein .NET 8 noetig), weil er nicht IN Inventor geladen wird.
    /// </summary>
    internal static class Program
    {
        private const int MaxResolutionLogs = 300;

        private static Inv.Application _app;
        private static Inv.ApplicationEvents _appEvents;
        private static Inv.FileAccessEvents _fileEvents;
        private static Inv.FileUIEvents _uiEvents;
        private static volatile bool _stop;
        private static int _resolutionCount;
        private static readonly Queue<string> PendingExports = new Queue<string>();

        [STAThread]
        private static int Main(string[] args)
        {
            Console.Title = "PDM W+E - Inventor-Beobachter";
            WatcherLog.Info("==== Inventor-Beobachter gestartet (PDM-Spike)");
            try
            {
                _app = (Inv.Application)Marshal.GetActiveObject("Inventor.Application");
            }
            catch (COMException)
            {
                WatcherLog.Warn("Inventor laeuft nicht. Bitte zuerst Inventor starten, dann den Beobachter erneut starten.");
                Pause();
                return 1;
            }

            try
            {
                WatcherLog.Info("Verbunden mit Inventor " + _app.SoftwareVersion.DisplayVersion +
                                " (Build " + _app.SoftwareVersion.BuildIdentifier + ")");
                WatcherLog.Info("Aktives Projekt: " + _app.DesignProjectManager.ActiveDesignProject.FullFileName);
                WatcherLog.Info("Arbeitsbereich: " + _app.DesignProjectManager.ActiveDesignProject.WorkspacePath);
                WatcherLog.Info("Offene Dokumente: " + _app.Documents.Count +
                                ", aktiv: " + (_app.ActiveDocument == null ? "(keins)" : _app.ActiveDocument.FullFileName));

                _appEvents = _app.ApplicationEvents;
                _appEvents.OnOpenDocument += OnOpenDocument;
                _appEvents.OnNewDocument += OnNewDocument;
                _appEvents.OnActivateDocument += OnActivateDocument;
                _appEvents.OnSaveDocument += OnSaveDocument;
                _appEvents.OnCloseDocument += OnCloseDocument;
                _appEvents.OnQuit += OnQuit;

                _fileEvents = _app.FileAccessEvents;
                _fileEvents.OnFileResolution += OnFileResolution;

                _uiEvents = _app.FileUIEvents;
                _uiEvents.OnFileSaveAsDialog += OnFileSaveAsDialog;

                WatcherLog.Info("Ereignisse angemeldet. Dieses Fenster offen lassen.");
                WatcherLog.Info("Tasten: [E] aktives Dokument jetzt exportieren (ohne Speichern), [Q] Beobachter beenden.");
            }
            catch (Exception ex)
            {
                WatcherLog.Error("Verbinden/Anmelden", ex);
                Pause();
                return 2;
            }

            Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e) { e.Cancel = true; _stop = true; };

            // COM-Ereignisse kommen ueber die Nachrichtenschleife dieses STA-Threads an.
            while (!_stop)
            {
                System.Windows.Forms.Application.DoEvents();
                ProcessPendingExports();
                HandleKeys();
                Thread.Sleep(30);
            }

            Unhook();
            WatcherLog.Info("Beobachter beendet.");
            return 0;
        }

        // ------------------------------------------------------------------ Ereignisse

        private static void OnOpenDocument(Inv._Document doc, string fullName, Inv.EventTimingEnum timing,
                                           Inv.NameValueMap context, out Inv.HandlingCodeEnum handling)
        {
            handling = Inv.HandlingCodeEnum.kEventNotHandled;
            WatcherLog.Event("Oeffnen [" + Timing(timing) + "] " + fullName + Ctx(context));
            if (timing == Inv.EventTimingEnum.kAfter) _resolutionCount = 0;
        }

        private static void OnNewDocument(Inv._Document doc, Inv.EventTimingEnum timing,
                                          Inv.NameValueMap context, out Inv.HandlingCodeEnum handling)
        {
            handling = Inv.HandlingCodeEnum.kEventNotHandled;
            string name = "?";
            try { name = doc == null ? "(noch kein Dokument)" : doc.DisplayName + " [" + doc.DocumentType + "]"; } catch { }
            WatcherLog.Event("Neu [" + Timing(timing) + "] " + name + Ctx(context));
        }

        private static void OnActivateDocument(Inv._Document doc, Inv.EventTimingEnum timing,
                                               Inv.NameValueMap context, out Inv.HandlingCodeEnum handling)
        {
            handling = Inv.HandlingCodeEnum.kEventNotHandled;
            if (timing != Inv.EventTimingEnum.kAfter) return;
            string name = "?";
            try { name = doc.FullFileName; if (string.IsNullOrEmpty(name)) name = doc.DisplayName + " (ungespeichert)"; } catch { }
            WatcherLog.Event("Aktiviert: " + name);
        }

        private static void OnSaveDocument(Inv._Document doc, Inv.EventTimingEnum timing,
                                           Inv.NameValueMap context, out Inv.HandlingCodeEnum handling)
        {
            handling = Inv.HandlingCodeEnum.kEventNotHandled;
            string name = "?";
            bool dirty = false;
            try { name = doc.FullFileName; dirty = doc.Dirty; } catch { }
            WatcherLog.Event("Speichern [" + Timing(timing) + "] " + name + " (geaendert=" + dirty + ")" + Ctx(context));
            // Auswertung NICHT hier: Inventor wartet, bis dieser Handler zurueckkehrt.
            if (timing == Inv.EventTimingEnum.kAfter && !string.IsNullOrEmpty(name))
            {
                lock (PendingExports) { if (!PendingExports.Contains(name)) PendingExports.Enqueue(name); }
            }
        }

        private static void OnCloseDocument(Inv._Document doc, string fullName, Inv.EventTimingEnum timing,
                                            Inv.NameValueMap context, out Inv.HandlingCodeEnum handling)
        {
            handling = Inv.HandlingCodeEnum.kEventNotHandled;
            WatcherLog.Event("Schliessen [" + Timing(timing) + "] " + fullName);
        }

        private static void OnQuit(Inv.EventTimingEnum timing, Inv.NameValueMap context, out Inv.HandlingCodeEnum handling)
        {
            handling = Inv.HandlingCodeEnum.kEventNotHandled;
            WatcherLog.Event("Inventor wird beendet [" + Timing(timing) + "]");
            if (timing == Inv.EventTimingEnum.kBefore) _stop = true;
        }

        private static void OnFileResolution(string relativeFileName, string libraryName, ref byte[] customLogicalName,
                                             Inv.EventTimingEnum timing, Inv.NameValueMap context,
                                             out string fullFileName, out Inv.HandlingCodeEnum handling)
        {
            // Nur beobachten: Inventor loest selbst auf. Ein PDM wuerde hier fehlende Dateien aus dem Tresor laden.
            fullFileName = string.Empty;
            handling = Inv.HandlingCodeEnum.kEventNotHandled;
            _resolutionCount++;
            if (_resolutionCount <= MaxResolutionLogs)
            {
                WatcherLog.Event("Referenzaufloesung [" + Timing(timing) + "] " + relativeFileName +
                                 (string.IsNullOrEmpty(libraryName) ? "" : " (Bibliothek: " + libraryName + ")"));
            }
            else if (_resolutionCount == MaxResolutionLogs + 1)
            {
                WatcherLog.Event("Referenzaufloesung: weitere Meldungen werden bis zum naechsten Oeffnen unterdrueckt.");
            }
        }

        private static void OnFileSaveAsDialog(ref string[] fileTypes, bool saveCopyAs, int parentHwnd, out string fileName,
                                               Inv.NameValueMap context, out Inv.HandlingCodeEnum handling)
        {
            // Hier koennte ein PDM den Speichern-unter-Dialog durch einen eigenen ersetzen (Nummer vergeben):
            // kEventHandled + fileName setzen. Der Beobachter laesst Inventors Dialog unveraendert.
            fileName = string.Empty;
            handling = Inv.HandlingCodeEnum.kEventNotHandled;
            WatcherLog.Event("Speichern-unter-Dialog geoeffnet (Kopie speichern=" + saveCopyAs + ")" + Ctx(context));
        }

        private static void HandleKeys()
        {
            try
            {
                if (!Console.KeyAvailable) return;
                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Q) { _stop = true; return; }
                if (key.Key == ConsoleKey.E)
                {
                    Inv._Document active = _app.ActiveDocument;
                    if (active == null || string.IsNullOrEmpty(active.FullFileName))
                    {
                        WatcherLog.Warn("Kein gespeichertes aktives Dokument zum Exportieren.");
                        return;
                    }
                    WatcherLog.Info("Manueller Export: " + active.FullFileName);
                    ExportDocument(active.FullFileName);
                }
            }
            catch (InvalidOperationException)
            {
                // Keine Konsole (z. B. versteckt gestartet) - Tasten werden ignoriert.
            }
            catch (Exception ex)
            {
                WatcherLog.Error("Taste", ex);
            }
        }

        // ------------------------------------------------------------------ Auswertung nach dem Speichern

        private static void ProcessPendingExports()
        {
            while (true)
            {
                string name;
                lock (PendingExports)
                {
                    if (PendingExports.Count == 0) return;
                    name = PendingExports.Dequeue();
                }
                ExportDocument(name);
            }
        }

        private static void ExportDocument(string fullName)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                Inv._Document doc = FindOpenDocument(fullName);
                if (doc == null)
                {
                    WatcherLog.Warn("Export: Dokument nicht mehr offen: " + fullName);
                    return;
                }

                var data = new Dictionary<string, object>();
                data["exportiertAm"] = DateTime.Now.ToString("s");
                data["inventorVersion"] = Safe(delegate { return _app.SoftwareVersion.DisplayVersion; });
                data["aktivesProjekt"] = Safe(delegate { return _app.DesignProjectManager.ActiveDesignProject.FullFileName; });
                data["datei"] = fullName;
                data["typ"] = Safe(delegate { return doc.DocumentType.ToString(); });
                data["gespeichertMit"] = Safe(delegate { return doc.SoftwareVersionSaved.DisplayVersion; });
                data["iProperties"] = ReadProps(doc);
                data["dateiInfo"] = DescribeFile(fullName);
                data["anzahlReferenzierteDokumente"] = Safe(delegate { return doc.AllReferencedDocuments.Count; });

                if (doc.DocumentType == Inv.DocumentTypeEnum.kAssemblyDocumentObject)
                {
                    data["stueckliste"] = ReadBom((Inv.AssemblyDocument)doc);
                }

                watch.Stop();
                data["dauerMs"] = watch.ElapsedMilliseconds;

                Directory.CreateDirectory(WatcherLog.LiveExportDir);
                string baseName = Path.GetFileNameWithoutExtension(fullName);
                foreach (char c in Path.GetInvalidFileNameChars()) baseName = baseName.Replace(c, '_');
                string file = Path.Combine(WatcherLog.LiveExportDir, baseName + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".json");
                File.WriteAllText(file, WE.Pdm.HiCad.Spike.Json.Serialize(data), new UTF8Encoding(false));
                WatcherLog.Info("Export nach Speichern OK (" + watch.ElapsedMilliseconds + " ms): " + file);
            }
            catch (Exception ex)
            {
                WatcherLog.Error("Export " + fullName, ex);
            }
        }

        private static Inv._Document FindOpenDocument(string fullName)
        {
            foreach (Inv._Document d in _app.Documents)
            {
                try { if (string.Equals(d.FullFileName, fullName, StringComparison.OrdinalIgnoreCase)) return d; } catch { }
            }
            return null;
        }

        private static Dictionary<string, object> ReadProps(Inv._Document doc)
        {
            var result = new Dictionary<string, object>();
            string[] wanted = { "Part Number", "Description", "Revision Number", "Stock Number", "Material", "Mass", "Designer", "Project" };
            try
            {
                Inv.PropertySet design = doc.PropertySets["Design Tracking Properties"];
                foreach (string name in wanted)
                {
                    try
                    {
                        object v = design[name].Value;
                        if (v != null && v.ToString().Trim().Length > 0) result[name] = v.ToString();
                    }
                    catch { }
                }
            }
            catch (Exception ex) { result["fehler"] = ex.Message; }

            var custom = new Dictionary<string, object>();
            try
            {
                foreach (Inv.Property p in doc.PropertySets["Inventor User Defined Properties"])
                {
                    try
                    {
                        object v = p.Value;
                        if (v != null && v.ToString().Trim().Length > 0) custom[p.Name] = v.ToString();
                    }
                    catch { }
                }
            }
            catch { }
            if (custom.Count > 0) result["_benutzerdefiniert"] = custom;
            return result;
        }

        private static object ReadBom(Inv.AssemblyDocument asm)
        {
            var result = new Dictionary<string, object>();
            try
            {
                Inv.BOM bom = asm.ComponentDefinition.BOM;
                result["strukturiertAktiv"] = bom.StructuredViewEnabled;
                if (!bom.StructuredViewEnabled)
                {
                    // Aktivieren wuerde das Dokument veraendern - der Beobachter laesst es bewusst.
                    result["hinweis"] = "Strukturierte Stueckliste in dieser Baugruppe nicht aktiviert.";
                    return result;
                }
                Inv.BOMView structured = null;
                foreach (Inv.BOMView v in bom.BOMViews)
                {
                    if (v.ViewType == Inv.BOMViewTypeEnum.kStructuredBOMViewType) structured = v;
                }
                if (structured == null) { result["hinweis"] = "Keine strukturierte Ansicht gefunden."; return result; }
                result["zeilen"] = ReadRows(structured.BOMRows, 0);
            }
            catch (Exception ex)
            {
                result["fehler"] = ex.Message;
            }
            return result;
        }

        private static List<object> ReadRows(Inv.BOMRowsEnumerator rows, int depth)
        {
            var list = new List<object>();
            foreach (Inv.BOMRow r in rows)
            {
                var row = new Dictionary<string, object>();
                row["pos"] = Safe(delegate { return r.ItemNumber; });
                row["menge"] = Safe(delegate { return r.ItemQuantity; });
                row["struktur"] = Safe(delegate { return r.BOMStructure.ToString(); });
                row["datei"] = Safe(delegate { return ((Inv._Document)r.ComponentDefinitions[1].Document).FullFileName; });
                row["sachnr"] = Safe(delegate
                {
                    var d = (Inv._Document)r.ComponentDefinitions[1].Document;
                    return d.PropertySets["Design Tracking Properties"]["Part Number"].Value;
                });
                if (depth < 20)
                {
                    try
                    {
                        if (r.ChildRows != null && r.ChildRows.Count > 0) row["kinder"] = ReadRows(r.ChildRows, depth + 1);
                    }
                    catch { }
                }
                list.Add(row);
            }
            return list;
        }

        private static Dictionary<string, object> DescribeFile(string path)
        {
            var d = new Dictionary<string, object>();
            d["pfad"] = path;
            if (!File.Exists(path)) { d["existiert"] = false; return d; }
            var info = new FileInfo(path);
            d["existiert"] = true;
            d["groesseBytes"] = info.Length;
            d["geaendertAm"] = info.LastWriteTime.ToString("s");
            try
            {
                using (var sha = SHA256.Create())
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    d["sha256"] = BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
                }
            }
            catch (Exception ex) { d["sha256"] = "FEHLER: " + ex.Message; }
            return d;
        }

        // ------------------------------------------------------------------ Hilfen

        private static string Timing(Inv.EventTimingEnum timing)
        {
            switch (timing)
            {
                case Inv.EventTimingEnum.kBefore: return "vorher";
                case Inv.EventTimingEnum.kAfter: return "nachher";
                case Inv.EventTimingEnum.kAbort: return "abgebrochen";
                default: return timing.ToString();
            }
        }

        private static string Ctx(Inv.NameValueMap context)
        {
            try
            {
                if (context == null || context.Count == 0) return "";
                var sb = new StringBuilder(" {");
                for (int i = 1; i <= context.Count; i++)
                {
                    string name = context.get_Name(i);
                    object value = null;
                    try { value = context.get_Value(name); } catch { }
                    if (i > 1) sb.Append(", ");
                    sb.Append(name).Append('=').Append(value == null ? "null" : value.ToString());
                }
                return sb.Append('}').ToString();
            }
            catch
            {
                return "";
            }
        }

        private static object Safe(Func<object> getter)
        {
            try { return getter(); }
            catch (Exception ex) { return "FEHLER: " + ex.Message; }
        }

        private static void Unhook()
        {
            try
            {
                if (_appEvents != null)
                {
                    _appEvents.OnOpenDocument -= OnOpenDocument;
                    _appEvents.OnNewDocument -= OnNewDocument;
                    _appEvents.OnActivateDocument -= OnActivateDocument;
                    _appEvents.OnSaveDocument -= OnSaveDocument;
                    _appEvents.OnCloseDocument -= OnCloseDocument;
                    _appEvents.OnQuit -= OnQuit;
                }
                if (_fileEvents != null) _fileEvents.OnFileResolution -= OnFileResolution;
                if (_uiEvents != null) _uiEvents.OnFileSaveAsDialog -= OnFileSaveAsDialog;
            }
            catch { }
        }

        private static void Pause()
        {
            try
            {
                Console.WriteLine("Taste druecken zum Beenden ...");
                Console.ReadKey(true);
            }
            catch { }
        }
    }
}
