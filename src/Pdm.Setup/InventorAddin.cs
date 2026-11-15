using System.Diagnostics;
using System.IO;
using System.Security;

namespace Pdm.Setup;

/// <summary>
/// PDM-Add-in fuer Inventor 2025: Dateien nach &lt;Installationsordner&gt;\Inventor, Manifest PdmWE.Inventor.addin in
/// ProgramData\Autodesk\Inventor Addins. Inventor 2025 (Version 29) laedt .NET-8-Add-ins; aeltere Versionen sind
/// ueber "SupportedSoftwareVersionGreaterThan" ausgeschlossen.
/// </summary>
public static class InventorAddin
{
    public const string Assembly = "Pdm.Inventor.dll";

    /// <summary>Muss zu <c>PdmInventorAddin.ClassId</c> passen (Test prueft das).</summary>
    public const string ClassId = "1224909a-0ad6-481d-aafa-34c370c4b084";

    public const string ManifestName = "PdmWE.Inventor.addin";

    /// <summary>Inventor 2025 installiert? (PDM_INVENTOR_DIR fuer Tests, sonst Programme\Autodesk\Inventor 2025)</summary>
    public static string? FindInventor()
    {
        var dir = Environment.GetEnvironmentVariable("PDM_INVENTOR_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", "Inventor 2025");
        return File.Exists(Path.Combine(dir, "Bin", "Inventor.exe")) ? dir : null;
    }

    public static string ManifestDirectory =>
        Environment.GetEnvironmentVariable("PDM_INVENTOR_ADDINS") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", "Inventor Addins");

    public static string ManifestPath => Path.Combine(ManifestDirectory, ManifestName);

    public static bool InventorRunning() => Process.GetProcessesByName("Inventor").Length > 0;

    /// <summary>Manifest fuer Inventor (registrierungsfrei: Inventor laedt die Assembly ueber den Pfad).</summary>
    public static string Manifest(string assemblyPath) =>
        $$"""
        <?xml version="1.0" encoding="utf-8"?>
        <Addin Type="Standard">
          <!-- PDM W+E: vom Setup geschrieben, beim Deinstallieren entfernt -->
          <ClassId>{{{ClassId}}}</ClassId>
          <ClientId>{{{ClassId}}}</ClientId>
          <DisplayName>PDM W+E</DisplayName>
          <Description>Anbindung an PDM W+E: Einchecken direkt aus Inventor, Stand im PDM</Description>
          <Assembly>{{SecurityElement.Escape(assemblyPath)}}</Assembly>
          <Hidden>0</Hidden>
          <SupportedSoftwareVersionGreaterThan>28..</SupportedSoftwareVersionGreaterThan>
          <LoadOnStartUp>1</LoadOnStartUp>
          <UserUnloadable>1</UserUnloadable>
        </Addin>
        """;

    public static void WriteManifest(string programDirectory)
    {
        Directory.CreateDirectory(ManifestDirectory);
        File.WriteAllText(ManifestPath, Manifest(Path.Combine(programDirectory, Assembly)), new System.Text.UTF8Encoding(false));
    }
}
