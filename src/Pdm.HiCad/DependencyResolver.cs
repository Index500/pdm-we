using System;
using System.IO;
using System.Reflection;

namespace Pdm.HiCad;

/// <summary>
/// Das Plugin liegt in einem eigenen Ordner (exe\Plugins\PdmWE). HiCAD bringt aeltere Fassungen einiger Bibliotheken mit
/// (System.Memory 4.0.1.1, Unsafe 5.0 ...); schlaegt das Laden einer unserer Abhaengigkeiten fehl, wird sie aus dem
/// Plugin-Ordner geladen. Muss registriert sein, bevor ein Typ aus Pdm.Client/System.Text.Json beruehrt wird.
/// </summary>
internal static class DependencyResolver
{
    private static bool _registered;

    public static string PluginDirectory { get; } = Path.GetDirectoryName(typeof(DependencyResolver).Assembly.Location) ?? "";

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
    }

    private static Assembly? OnResolve(object? sender, ResolveEventArgs args)
    {
        try
        {
            var name = new AssemblyName(args.Name);
            var candidate = Path.Combine(PluginDirectory, name.Name + ".dll");
            if (!File.Exists(candidate)) return null;
            // Wirkt wie eine Bindungsumleitung auf unsere Fassung (z. B. System.Text.Json 9.0.0.0 -> 9.0.0.10, Unsafe 4.0.4.1 -> 6.0).
            // Unbedenklich fuer HiCAD: AssemblyResolve kommt erst, wenn die normale Bindung schon gescheitert ist (Praxistest E7).
            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                // bereits aus unserem Ordner geladen: wiederverwenden
                if (!loaded.IsDynamic && string.Equals(loaded.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(SafeLocation(loaded), candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return loaded;
                }
            }
            var assembly = Assembly.LoadFrom(candidate);
            PluginLog.Info("Abhängigkeit geladen: " + name.Name + " " + assembly.GetName().Version + " (angefragt " + name.Version + ")");
            return assembly;
        }
        catch (Exception ex)
        {
            PluginLog.Error("Abhängigkeit " + args.Name, ex);
            return null;
        }
    }

    private static string SafeLocation(Assembly a)
    {
        try { return a.Location; } catch (Exception) { return ""; }
    }
}
