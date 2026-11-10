using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Windows;

namespace Pdm.Setup;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SetupCommandLine cmd;
        try
        {
            cmd = SetupCommandLine.Parse(e.Args);
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message, "PDM W+E Setup", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(2);
            return;
        }

        // Echte Installation braucht Administratorrechte: einmal mit UAC-Abfrage neu starten.
        if (!cmd.Options.Sandbox && !IsAdministrator())
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, string.Join(' ', e.Args.Select(Quote))) { UseShellExecute = true, Verb = "runas" });
                Shutdown(0);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                MessageBox.Show("Für die Installation sind Administratorrechte nötig.", "PDM W+E Setup", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
            }
            return;
        }

        if (cmd.Quiet)
        {
            Shutdown(await RunQuietAsync(cmd));
            return;
        }

        var window = new MainWindow(cmd);
        window.Closed += (_, _) => Shutdown(window.ExitCode);
        window.Show();
    }

    /// <summary>Ohne Oberflaeche: Protokoll in /log=..., Rueckgabewert 0 = ok, 1 = Fehler.</summary>
    private static async Task<int> RunQuietAsync(SetupCommandLine cmd)
    {
        var log = new StringBuilder();
        void Log(string line) => log.AppendLine($"{DateTime.Now:HH:mm:ss} {line}");
        var code = 0;
        try
        {
            ISystemActions sys = cmd.Options.Sandbox ? new SandboxSystem(Log) : new WindowsSystem(Log);
            var existing = sys.FindInstalled();
            if (existing is not null)
            {
                var o = Installer.FromInstalled(existing);
                await new Installer(o, sys, Log, cmd.PayloadFile).UpdateAsync(existing, CancellationToken.None);
            }
            else
            {
                await new Installer(cmd.Options, sys, Log, cmd.PayloadFile).InstallAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            Log("FEHLER: " + ex.Message);
            code = 1;
        }
        var file = cmd.LogFile ?? Path.Combine(cmd.Options.LogDirectory, $"setup-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            await File.WriteAllTextAsync(file, log.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (IOException) { }
        return code;
    }

    public static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string Quote(string arg) => arg.Contains(' ') && !arg.Contains('"') ? $"\"{arg}\"" : arg;
}
