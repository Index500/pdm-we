using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ISD.CAD.Contexts;
using ISD.CAD.Data;
using ISD.CAD.IO;
using ISD.CAD.Steel.Drawings;
using ISD.CAD.Views;

namespace WE.Pdm.HiCad.Spike
{
    /// <summary>
    /// Spike S1 zu Erweiterung E7: Blaetter einer Szene, Blattattribute, Schriftkopf je Blatt, Export je Blatt.
    /// Laeuft nur auf Szenen, deren Pfad "\scratchpad\" enthaelt (Kopien), damit kein Original veraendert wird.
    /// </summary>
    internal static class SheetProbe
    {
        /// <summary>Planinhalt, Index und Datum (Map SchrFe_ausAttr.dat).</summary>
        internal static readonly string[] Interesting = { "_SZNATTRS04", "_SZNATTRS35", "_SZNATTRS34", "_SZNATTRS02", "_SZNATTRS05", "_SZNATTRS33" };

        internal static void List(UnconstrainedContext ctx)
        {
            Scene scene = ctx.ActiveScene;
            if (scene == null) { SpikeLog.Warn("Blaetter: keine aktive Szene."); return; }
            var data = new Dictionary<string, object>();
            data["szene"] = scene.Name;
            data["szenenattribute"] = Dump(scene.AttributeSet);
            var sheets = new List<object>();
            DrawingSheet active = scene.ActiveDrawingSheet;
            foreach (DrawingSheet sheet in scene.DrawingSheets)
            {
                var s = new Dictionary<string, object>();
                s["id"] = sheet.Id;
                s["nummer"] = sheet.Number;
                s["index"] = sheet.Index;
                s["name"] = sheet.Name;
                s["bereich"] = sheet.IsSheetArea;
                s["aktiv"] = active != null && active.Id == sheet.Id;
                s["attribute"] = Dump(sheet.AttributeSet);
                sheets.Add(s);
                SpikeLog.Info("Blatt Id=" + sheet.Id + " Nr=" + sheet.Number + " Name='" + sheet.Name + "' Bereich=" + sheet.IsSheetArea +
                              " Attribute=" + Count(sheet.AttributeSet) + " " + Short(sheet.AttributeSet));
            }
            data["blaetter"] = sheets;
            try
            {
                var infos = new List<object>();
                foreach (DrawingSheetInfo i in ctx.GetDrawingSheetInfos(scene.Name))
                {
                    infos.Add(i.Id + "/" + i.Number + "/" + i.Name + "/" + i.IsSheetArea);
                }
                data["dateiInfos"] = infos;
                SpikeLog.Info("GetDrawingSheetInfos (aus Datei, ohne Laden): " + string.Join(" | ", infos.ConvertAll(o => (string)o).ToArray()));
            }
            catch (Exception ex) { SpikeLog.Error("GetDrawingSheetInfos", ex); }
            SpikeLog.Info("Szene '" + scene.Name + "': " + sheets.Count + " Blaetter, Szenenattribute " + Count(scene.AttributeSet) + " " + Short(scene.AttributeSet));
            Write(scene, "blaetter", data);
        }

