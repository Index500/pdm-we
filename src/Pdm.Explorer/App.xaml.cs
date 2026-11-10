using System.IO;
using System.Text.Json;
using System.Windows;
using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Explorer;

public partial class App : Application
{
    /// <summary>
    /// Serveradresse: Kommandozeile "--server=http://...", Umgebungsvariable PDM_SERVER, sonst die vom Setup
    /// geschriebene client.json (ProgramData), sonst der lokale Entwicklungsserver.
    /// </summary>
    private static Uri ServerUri(string[] args)
    {
        var fromArgs = args.FirstOrDefault(a => a.StartsWith("--server=", StringComparison.OrdinalIgnoreCase))?["--server=".Length..];
        var value = fromArgs ?? Environment.GetEnvironmentVariable("PDM_SERVER") ?? FromClientConfig() ?? "http://localhost:5189/";
        return new Uri(value.EndsWith('/') ? value : value + "/");
    }

    private static string? FromClientConfig()
    {
        try
        {
            if (!File.Exists(PdmPaths.ClientConfigFile)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(PdmPaths.ClientConfigFile));
            return doc.RootElement.TryGetProperty("Server", out var s) && s.GetString() is { Length: > 0 } url ? url : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var server = ServerUri(e.Args);
        var viewModel = new MainViewModel(PdmClient.CreateWithWindowsLogin(server), server);
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        viewModel.StartCommand.Execute(null);
    }
}
