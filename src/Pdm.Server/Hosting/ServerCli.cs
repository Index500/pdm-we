using Pdm.Contracts;
using Pdm.Server.Services;

namespace Pdm.Server.Hosting;

/// <summary>
/// Wartungsbefehle von PdmServer.exe (fuer Aufgabenplanung, Setup und Umzug):
/// <code>
/// PdmServer.exe backup  &lt;Ziel&gt;                Sicherung (Datenbank + Tresor-Abgleich)
/// PdmServer.exe restore &lt;Sicherungsordner&gt; [--force]   Wiederherstellen, danach volle Pruefung
/// PdmServer.exe verify  [--full]               Tresor gegen Datenbank pruefen (--full: auch Pruefsummen)
/// PdmServer.exe version
/// </code>
/// Ohne Befehl startet der Server (als Konsolenprogramm oder als Windows-Dienst).
/// </summary>
public static class ServerCli
{
    private static readonly string[] Commands = ["backup", "restore", "verify", "version"];

    /// <summary>Trennt Befehl und Befehlsargumente von den Host-Einstellungen ("--Schluessel=Wert").</summary>
    public static (string? Command, string[] CommandArgs, string[] HostArgs) Split(string[] args)
    {
        if (args.Length == 0 || !Commands.Contains(args[0], StringComparer.OrdinalIgnoreCase)) return (null, [], args);
        var rest = args.Skip(1).ToList();
        var hostArgs = rest.Where(a => a.StartsWith("--", StringComparison.Ordinal) && a.Contains('=')).ToArray();
        return (args[0].ToLowerInvariant(), rest.Except(hostArgs).ToArray(), hostArgs);
    }

    public static async Task<int> RunAsync(string command, string[] args, IServiceProvider services)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;   // Umlaute in Konsole und Protokoll der Aufgabenplanung
        var progress = new Progress<string>(Console.WriteLine);
        try
        {
            using var scope = services.CreateScope();
            var backup = scope.ServiceProvider.GetRequiredService<BackupService>();
            switch (command)
            {
                case "version":
                    Console.WriteLine($"{PdmPaths.ProductName} Server {typeof(ServerCli).Assembly.GetName().Version?.ToString(3)} (Schnittstelle {PdmApiInfo.ApiLevel})");
                    return 0;

                case "backup":
                    if (args.Length < 1) return Usage("backup <Ziel>");
                    var (folder, manifest) = await backup.BackupAsync(args[0], progress, CancellationToken.None);
                    Console.WriteLine($"Sicherung fertig: {folder}");
                    Console.WriteLine($"  {manifest.Documents} Dokumente, {manifest.Blobs} Inhalte im Tresor, davon {manifest.BlobsCopied} neu kopiert.");
                    return 0;

                case "restore":
                    if (args.Length < 1) return Usage("restore <Sicherungsordner> [--force]");
                    var force = args.Contains("--force", StringComparer.OrdinalIgnoreCase);
                    var restored = await backup.RestoreAsync(args[0], force, progress, CancellationToken.None);
                    return Report(restored);

                case "verify":
                    var full = args.Contains("--full", StringComparer.OrdinalIgnoreCase);
                    Console.WriteLine(full ? "Prüfe Tresor mit Prüfsummen ..." : "Prüfe Tresor ...");
                    return Report(await backup.VerifyAsync(full, CancellationToken.None));
            }
            return Usage("backup|restore|verify|version");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Fehler: " + ex.Message);
            return 1;
        }
    }

    private static int Report(VaultCheckResult r)
    {
        Console.WriteLine($"{r.Checked} Inhalte geprüft: {r.Missing.Count} fehlen, {r.Corrupt.Count} beschädigt.");
        foreach (var m in r.Missing.Take(20)) Console.WriteLine("  fehlt:      " + m);
        foreach (var c in r.Corrupt.Take(20)) Console.WriteLine("  beschädigt: " + c);
        Console.WriteLine(r.Ok ? "In Ordnung." : "NICHT in Ordnung.");
        return r.Ok ? 0 : 1;
    }

    private static int Usage(string text)
    {
        Console.Error.WriteLine("Aufruf: PdmServer.exe " + text);
        return 2;
    }
}
