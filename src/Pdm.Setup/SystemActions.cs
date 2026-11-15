using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Pdm.Contracts;

namespace Pdm.Setup;

/// <summary>
/// Eingriffe ins System, getrennt von der Ablauflogik: echt (<see cref="WindowsSystem"/>) oder nur protokolliert
/// (<see cref="SandboxSystem"/> fuer Probeinstallation und Tests).
/// </summary>
public interface ISystemActions
{
    bool ServiceExists(string name);
    void CreateService(string name, string displayName, string description, string exePath);
    void StartService(string name);
    void StopService(string name);
    void DeleteService(string name);
    /// <summary>Ordnerrechte: Dienstkonto aendern, optional nur Administratoren/SYSTEM/Dienst (keine Benutzer).</summary>
    void GrantServiceAccess(string path, bool exclusive);
    /// <summary>Datei nur fuer Administratoren, SYSTEM und Dienst lesbar (enthaelt das Datenbankpasswort).</summary>
    void ProtectFile(string path);
    void AddFirewallRule(string name, int port, string program);
    void RemoveFirewallRule(string name);
    void CreateShortcut(string linkPath, string target, string arguments, string description);
    void CreateDailyTask(string name, string exe, string arguments, string time);
    void DeleteTask(string name);
    bool TaskExists(string name);
    void RegisterUninstall(InstalledProduct product);
    InstalledProduct? FindInstalled();
}

/// <summary>Eintrag unter "Apps und Features" (Registry), auch Grundlage fuer Updates.</summary>
public sealed record InstalledProduct(string Version, string InstallDirectory, string DataDirectory, SetupMode Mode, int Port, string VaultDirectory,
    string UninstallCommand, string DisplayIcon);

public sealed class WindowsSystem(Action<string> log) : ISystemActions
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PDMWE";

    public static string ServiceAccount => @"NT SERVICE\" + PdmPaths.ServiceName;

    public bool ServiceExists(string name) => Run("sc.exe", $"query {name}", throwOnError: false) == 0;

    public void CreateService(string name, string displayName, string description, string exePath)
    {
        // Virtuelles Dienstkonto "NT SERVICE\PdmWE": keine Adminrechte, kein Passwort, eigene Ordnerrechte
        Run("sc.exe", $"create {name} binPath= \"\\\"{exePath}\\\"\" start= delayed-auto obj= \"{ServiceAccount}\" DisplayName= \"{displayName}\"");
        Run("sc.exe", $"description {name} \"{description}\"");
        Run("sc.exe", $"failure {name} reset= 86400 actions= restart/5000/restart/15000/restart/60000");
    }

    public void StartService(string name) => Run("sc.exe", $"start {name}", throwOnError: false);

    public void StopService(string name)
    {
        if (!ServiceExists(name)) return;
        Run("sc.exe", $"stop {name}", throwOnError: false);
        for (var i = 0; i < 60; i++)
        {
            if (Capture("sc.exe", $"query {name}").Contains("STOPPED", StringComparison.OrdinalIgnoreCase)) return;
            Thread.Sleep(500);
        }
        throw new InvalidOperationException($"Dienst {name} hält nicht an.");
    }

    public void DeleteService(string name)
    {
        if (ServiceExists(name)) Run("sc.exe", $"delete {name}", throwOnError: false);
    }

    public void GrantServiceAccess(string path, bool exclusive)
    {
        Directory.CreateDirectory(path);
        var dir = new DirectoryInfo(path);
        var acl = dir.GetAccessControl();
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        if (exclusive)
        {
            acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier))) acl.RemoveAccessRuleAll(rule);
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        }
        acl.AddAccessRule(new FileSystemAccessRule(new NTAccount(ServiceAccount), FileSystemRights.Modify, inherit, PropagationFlags.None, AccessControlType.Allow));
        dir.SetAccessControl(acl);
        log($"Rechte gesetzt: {path} ({(exclusive ? "nur Administratoren, SYSTEM, Dienst" : "Dienst darf ändern")})");
    }

    public void ProtectFile(string path)
    {
        var file = new FileInfo(path);
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(new NTAccount(ServiceAccount), FileSystemRights.Read, AccessControlType.Allow));
        file.SetAccessControl(acl);
        log($"Geschützt: {path}");
    }

    public void AddFirewallRule(string name, int port, string program)
    {
        RemoveFirewallRule(name);
        Run("netsh.exe", $"advfirewall firewall add rule name=\"{name}\" dir=in action=allow protocol=TCP localport={port} profile=domain,private remoteip=localsubnet program=\"{program}\"");
    }

    public void RemoveFirewallRule(string name) => Run("netsh.exe", $"advfirewall firewall delete rule name=\"{name}\"", throwOnError: false);

    public void CreateShortcut(string linkPath, string target, string arguments, string description)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell fehlt.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic link = shell.CreateShortcut(linkPath);
        link.TargetPath = target;
        link.Arguments = arguments;
        link.Description = description;
        if (File.Exists(target)) link.WorkingDirectory = Path.GetDirectoryName(target);
        link.Save();
        log("Verknüpfung: " + linkPath);
    }

    public void CreateDailyTask(string name, string exe, string arguments, string time) =>
        Run("schtasks.exe", $"/Create /TN \"{name}\" /TR \"\\\"{exe}\\\" {arguments.Replace("\"", "\\\"")}\" /SC DAILY /ST {time} /RU SYSTEM /RL HIGHEST /F");

    public void DeleteTask(string name) => Run("schtasks.exe", $"/Delete /TN \"{name}\" /F", throwOnError: false);

    public bool TaskExists(string name) => Run("schtasks.exe", $"/Query /TN \"{name}\"", throwOnError: false) == 0;

    public void RegisterUninstall(InstalledProduct p)
    {
        using var key = Registry.LocalMachine.CreateSubKey(UninstallKey, writable: true);
        key.SetValue("DisplayName", PdmPaths.ProductName);
        key.SetValue("DisplayVersion", p.Version);
        key.SetValue("Publisher", "W+E");
        key.SetValue("InstallLocation", p.InstallDirectory);
        key.SetValue("UninstallString", p.UninstallCommand);
        key.SetValue("DisplayIcon", p.DisplayIcon);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, DirectorySizeKb(p.InstallDirectory)), RegistryValueKind.DWord);
        key.SetValue("PdmMode", p.Mode.ToString());
        key.SetValue("PdmDataDirectory", p.DataDirectory);
        key.SetValue("PdmVaultDirectory", p.VaultDirectory);
        key.SetValue("PdmPort", p.Port, RegistryValueKind.DWord);
        log("Eingetragen unter „Apps und Features“.");
    }

    public InstalledProduct? FindInstalled()
    {
        using var key = Registry.LocalMachine.OpenSubKey(UninstallKey);
        if (key?.GetValue("InstallLocation") is not string dir) return null;
        return new InstalledProduct(
            key.GetValue("DisplayVersion") as string ?? "?", dir,
            key.GetValue("PdmDataDirectory") as string ?? PdmPaths.DataDirectory,
            Enum.TryParse<SetupMode>(key.GetValue("PdmMode") as string, out var mode) ? mode : SetupMode.Complete,
            key.GetValue("PdmPort") is int port ? port : PdmPaths.DefaultPort,
            key.GetValue("PdmVaultDirectory") as string ?? "",
            key.GetValue("UninstallString") as string ?? "",
            key.GetValue("DisplayIcon") as string ?? "");
    }

    private static long DirectorySizeKb(string path) =>
        Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) / 1024 : 0;

    private int Run(string exe, string arguments, bool throwOnError = true)
    {
        var output = Capture(exe, arguments, out var code);
        log($"{exe} {Redact(arguments)} → {code}");
        if (code != 0 && throwOnError) throw new InvalidOperationException($"{exe} {Redact(arguments)} ist fehlgeschlagen (Code {code}): {output.Trim()}");
        return code;
    }

    private static string Capture(string exe, string arguments) => Capture(exe, arguments, out _);

    private static string Capture(string exe, string arguments, out int exitCode)
    {
        var psi = new ProcessStartInfo(exe, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(exe + " startet nicht.");
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        exitCode = p.ExitCode;
        return output;
    }

    private static string Redact(string s) => s.Length > 300 ? s[..300] + " …" : s;
}

