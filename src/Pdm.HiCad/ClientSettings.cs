using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Pdm.Contracts;

namespace Pdm.HiCad;

/// <summary>
/// Serveradresse und Arbeitsbereiche wie im Explorer: Umgebungsvariablen PDM_SERVER / PDM_WORKSPACES (Tests an Kopien),
/// sonst die vom Setup geschriebene client.json (ProgramData\PDM W+E).
/// </summary>
internal static class ClientSettings
{
    public static Uri ServerUri()
    {
        var value = Environment.GetEnvironmentVariable("PDM_SERVER") ?? FromConfig("Server") ?? "http://localhost:" + PdmPaths.DefaultPort + "/";
        return new Uri(value.EndsWith("/", StringComparison.Ordinal) ? value : value + "/");
    }

    public static IReadOnlyList<string> WorkspaceRoots()
    {
        var env = Environment.GetEnvironmentVariable("PDM_WORKSPACES");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return env!.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(Directory.Exists).ToList();
        }
        try
        {
            if (!File.Exists(PdmPaths.ClientConfigFile)) return Array.Empty<string>();
            using var doc = JsonDocument.Parse(File.ReadAllText(PdmPaths.ClientConfigFile));
            return doc.RootElement.TryGetProperty("Workspaces", out var w) && w.ValueKind == JsonValueKind.Array
                ? w.EnumerateArray().Select(e => e.GetString()).Where(s => !string.IsNullOrWhiteSpace(s) && Directory.Exists(s)).Select(s => s!).ToList()
                : (IReadOnlyList<string>)Array.Empty<string>();
        }
        catch (Exception ex)
        {
            PluginLog.Error("client.json lesen", ex);
            return Array.Empty<string>();
        }
    }

    /// <summary>Freigegebene Ableitungen zusaetzlich in den Auftragsordner (Entscheidung 5, client.json "CopyToOrderFolder", Standard ja).</summary>
    public static bool CopyToOrderFolder()
    {
        try
        {
            if (!File.Exists(PdmPaths.ClientConfigFile)) return true;
            using var doc = JsonDocument.Parse(File.ReadAllText(PdmPaths.ClientConfigFile));
            return !doc.RootElement.TryGetProperty("CopyToOrderFolder", out var v) || v.ValueKind != JsonValueKind.False;
        }
        catch (Exception) { return true; }
    }

    /// <summary>Ableitungen ohne Klick (E7c): Leerlauf, nach dem das Plugin wartende Auftraege selbst abarbeitet (0 = aus).</summary>
    public static TimeSpan AutoDeriveIdle()
    {
        double? minutes = null;
        try
        {
            if (File.Exists(PdmPaths.ClientConfigFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(PdmPaths.ClientConfigFile));
                if (doc.RootElement.TryGetProperty("HiCadAutoDeriveMinutes", out var v))
                {
                    if (v.ValueKind == JsonValueKind.Number) minutes = v.GetDouble();
                    else if (v.ValueKind == JsonValueKind.False) minutes = 0;
                }
            }
        }
        catch (Exception ex) { PluginLog.Error("client.json lesen", ex); }
        return Pdm.Derivatives.AutoDerivePolicy.ParseIdle(Environment.GetEnvironmentVariable("PDM_HICAD_AUTO_IDLE_SECONDS"), minutes);
    }

    /// <summary>Map fuer den Schriftkopf: PDM_HICAD_TITLEBLOCK_MAP, sonst die Standard-Map der HiCAD-Installation.</summary>
    public static string TitleBlockMap()
    {
        var env = Environment.GetEnvironmentVariable("PDM_HICAD_TITLEBLOCK_MAP");
        if (!string.IsNullOrWhiteSpace(env)) return env!;
        var exe = AppDomain.CurrentDomain.BaseDirectory;     // ...\HiCAD\exe\
        return Path.GetFullPath(Path.Combine(exe, "..", "sys", "SchrFe_ausAttr.dat"));
    }

    /// <summary>
    /// Map fuer das Ausfuellen durch das PDM: Kopie der HiCAD-Map, die den Massstab aus <c>PDM_MASSSTAB</c> liest
    /// (<see cref="Pdm.Contracts.HiCadTitleBlockMap"/>). Die HiCAD-Datei bleibt unveraendert; bei Fehlern die Original-Map.
    /// </summary>
    public static string TitleBlockMapForPdm()
    {
        var source = TitleBlockMap();
        if (!File.Exists(source)) return source;
        try
        {
            var target = Path.Combine(PluginLog.Dir, "SchrFe_PDM.dat");
            if (!File.Exists(target) || File.GetLastWriteTimeUtc(target) < File.GetLastWriteTimeUtc(source))
            {
                Directory.CreateDirectory(PluginLog.Dir);
                var encoding = System.Text.Encoding.Default;     // HiCAD-Maps sind ANSI
                File.WriteAllText(target, Pdm.Contracts.HiCadTitleBlockMap.WithPdmScale(File.ReadAllText(source, encoding)), encoding);
            }
            return target;
        }
        catch (Exception ex)
        {
            PluginLog.Error("Map für den Plankopf", ex);
            return source;
        }
    }

    /// <summary>
    /// Logo fuer den Plankopf in PDFs (HiCAD exportiert das Bitmap-Logo nicht): PDM_PLOT_LOGO, client.json "PlotLogo"
    /// (Pfad zur PNG), sonst "plankopf-logo.png" neben client.json; null = kein Logo. Lage und Groesse: W+E-Plankopf.
    /// </summary>
    public static Pdm.Derivatives.PlotLogo? PlotLogo()
    {
        var file = Environment.GetEnvironmentVariable("PDM_PLOT_LOGO") ?? FromConfig("PlotLogo")
                   ?? Path.Combine(Path.GetDirectoryName(PdmPaths.ClientConfigFile)!, "plankopf-logo.png");
        return File.Exists(file) ? new Pdm.Derivatives.PlotLogo(Path.GetFullPath(file)) : null;
    }

    private static string? FromConfig(string property)
    {
        try
        {
            if (!File.Exists(PdmPaths.ClientConfigFile)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(PdmPaths.ClientConfigFile));
            return doc.RootElement.TryGetProperty(property, out var s) && s.GetString() is { Length: > 0 } v ? v : null;
        }
        catch (Exception ex)
        {
            PluginLog.Error("client.json lesen", ex);
            return null;
        }
    }
}
