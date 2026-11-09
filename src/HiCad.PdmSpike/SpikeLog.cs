using System;
using System.IO;
using System.Text;

namespace WE.Pdm.HiCad.Spike
{
    /// <summary>
    /// Einfaches Protokoll in Datei + Ereignis fuer die Oberflaeche.
    /// Schreibt nach %LOCALAPPDATA%\PdmWE\HiCadSpike\spike.log, damit Ergebnisse
    /// auch dann vorliegen, wenn die Plugin-Oberflaeche in HiCAD nicht sichtbar ist.
    /// </summary>
    internal static class SpikeLog
    {
        private static readonly object Sync = new object();

        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PdmWE", "HiCadSpike");

        public static string LogFile
        {
            get { return Path.Combine(Dir, "spike.log"); }
        }

        public static string ExportDir
        {
            get { return Path.Combine(Dir, "exports"); }
        }

        public static event Action<string> Written;

        public static void Info(string message)
        {
            Write("INFO  ", message);
        }

        public static void Warn(string message)
        {
            Write("WARN  ", message);
        }

        public static void Error(string where, Exception ex)
        {
            Write("FEHLER", where + ": " + ex);
        }

        private static void Write(string level, string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + level + " " + message;
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(Dir);
                    File.AppendAllText(LogFile, line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch
            {
                // Protokollieren darf HiCAD niemals stoeren.
            }

            Action<string> handler = Written;
            if (handler != null)
            {
                try { handler(line); } catch { }
            }
        }
    }
}