/// <summary>Probeinstallation: nichts am System aendern, nur festhalten, was passiert waere.</summary>
public sealed class SandboxSystem(Action<string> log) : ISystemActions
{
    public List<string> Actions { get; } = new();

    /// <summary>Angelegte geplante Aufgaben (fuer Tests auch vorbelegbar).</summary>
    public HashSet<string> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);

    private void Note(string text)
    {
        Actions.Add(text);
        log("[Probe] " + text);
    }

    public bool ServiceExists(string name) => false;
    public void CreateService(string name, string displayName, string description, string exePath) => Note($"Dienst anlegen: {name} → {exePath}");
    public void StartService(string name) => Note("Dienst starten: " + name);
    public void StopService(string name) => Note("Dienst anhalten: " + name);
    public void DeleteService(string name) => Note("Dienst entfernen: " + name);
    public void GrantServiceAccess(string path, bool exclusive) { Directory.CreateDirectory(path); Note($"Rechte: {path} (exklusiv: {exclusive})"); }
    public void ProtectFile(string path) => Note("Datei schützen: " + path);
    public void AddFirewallRule(string name, int port, string program) => Note($"Firewall: {name}, Port {port}");
    public void RemoveFirewallRule(string name) => Note("Firewall entfernen: " + name);
    public void CreateShortcut(string linkPath, string target, string arguments, string description) => Note($"Verknüpfung: {linkPath} → {target} {arguments}".TrimEnd());
    public void CreateDailyTask(string name, string exe, string arguments, string time) { Tasks.Add(name); Note($"Aufgabe: {name} täglich {time}: {exe} {arguments}"); }
    public void DeleteTask(string name) => Note("Aufgabe entfernen: " + name);
    public bool TaskExists(string name) => Tasks.Contains(name);
    public void RegisterUninstall(InstalledProduct product) => Note($"Apps und Features: {PdmPaths.ProductName} {product.Version}");
    public InstalledProduct? FindInstalled() => null;
}
