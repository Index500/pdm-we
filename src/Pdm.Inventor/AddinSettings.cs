using System.IO;
using System.Text.Json;
using Pdm.Contracts;

namespace Pdm.Inventor;

/// <summary>Serveradresse wie im Explorer: PDM_SERVER, sonst client.json (ProgramData\PDM W+E), sonst localhost.</summary>
internal static class AddinSettings
{
    public static Uri ServerUri()
    {
        var value = Environment.GetEnvironmentVariable("PDM_SERVER") ?? FromConfig("Server") ?? "http://localhost:" + PdmPaths.DefaultPort + "/";
        return new Uri(value.EndsWith('/') ? value : value + "/");
    }

    private static string? FromConfig(string key)
    {
        try
        {
            if (!File.Exists(PdmPaths.ClientConfigFile)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(PdmPaths.ClientConfigFile));
            return doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
        }
        catch (Exception ex)
        {
            AddinLog.Error("client.json lesen", ex);
            return null;
        }
    }
}
