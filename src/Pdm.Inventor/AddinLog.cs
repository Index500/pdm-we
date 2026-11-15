using System.IO;
using System.Text;

namespace Pdm.Inventor;

/// <summary>Protokoll des Add-ins: %LOCALAPPDATA%\PdmWE\Inventor\pdm-inventor.log.</summary>
internal static class AddinLog
{
    private static readonly object Sync = new();

    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PdmWE", "Inventor");

    public static string File => Path.Combine(Dir, "pdm-inventor.log");

    public static void Info(string message) => Write("INFO ", message);

    public static void Error(string context, Exception ex) => Write("ERROR", context + ": " + ex);

    private static void Write(string level, string message)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(Dir);
                var info = new FileInfo(File);
                if (info.Exists && info.Length > 4 * 1024 * 1024) info.MoveTo(File + "." + DateTime.Now.ToString("yyyyMMddHHmmss") + ".old");
                System.IO.File.AppendAllText(File, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + level + " " + message + Environment.NewLine,
                    Encoding.UTF8);
            }
        }
        catch (Exception)
        {
            // Protokoll darf Inventor nie stoeren
        }
    }
}
