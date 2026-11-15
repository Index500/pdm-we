using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using Pdm.Contracts;

namespace Pdm.Setup;

public partial class MainWindow : Window
{
    private readonly SetupCommandLine _cmd;
    private readonly ISystemActions _sys;
    private readonly InstalledProduct? _existing;
    private readonly StringBuilder _log = new();
    private readonly bool _ready;
    private bool _done;

    public int ExitCode { get; private set; } = 1;

    public MainWindow(SetupCommandLine cmd)
    {
        InitializeComponent();
        _cmd = cmd;
        _sys = cmd.Options.Sandbox ? new SandboxSystem(Log) : new WindowsSystem(Log);
        _existing = _sys.FindInstalled();

        var o = cmd.Options;
        Title = $"PDM W+E Setup {Installer.Version}" + (o.Sandbox ? "  (Probeinstallation)" : "");
        HeaderText.Text = $"Setup {Installer.Version} · Produktdatenmanagement für Inventor und HiCAD";
        InstallDir.Text = o.InstallDirectory;
        VaultDir.Text = o.VaultDirectory;
        Port.Text = o.Port.ToString();
        if (o.ServerUrl.Length > 0) ServerUrl.Text = o.ServerUrl;
        ModeComplete.IsChecked = o.Mode == SetupMode.Complete;
        ModeWorkstation.IsChecked = o.Mode == SetupMode.Workstation;
        ModeServer.IsChecked = o.Mode == SetupMode.Server;
        DbSqlite.IsChecked = o.Database == DatabaseKind.Sqlite;
        InstallWorker.IsChecked = o.InstallWorker;
        InstallWorker.IsEnabled = SetupOptions.InventorInstalled || o.Sandbox;
        if (!SetupOptions.InventorInstalled) InstallWorker.Content += "  –  Inventor ist hier nicht installiert";
        OrderFolder.Text = o.OrderFolder.Length > 0 ? o.OrderFolder : GuessOrderFolder();
        DbPostgres.IsChecked = o.Database == DatabaseKind.Postgres;

        var pgRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PostgreSQL");
        var pgVersions = Directory.Exists(pgRoot) ? Directory.GetDirectories(pgRoot).Select(Path.GetFileName).ToList() : [];
        PgDetected.Text = pgVersions.Count > 0
            ? $"Auf diesem Rechner gefunden: PostgreSQL {string.Join(", ", pgVersions)}"
            : "Auf diesem Rechner ist keine PostgreSQL installiert (anderen Server angeben oder SQLite wählen).";

        if (_existing is not null)
        {
            UpdatePanel.Visibility = Visibility.Visible;
            var workerThere = Directory.Exists(Path.Combine(_existing.InstallDirectory, "Worker"));
            InstallWorker.IsChecked = workerThere || SetupOptions.InventorInstalled;
            OrderFolder.Text = ConfigFiles.ReadWorkspace(Path.Combine(_existing.DataDirectory, "client.json")) ?? GuessOrderFolder();
            UpdateText.Text = $"Vorhandene Installation gefunden: {PdmPaths.ProductName} {_existing.Version} ({Installer.ModeText(_existing.Mode)}) in {_existing.InstallDirectory}.\n\n" +
                              $"Das Setup aktualisiert auf Version {Installer.Version}. Einstellungen, Datenbank und Tresor bleiben erhalten; " +
                              "vorher wird automatisch eine Sicherung angelegt.";
            InstallButton.Content = "Aktualisieren";
            StartExplorer.IsChecked = _existing.Mode != SetupMode.Server;
        }

        _ready = true;
        UpdateVisibility();
    }

    // ------------------------------------------------------------------ Oberflaeche

    private SetupMode SelectedMode => ModeWorkstation.IsChecked == true ? SetupMode.Workstation : ModeServer.IsChecked == true ? SetupMode.Server : SetupMode.Complete;

    private void OnModeChanged(object sender, RoutedEventArgs e) => UpdateVisibility();

    private void OnDbChanged(object sender, RoutedEventArgs e) => UpdateVisibility();

    private void OnBackupChanged(object sender, RoutedEventArgs e) => UpdateVisibility();