        /// <summary>Je Blatt eigenen Planinhalt/Index setzen und den Schriftkopf dieses Blatts neu ausfuellen.</summary>
        internal static void WriteAndFill(UnconstrainedContext ctx)
        {
            Scene scene = ctx.ActiveScene;
            if (!IsCopy(scene)) return;
            DrawingSheet before = scene.ActiveDrawingSheet;
            int n = 0;
            // eigene Map (Attribut -> Text im Schriftkopf SCHRIFE), aenderbar ohne Neubau
            string map = Path.Combine(SpikeLog.Dir, "PDM_Schriftkopf.dat");
            if (!File.Exists(map)) map = @"C:\HiCAD\sys\SchrFe_ausAttr.dat";
            SpikeLog.Info("Map: " + map);
            AttributeSet sceneSet = scene.AttributeSet;
            foreach (DrawingSheet sheet in scene.DrawingSheets)
            {
                if (string.IsNullOrEmpty(sheet.Name)) continue;     // Id 1/2 ohne Namen = Modellbereich/Grundblatt
                n++;
                string planinhalt = "PDM-Test Blatt " + sheet.Name + " (" + DateTime.Now.ToString("HH:mm:ss") + ")";
                string index = n.ToString("000");
                AttributeSet set = sheet.AttributeSet;
                set.SetValue<string>("_SZNATTRS04", planinhalt);
                set.SetValue<string>("_SZNATTRS35", index);
                set.SetValue<string>("PDM_DOKNR", "26001-" + sheet.Name);
                set.SetValue<string>("PDM_PROJEKT", "26001");
                set.SetValue<string>("PDM_BEARB", "PDM");
                set.SetValue<string>("PDM_DATUM", DateTime.Now.ToString("dd.MM.yyyy"));
                string back = sheet.AttributeSet.GetValue<string>("_SZNATTRS04");
                SpikeLog.Info("Blatt " + sheet.Name + ": Blattattribute _SZNATTRS04='" + planinhalt + "', _SZNATTRS35='" + index + "' -> frisch gelesen '" + back + "' " +
                              (back == planinhalt ? "(wirkt direkt)" : "(KOPIE - Schreiben wirkt nicht)"));
                // Variante B (ab dem 3. Blatt): Werte zusaetzlich als Szenenattribute, denn die Map liest evtl. nur diese
                bool variantB = n >= 3;
                if (variantB)
                {
                    sceneSet.SetValue<string>("_SZNATTRS04", planinhalt);
                    sceneSet.SetValue<string>("_SZNATTRS35", index);
                    sceneSet.SetValue<string>("PDM_DOKNR", "26001-" + sheet.Name);
                }
                try
                {
                    TitleBlock.Fillout(map, null, sheet);
                    SpikeLog.Info("  TitleBlock.Fillout(map, null, Blatt " + sheet.Name + ") OK, Variante " + (variantB ? "B (Szenen- + Blattattribute)" : "A (nur Blattattribute)"));
                }
                catch (Exception ex) { SpikeLog.Error("  TitleBlock.Fillout Blatt " + sheet.Name, ex); }
            }
            if (before != null) { try { before.Activate(); } catch (Exception) { } }
            SpikeLog.Info("Schreibtest Blaetter: " + n + " Blaetter, Szene geaendert=" + scene.Modified + ". Schriftkoepfe bitte in HiCAD ansehen.");
            List(ctx);
        }

        /// <summary>Kandidaten fuer Textnamen im Schriftkopf (schrfeld.dat, SchrFe_ausAttr.dat, mtd_titleblock.dat und Ueblich).</summary>
        internal static readonly string[] Candidates =
        {
            "BENENNUNG", "HEL_DOKUNUMMER", "HEL_BLATT", "HEL_PROJNUMMER", "HEL_GUELTIG", "HEL_USER", "GEPRUFT_DAT", "GEPRUFT_NAM",
            "NORM_DAT", "NORM_NAM", "MASSTAB1", "GEWICHT", "ZNRURSPRUNG", "ERSATZFUER", "ERSATZDURCH", "HEL_DATEINAME",
            "HEL_INDEX[1:8]", "INDEXNAME[1:8]", "INDEXDATUM[1:8]", "INDEXTEXT[1:8]", "SACHNUMMER",
            "Planinhalt", "Bauabschnitt", "Projektnr", "Masstab1", "Beschichtung", "Werkstoff", "Baustellenadresse", "Baustellenort",
            "Bauherr", "Bstr", "Bort", "Btel", "BA", "BAstr", "BAort", "BAtel", "Planersteller", "Datum", "Index", "Planformat",
            "IndexA1", "IndexA2", "IndexA3", "IndexA4", "IndexB1", "IndexB2", "IndexB3", "IndexB4", "IndexC1", "IndexC2", "IndexC3", "IndexC4",
            "BENENNUNG1", "BENENNUNG2", "KUNDE", "PROJEKT", "AUFTRAG", "ZEICHNUNGSNUMMER", "ZEICHNUNGSNR", "BLATT", "BLATTANZAHL",
            "ERSTELLER", "BEARBEITER", "GEPRUEFT", "FREIGABE", "MASSSTAB", "FORMAT", "WERKSTOFF", "OBERFLAECHE", "TOLERANZ", "REVISION"
        };

