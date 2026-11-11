using System.Diagnostics;
using System.Text;
using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Worker;

/// <summary>
/// PDM W+E Worker. Ohne Argumente: laeuft im Infobereich der Taskleiste und arbeitet Auftraege ab, sobald welche da sind.
/// <code>
/// PdmWorker.exe                    Dauerbetrieb (Autostart in der Benutzersitzung)
/// PdmWorker.exe --once             alle wartenden Auftraege erledigen, dann beenden (Rueckgabe 0)
/// PdmWorker.exe --server=http://... --workspace=C:\...\Aufträge\2025
/// </code>
/// </summary>
internal static class Program
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan IdleQuit = TimeSpan.FromMinutes(10);

    [STAThread]
    private static int Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\PdmWE.Worker", out var first);
        if (!first) return 3;   // laeuft schon

        var settings = WorkerSettings.Load(args);
        var logDir = Path.Combine(settings.WorkRoot, "logs");
        Directory.CreateDirectory(logDir);
        var logFile = Path.Combine(logDir, $"worker-{DateTime.Now:yyyyMMdd}.log");
        void Log(string line)
        {
            var text = $"{DateTime.Now:HH:mm:ss} {line}";
            try { File.AppendAllText(logFile, text + Environment.NewLine, new UTF8Encoding(true)); } catch (IOException) { }
            Debug.WriteLine(text);
        }

        Log($"PDM W+E Worker {typeof(Program).Assembly.GetName().Version?.ToString(3)} auf {settings.Name}, Server {settings.Server}, " +
            $"Arbeitsbereiche: {(settings.Workspaces.Count == 0 ? "keine" : string.Join("; ", settings.Workspaces))}");
        var client = PdmClient.CreateWithWindowsLogin(settings.Server);
        using var inventor = new InventorSession(Log);
        var processor = new JobProcessor(client, settings, inventor, Log);

        if (args.Contains("--once", StringComparer.OrdinalIgnoreCase))
        {
            var count = 0;
            try
            {
                while (processor.RunOnceAsync(CancellationToken.None).GetAwaiter().GetResult()) count++;
            }
            catch (Exception ex)
            {
                Log("FEHLER: " + ex.Message);
                return 1;
            }
            Log($"{count} Auftrag/Aufträge bearbeitet.");
            return 0;
        }

        ApplicationConfiguration.Initialize();
        using var tray = new TrayIcon(logFile);
        using var stop = new CancellationTokenSource();
        var loop = Task.Run(async () =>
        {
            var lastWork = DateTime.Now;
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    tray.Status = "Bereit – wartet auf Aufträge";
                    if (await processor.RunOnceAsync(stop.Token))
                    {
                        lastWork = DateTime.Now;
                        continue;   // direkt den naechsten holen
                    }
                    if (inventor.IsRunning && DateTime.Now - lastWork > IdleQuit) inventor.Quit();
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    tray.Status = "Server nicht erreichbar";
                    Log("Server nicht erreichbar: " + ex.Message);
                }
                try { await Task.WhenAny(Task.Delay(PollInterval, stop.Token), tray.WakeUp.Task); } catch (OperationCanceledException) { }
                tray.ResetWakeUp();
            }
        });
        Application.Run(tray.Context);
        stop.Cancel();
        try { loop.Wait(TimeSpan.FromMinutes(2)); } catch (AggregateException) { }
        Log("Worker beendet.");
        return 0;
    }
}

/// <summary>Symbol im Infobereich: Status, „Jetzt prüfen“, Protokoll öffnen, Beenden.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;

    public TrayIcon(string logFile)
    {
        Context = new ApplicationContext();
        var menu = new ContextMenuStrip();
        menu.Items.Add("Jetzt nach Aufträgen sehen", null, (_, _) => WakeUp.TrySetResult());
        menu.Items.Add("Protokoll öffnen", null, (_, _) => Process.Start(new ProcessStartInfo(logFile) { UseShellExecute = true }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Worker beenden", null, (_, _) => Context.ExitThread());
        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "PDM W+E Worker",
            ContextMenuStrip = menu,
            Visible = true,
        };
    }

    public ApplicationContext Context { get; }

    public TaskCompletionSource WakeUp { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ResetWakeUp() { if (WakeUp.Task.IsCompleted) WakeUp = new(TaskCreationOptions.RunContinuationsAsynchronously); }

    public string Status
    {
        set { var t = "PDM W+E Worker – " + value; _icon.Text = t.Length > 63 ? t[..63] : t; }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
