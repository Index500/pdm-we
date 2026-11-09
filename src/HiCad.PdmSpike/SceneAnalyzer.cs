using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using ISD.CAD.Contexts;
using ISD.CAD.Data;

namespace WE.Pdm.HiCad.Spike
{
    /// <summary>
    /// Liest aus der aktiven HiCAD-Szene alles, was ein PDM beim Einchecken braeuchte:
    /// Szenendatei, Teilestruktur, Attribute, referenzierte Teile (.KRA) inkl. Datei-Hashes.
    /// Jeder Zugriff ist einzeln abgesichert, damit ein unbekanntes API-Verhalten
    /// nicht den ganzen Export abbricht, sondern als "FEHLER: ..." im Ergebnis landet.
    /// </summary>
    internal sealed class SceneAnalyzer
    {
        private const int MaxDepth = 64;

        private int _nodeCount;
        private int _referencedNodeCount;
        private int _attributeCount;
        private readonly Dictionary<string, object> _externalFiles =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public int NodeCount { get { return _nodeCount; } }
        public int ExternalFileCount { get { return _externalFiles.Count; } }

        public Dictionary<string, object> Analyze(Scene scene, UnconstrainedContext ctx)
        {
            var watch = Stopwatch.StartNew();
            var root = new Dictionary<string, object>();

            root["exportiertAm"] = DateTime.Now.ToString("s");
            root["rechner"] = Environment.MachineName;
            root["benutzer"] = Environment.UserName;
            root["hicadVersion"] = Safe(delegate { return ctx.Version; });
            root["kontextVersion"] = Safe(delegate { return ctx.ContextVersion; });
            root["szeneDatei"] = Safe(delegate { return scene.Name; });
            root["szeneGeaendert"] = Safe(delegate { return scene.Modified; });
            root["anzahlZeichnungsblaetter"] = Safe(delegate { return scene.DrawingSheets == null ? 0 : scene.DrawingSheets.Length; });
            root["datei"] = Safe(delegate { return DescribeFile(scene.Name); });
            root["szenenAttribute"] = Safe(delegate { return ReadAttributes(scene.AttributeSet); });

            var structure = new List<object>();
            try
            {
                foreach (Node node in scene.MainNodes)
                {
                    structure.Add(ReadNode(node, 0));
                }
            }
            catch (Exception ex)
            {
                structure.Add("FEHLER beim Durchlaufen von MainNodes: " + ex.Message);
            }
            root["struktur"] = structure;

            var files = new List<object>(_externalFiles.Values);
            root["referenzierteDateien"] = files;

            watch.Stop();
            var stats = new Dictionary<string, object>();
            stats["knoten"] = _nodeCount;
            stats["referenzierteKnoten"] = _referencedNodeCount;
            stats["externeReferenzDateien"] = _externalFiles.Count;
            stats["attribute"] = _attributeCount;
            stats["dauerMs"] = watch.ElapsedMilliseconds;
            root["statistik"] = stats;

            return root;
        }

        private Dictionary<string, object> ReadNode(Node node, int depth)
        {
            _nodeCount++;
            var d = new Dictionary<string, object>();
            d["name"] = Safe(delegate { return node.Name; });
            d["anzeigename"] = Safe(delegate { return node.DisplayName; });
            d["typ"] = Safe(delegate { return node.Type.ToString(); });
            d["uid"] = Safe(delegate { return node.UID; });
            d["stuecklistenrelevant"] = Safe(delegate { return node.IsPartsListRelevant; });
            d["bomRelevanz"] = Safe(delegate
            {
                var state = node.BomRelevanceState;
                return state.HasValue ? state.Value.ToString() : null;
            });
            d["positionsnummer"] = Safe(delegate { return node.Properties == null ? (object)null : node.Properties.ItemNumber; });
            d["normteil"] = Safe(delegate { return node.IsStandardPart; });
            d["geaendert"] = Safe(delegate { return node.Modified; });
            d["attribute"] = Safe(delegate { return ReadAttributes(node.AttributeSet); });
            d["referenz"] = Safe(delegate { return ReadReference(node); });

            var children = new List<object>();
            if (depth < MaxDepth)
            {
                try
                {
                    foreach (Node child in node.SubNodes)
                    {
                        children.Add(ReadNode(child, depth + 1));
                    }
                }
                catch (Exception ex)
                {
                    children.Add("FEHLER beim Durchlaufen von SubNodes: " + ex.Message);
                }
            }
            else
            {
                children.Add("ABGEBROCHEN: maximale Tiefe erreicht");
            }

            if (children.Count > 0) d["kinder"] = children;
            return d;
        }

        private object ReadReference(Node node)
        {
            PartReference reference = node.Reference;
            if (reference == null) return null;

            _referencedNodeCount++;
            var r = new Dictionary<string, object>();
            string location = null;
            try { location = reference.Location; } catch (Exception ex) { r["fehler"] = ex.Message; }

            r["name"] = Safe(delegate { return reference.Name; });
            r["ort"] = location;
            r["extern"] = !string.IsNullOrEmpty(location);
            r["id"] = Safe(delegate { return reference.Id; });
            r["treeId"] = Safe(delegate { return reference.TreeId; });
            r["version"] = Safe(delegate { return reference.VersionNumber; });
            r["gespeicherteVersion"] = Safe(delegate
            {
                var v = reference.SavedVersionNumber;
                return v.HasValue ? (object)v.Value : null;
            });

            if (!string.IsNullOrEmpty(location) && !_externalFiles.ContainsKey(location))
            {
                _externalFiles[location] = Safe(delegate { return DescribeFile(location); });
            }
            return r;
        }

        private Dictionary<string, object> ReadAttributes(AttributeSet set)
        {
            var d = new Dictionary<string, object>();
            if (set == null) return d;

            foreach (Attrib attrib in set)
            {
                _attributeCount++;
                string name = "?";
                try { name = attrib.Name ?? "?"; } catch { }

                object value;
                try
                {
                    object raw = attrib.Value;
                    var subSet = raw as AttributeSet;
                    value = subSet != null ? (object)ReadAttributes(subSet) : ToJsonValue(raw);
                }
                catch (Exception ex)
                {
                    value = "FEHLER: " + ex.Message;
                }

                // Doppelte Namen nicht verschlucken
                string key = name;
                int n = 2;
                while (d.ContainsKey(key)) key = name + "#" + n++;
                d[key] = value;
            }
            return d;
        }

        internal static Dictionary<string, object> DescribeFile(string path)
        {
            var d = new Dictionary<string, object>();
            d["pfad"] = path;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                d["existiert"] = false;
                return d;
            }

            var info = new FileInfo(path);
            d["existiert"] = true;
            d["groesseBytes"] = info.Length;
            d["geaendertAm"] = info.LastWriteTime.ToString("s");
            d["schreibgeschuetzt"] = info.IsReadOnly;
            d["sha256"] = Sha256(path);
            return d;
        }

        private static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                byte[] hash = sha.ComputeHash(stream);
                return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
        }

        private static object ToJsonValue(object raw)
        {
            if (raw == null) return null;
            if (raw is string || raw is bool || raw is int || raw is long || raw is double || raw is float || raw is decimal || raw is short)
                return raw;
            return raw.ToString();
        }

        private static object Safe(Func<object> getter)
        {
            try
            {
                return getter();
            }
            catch (Exception ex)
            {
                return "FEHLER: " + ex.GetType().Name + ": " + ex.Message;
            }
        }
    }
}