        /// <summary>
        /// Schreibt in den Schriftkopf des aktiven Blatts je Kandidat dessen eigenen Namen. Felder, die danach etwas zeigen,
        /// heissen so. Zusaetzliche Namen aus probe_names.txt im Protokollordner. Nur Kopien; Szenenattribute werden danach entfernt.
        /// </summary>
        internal static void ProbeFieldNames(UnconstrainedContext ctx)
        {
            Scene scene = ctx.ActiveScene;
            if (!IsCopy(scene)) return;
            DrawingSheet sheet = scene.ActiveDrawingSheet;
            if (sheet == null || string.IsNullOrEmpty(sheet.Name)) { SpikeLog.Warn("Probe: bitte zuerst ein Zeichnungsblatt aktivieren."); return; }
            var names = new List<string>(Candidates);
            string extra = Path.Combine(SpikeLog.Dir, "probe_names.txt");
            if (File.Exists(extra))
            {
                foreach (string line in File.ReadAllLines(extra)) { if (line.Trim().Length > 0 && !names.Contains(line.Trim())) names.Add(line.Trim()); }
            }
            var map = new StringBuilder("#  PDM W+E Feldnamen-Probe\r\n");
            AttributeSet set = scene.AttributeSet;
            for (int i = 0; i < names.Count; i++)
            {
                string attr = "_PDMP" + i.ToString("000");
                map.Append("  1  s     ").Append(attr).Append("   ").Append(names[i]).Append("\r\n");
                set.SetValue<string>(attr, names[i]);
            }
            string mapFile = Path.Combine(SpikeLog.Dir, "probe_map.dat");
            File.WriteAllText(mapFile, map.ToString(), Encoding.Default);
            try
            {
                TitleBlock.Fillout(mapFile, null, sheet);
                SpikeLog.Info("Probe: " + names.Count + " Kandidaten in den Schriftkopf von Blatt " + sheet.Name + " geschrieben. Sichtbare Texte = gueltige Feldnamen.");
            }
            catch (Exception ex) { SpikeLog.Error("Probe Fillout", ex); }
            finally
            {
                for (int i = 0; i < names.Count; i++) set.Remove("_PDMP" + i.ToString("000"));
            }
        }

        /// <summary>
        /// Aktueller Plankopf (Stand 2026, z. B. BV TAXI NAGEL): Szenenattribute _SZNATTRS.. ueber SchrFe_ausAttr.dat.
        /// Setzt Planinhalt, Index und die erste Indexzeile (IndexA1..A4) und fuellt den Schriftkopf des aktiven Blatts.
        /// </summary>
        internal static void PlanHeadTest(UnconstrainedContext ctx)
        {
            Scene scene = ctx.ActiveScene;
            if (!IsCopy(scene)) return;
            DrawingSheet sheet = scene.ActiveDrawingSheet;
            AttributeSet set = scene.AttributeSet;
            string stamp = DateTime.Now.ToString("HH:mm:ss");
            var values = new Dictionary<string, string>
            {
                { "_SZNATTRS04", "PDM-Test Planinhalt " + stamp },
                { "_SZNATTRS35", "03" },
                { "_SZNATTRS37", "A1-03" },
                { "_SZNATTRS38", "A2-" + DateTime.Now.ToString("dd.MM.yyyy") },
                { "_SZNATTRS39", "A3-PDM-Test Aenderung" },
                { "_SZNATTRS40", "A4-MW" },
                { "_SZNATTRS41", "B1" },
                { "_SZNATTRS45", "C1" },
            };
            foreach (KeyValuePair<string, string> kv in values) set.SetValue<string>(kv.Key, kv.Value);
            try
            {
                TitleBlock.Fillout(@"C:\HiCAD\sys\SchrFe_ausAttr.dat", null, sheet);
                SpikeLog.Info("Plankopf-Test: Fillout(SchrFe_ausAttr.dat, null, Blatt Id " + (sheet == null ? "?" : sheet.Id.ToString()) + ") OK, Planinhalt '" + values["_SZNATTRS04"] + "'");
            }
            catch (Exception ex) { SpikeLog.Error("Plankopf-Test", ex); }
        }

