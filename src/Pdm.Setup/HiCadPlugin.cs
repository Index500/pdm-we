using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Pdm.Setup;

/// <summary>
/// PDM-Plugin fuer HiCAD (E7): Dateien nach &lt;HiCAD&gt;\exe\Plugins\PdmWE, Eintrag in Plugins.config
/// (LocationType="Path", RelativePath="PdmWE"). Plugins.config wird nur zeilengenau geaendert und einmalig gesichert.
/// </summary>
public static class HiCadPlugin
{
    public const string Assembly = "Pdm.HiCad.dll";

    public const string Folder = "PdmWE";

    /// <summary>HiCAD-Installation (PDM_HICAD_DIR oder C:\HiCAD) mit exe\Plugins\Plugins.config, sonst null.</summary>
    public static string? FindHiCad()
    {
        var dir = Environment.GetEnvironmentVariable("PDM_HICAD_DIR") is { Length: > 0 } custom ? custom : @"C:\HiCAD";
        return File.Exists(ConfigPath(dir)) ? dir : null;
    }

    public static string ConfigPath(string hiCadDir) => Path.Combine(hiCadDir, "exe", "Plugins", "Plugins.config");

    public static string PluginDirectory(string hiCadDir) => Path.Combine(hiCadDir, "exe", "Plugins", Folder);

    public static bool HiCadRunning() =>
        Process.GetProcesses().Any(p => Regex.IsMatch(p.ProcessName, @"^HiCAD(\d{4})?$", RegexOptions.IgnoreCase));

    /// <summary>Eintrag setzen bzw. aktivieren (enabled=false: deaktivieren). Ergebnis ist gueltiges XML, sonst Ausnahme.</summary>
    public static string Register(string configText, bool enabled = true)
    {
        var entry = $"<Plugin Assembly=\"{Assembly}\" Enabled=\"{(enabled ? "yes" : "no")}\" LocationType=\"Path\" RelativePath=\"{Folder}\" />";
        var pattern = "<Plugin\\s+Assembly=\"" + Regex.Escape(Assembly) + "\"[^>]*/>";
        string result;
        if (Regex.IsMatch(configText, pattern)) result = Regex.Replace(configText, pattern, entry);
        else if (!enabled) result = configText;
        else
        {
            var idx = configText.LastIndexOf("</Plugins>", StringComparison.Ordinal);
            if (idx < 0) throw new InvalidOperationException("Plugins.config von HiCAD ist ungültig (</Plugins> fehlt).");
            result = configText.Insert(idx, "  <!-- PDM W+E -->\r\n  " + entry + "\r\n\r\n");
        }
        new XmlDocument().LoadXml(result);
        return result;
    }

    /// <summary>Plugins.config sichern (einmalig) und den Eintrag schreiben; Kodierung (BOM) bleibt erhalten.</summary>
    public static void WriteConfig(string hiCadDir, bool enabled)
    {
        var path = ConfigPath(hiCadDir);
        var backup = path + ".vor-pdm-we.bak";
        if (!File.Exists(backup)) File.Copy(path, backup);
        var bytes = File.ReadAllBytes(path);
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        File.WriteAllText(path, Register(File.ReadAllText(path), enabled), new UTF8Encoding(bom));
    }
}