    private void UpdateVisibility()
    {
        if (!_ready) return;
        if (_existing is not null)
        {
            // Update: Einstellungen bleiben; nur der Worker kann hinzukommen (z. B. Update von 0.5 auf 0.6)
            ModeGroup.Visibility = ServerGroup.Visibility = InstallDirGroup.Visibility = Visibility.Collapsed;
            WorkstationGroup.Visibility = _existing.Mode == SetupMode.Server ? Visibility.Collapsed : Visibility.Visible;
            ServerUrlLabel.Visibility = ServerUrl.Visibility = TestServerButton.Visibility = Visibility.Collapsed;
            OrderFolder.IsEnabled = InstallWorker.IsChecked == true;
            // Taegliche Sicherung nachruesten, wenn der Server hier laeuft und noch keine eingerichtet ist (Sicherungstest 15.11.2026)
            UpdateBackupGroup.Visibility = _existing.Mode != SetupMode.Workstation && !_sys.TaskExists(UninstallScript.BackupTask)
                ? Visibility.Visible : Visibility.Collapsed;
            UpdBackupRow.IsEnabled = UpdBackupEnabled.IsChecked == true;
            return;
        }
        var mode = SelectedMode;
        ServerGroup.Visibility = mode == SetupMode.Workstation ? Visibility.Collapsed : Visibility.Visible;
        WorkstationGroup.Visibility = mode == SetupMode.Server ? Visibility.Collapsed : Visibility.Visible;
        var remote = mode == SetupMode.Workstation ? Visibility.Visible : Visibility.Collapsed;
        ServerUrlLabel.Visibility = ServerUrl.Visibility = TestServerButton.Visibility = remote;
        OrderFolder.IsEnabled = InstallWorker.IsChecked == true;
        var pg = DbPostgres.IsChecked == true;
        PgServerRow.IsEnabled = PgAdminRow.IsEnabled = pg;
        PgHint.Visibility = pg ? Visibility.Visible : Visibility.Collapsed;
        BackupRow.IsEnabled = BackupEnabled.IsChecked == true;
        StartExplorer.Visibility = mode == SetupMode.Server ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnBrowseVault(object sender, RoutedEventArgs e) => Browse(VaultDir, "Ordner für den Tresor wählen");

    private void OnBrowseOrders(object sender, RoutedEventArgs e) => Browse(OrderFolder, "Ordner „Aufträge“ wählen (enthält die Auftragsordner, ggf. in Jahresordnern)");

    private void OnWorkerChanged(object sender, RoutedEventArgs e) => UpdateVisibility();

    /// <summary>Vorschlag: OneDrive-Ordner „…\Aufträge“, wenn vorhanden.</summary>
    private static string GuessOrderFolder()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            return Directory.EnumerateDirectories(profile, "OneDrive*")
                .SelectMany(od => new[] { od }.Concat(Directory.EnumerateDirectories(od)))
                .Select(d => Path.Combine(d, "Aufträge"))
                .FirstOrDefault(Directory.Exists) ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private void OnBrowseBackup(object sender, RoutedEventArgs e) => Browse(BackupTarget, "Ziel für die tägliche Sicherung wählen");

    private void OnBrowseUpdBackup(object sender, RoutedEventArgs e) => Browse(UpdBackupTarget, "Ziel für die tägliche Sicherung wählen");

    private void Browse(System.Windows.Controls.TextBox box, string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (dialog.ShowDialog(this) == true) box.Text = dialog.FolderName;
    }

    private async void OnTestServer(object sender, RoutedEventArgs e)
    {
        var info = await Installer.TryGetInfoAsync(ServerUrl.Text.Trim(), CancellationToken.None);
        MessageBox.Show(this, info is null
                ? $"Keine Antwort von {ServerUrl.Text}.\n\nLäuft der Server? Stimmen Name und Port? Ist die Firewall-Regel auf dem Server eingerichtet?"
                : $"Verbindung in Ordnung.\n\nServer: {info.Machine}\nVersion: {info.Version}\nDatenbank: {info.Database}",
            "Verbindung testen", MessageBoxButton.OK, info is null ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    private SetupOptions ReadOptions()
    {
        var o = _cmd.Options with
        {
            Mode = SelectedMode,
            InstallDirectory = InstallDir.Text.Trim(),
            VaultDirectory = VaultDir.Text.Trim(),
            Port = int.TryParse(Port.Text, out var p) ? p : 0,
            ServerUrl = ServerUrl.Text.Trim(),
            Database = DbSqlite.IsChecked == true ? DatabaseKind.Sqlite : DatabaseKind.Postgres,
            Postgres = _cmd.Options.Postgres with
            {
                Host = PgHost.Text.Trim(),
                Port = int.TryParse(PgPort.Text, out var pp) ? pp : 5432,
                AdminUser = PgAdmin.Text.Trim(),
                AdminPassword = PgPassword.Password,
            },
            BackupTarget = BackupEnabled.IsChecked == true ? BackupTarget.Text.Trim() : "",
            InstallWorker = InstallWorker.IsChecked == true,
            OrderFolder = InstallWorker.IsChecked == true ? OrderFolder.Text.Trim() : "",
            BackupTime = BackupTime.Text.Trim(),
        };
        return o;
    }

    // ------------------------------------------------------------------ Ablauf

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        if (_done)
        {
            Close();
            return;
        }
        var options = _existing is not null
            ? Installer.FromInstalled(_existing) with
            {
                InstallWorker = InstallWorker.IsChecked == true,
                OrderFolder = InstallWorker.IsChecked == true ? OrderFolder.Text.Trim() : "",
                BackupTarget = UpdateBackupGroup.Visibility == Visibility.Visible && UpdBackupEnabled.IsChecked == true ? UpdBackupTarget.Text.Trim() : "",
                BackupTime = UpdBackupTime.Text.Trim(),
            }
            : ReadOptions();
        if (_existing is not null && !string.IsNullOrWhiteSpace(options.BackupTarget) && !TimeOnly.TryParse(options.BackupTime, out _))
        {
            MessageBox.Show(this, "Uhrzeit der Sicherung ungültig (z. B. 21:00).", "Bitte prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_existing is null)
        {
            var errors = options.Validate();
            if (errors.Count > 0)
            {
                MessageBox.Show(this, string.Join("\n", errors), "Bitte prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        OptionsPanel.IsEnabled = InstallButton.IsEnabled = CloseButton.IsEnabled = false;
        Progress.IsIndeterminate = true;
        var ok = false;
        try
        {
            var installer = new Installer(options, _sys, Log, _cmd.PayloadFile);
            if (_existing is not null) await installer.UpdateAsync(_existing, CancellationToken.None);
            else await installer.InstallAsync(CancellationToken.None);
            ok = true;
        }
        catch (Exception ex)
        {
            Log("FEHLER: " + ex.Message);
            MessageBox.Show(this, ex.Message, "Installation nicht abgeschlossen", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Progress.IsIndeterminate = false;
            Progress.Value = ok ? 100 : 0;
            CloseButton.IsEnabled = true;
            SaveLog(options);
        }

        if (!ok)
        {
            OptionsPanel.IsEnabled = InstallButton.IsEnabled = true;
            return;
        }
        ExitCode = 0;
        _done = true;
        InstallButton.Content = "Fertig";
        InstallButton.IsEnabled = true;
        if (StartExplorer.IsChecked == true && options.HasExplorer && File.Exists(options.ExplorerExe) && !options.Sandbox)
        {
            // Nicht mit Administratorrechten starten: ueber explorer.exe laeuft der Explorer als normaler Benutzer.
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{options.ExplorerExe}\"") { UseShellExecute = false });
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void Log(string line)
    {
        var text = $"{DateTime.Now:HH:mm:ss} {line}";
        _log.AppendLine(text);
        Dispatcher.Invoke(() =>
        {
            LogBox.AppendText(text + Environment.NewLine);
            LogBox.ScrollToEnd();
        });
    }

    private void SaveLog(SetupOptions o)
    {
        try
        {
            Directory.CreateDirectory(o.LogDirectory);
            File.WriteAllText(Path.Combine(o.LogDirectory, $"setup-{DateTime.Now:yyyyMMdd-HHmmss}.log"), _log.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
