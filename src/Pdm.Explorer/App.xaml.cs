using System.Windows;
using Pdm.Client;

namespace Pdm.Explorer;

public partial class App : Application
{
    /// <summary>
    /// Serveradresse: Kommandozeile "--server=http://..." oder Umgebungsvariable PDM_SERVER,
    /// sonst der lokale Entwicklungsserver.
    /// </summary>
    private static Uri ServerUri(string[] args)
    {
        var fromArgs = args.FirstOrDefault(a => a.StartsWith("--server=", StringComparison.OrdinalIgnoreCase))?["--server=".Length..];
        var value = fromArgs ?? Environment.GetEnvironmentVariable("PDM_SERVER") ?? "http://localhost:5189/";
        return new Uri(value.EndsWith('/') ? value : value + "/");
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var server = ServerUri(e.Args);
        var viewModel = new MainViewModel(PdmClient.CreateWithWindowsLogin(server), server);
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        viewModel.SearchCommand.Execute(null);
    }
}
