using System;
using System.IO;
using System.Text;

namespace WE.Pdm.Inventor.Spike
{
    /// <summary>Protokoll in Konsole und Datei (%LOCALAPPDATA%\PdmWE\InventorSpike\watcher.log).</summary>
    internal static class WatcherLog
    {
        private static readonly object Sync = new object();

        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PdmWE", "InventorSpike");

        public static string LogFile { get { return Path.Combine(Dir, "watcher.log"); } }

        public static string LiveExportDir { get { return Path.Combine(Dir, "live"); } }

        public static void Info(string message) { Write("INFO  ", message, ConsoleColor.Gray); }

        public static void Event(string message) { Write("EREIG ", message, ConsoleColor.Cyan); }

        public static void Warn(string message) { Write("WARN  ", message, ConsoleColor.Yellow); }

        public static void Error(string where, Exception ex) { Write("FEHLER", where + ": " + ex.Message, ConsoleColor.Red); WriteFileOnly("        " + ex); }

        private static void Write(string level, string message, ConsoleColor color)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + level + " " + message;
            lock (Sync)
            {
                try
                {
                    ConsoleColor old = Console.ForegroundColor;
                    Console.ForegroundColor = color;
                    Console.WriteLine(line);
                    Console.ForegroundColor = old;
                }
                catch { }
                WriteFileOnly(line);
            }
        }

        private static void WriteFileOnly(string line)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(LogFile, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }
}