        /// <summary>DWG und DXF je Blatt sowie STEP der Szene in den Spike-Exportordner.</summary>
        internal static void Export(UnconstrainedContext ctx)
        {
            Scene scene = ctx.ActiveScene;
            if (!IsCopy(scene)) return;
            string dir = Path.Combine(SpikeLog.ExportDir, "e7");
            Directory.CreateDirectory(dir);
            string baseName = Path.GetFileNameWithoutExtension(scene.Name);
            foreach (DrawingSheet sheet in scene.DrawingSheets)
            {
                if (string.IsNullOrEmpty(sheet.Name)) continue;
                foreach (string ext in new[] { ".dwg", ".dxf" })
                {
                    string file = Path.Combine(dir, baseName + "_Blatt" + sheet.Name + ext);
                    Timed("Export " + Path.GetFileName(file), file, delegate
                    {
                        var settings = new DXFDWGSettings();
                        settings.DrawingSheet = sheet;
                        FileIO.Save(file, settings);
                    });
                }
            }
            string step = Path.Combine(dir, baseName + ".stp");
            Timed("Export STEP", step, delegate { FileIO.Save(step, new StepExportSettings()); });
        }

        private static void Timed(string label, string file, Action action)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (File.Exists(file)) File.Delete(file);
                action();
                SpikeLog.Info(label + ": " + (File.Exists(file) ? new FileInfo(file).Length + " Bytes" : "KEINE DATEI") + ", " + sw.ElapsedMilliseconds + " ms -> " + file);
            }
            catch (Exception ex) { SpikeLog.Error(label, ex); }
        }

        private static bool IsCopy(Scene scene)
        {
            if (scene == null) { SpikeLog.Warn("Keine aktive Szene."); return false; }
            if ((scene.Name ?? "").IndexOf("\\scratchpad\\", StringComparison.OrdinalIgnoreCase) < 0)
            {
                SpikeLog.Warn("Abgebrochen: '" + scene.Name + "' ist keine Kopie im Scratchpad. Der Spike schreibt nur in Kopien.");
                return false;
            }
            return true;
        }

        private static Dictionary<string, object> Dump(AttributeSet set)
        {
            var d = new Dictionary<string, object>();
            if (set == null) return d;
            foreach (Attrib a in set)
            {
                object v;
                try { v = a.Value == null ? null : a.Value.ToString(); } catch (Exception ex) { v = "FEHLER: " + ex.Message; }
                d[a.Name] = v;
            }
            return d;
        }

        private static int Count(AttributeSet set) { return set == null ? 0 : set.Count; }

        private static string Short(AttributeSet set)
        {
            if (set == null) return "";
            var sb = new StringBuilder();
            foreach (string name in Interesting)
            {
                Attrib a = set.Find(name);
                if (a != null) sb.Append(name).Append("='").Append(a.Value).Append("' ");
            }
            return sb.ToString();
        }

        private static void Write(Scene scene, string what, Dictionary<string, object> data)
        {
            Directory.CreateDirectory(SpikeLog.ExportDir);
            string file = Path.Combine(SpikeLog.ExportDir, Path.GetFileNameWithoutExtension(scene.Name) + "_" + what + "_" + DateTime.Now.ToString("HHmmss") + ".json");
            File.WriteAllText(file, Json.Serialize(data), new UTF8Encoding(false));
            SpikeLog.Info("-> " + file);
        }
    }
}
