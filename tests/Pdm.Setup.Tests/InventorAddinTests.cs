using System.IO;
using System.Xml;

namespace Pdm.Setup.Tests;

/// <summary>Inventor-Add-in: Manifest fuer Inventor 2025 und Aufraeumen bei der Deinstallation.</summary>
public sealed class InventorAddinTests
{
    [Fact]
    public void Manifest_meldet_das_Add_in_fuer_Inventor_2025_an()
    {
        var xml = InventorAddin.Manifest(@"C:\Program Files\PDM W+E\Inventor\Pdm.Inventor.dll");

        var doc = new XmlDocument();
        doc.LoadXml(xml);
        var addin = doc.DocumentElement!;
        Assert.Equal("{" + InventorAddin.ClassId + "}", addin["ClassId"]!.InnerText);
        Assert.Equal(addin["ClassId"]!.InnerText, addin["ClientId"]!.InnerText);
        Assert.Equal(@"C:\Program Files\PDM W+E\Inventor\Pdm.Inventor.dll", addin["Assembly"]!.InnerText);
        Assert.Equal("28..", addin["SupportedSoftwareVersionGreaterThan"]!.InnerText);   // erst ab Inventor 2025 (.NET 8)
        Assert.Equal("1", addin["LoadOnStartUp"]!.InnerText);
    }

    [Fact]
    public void Kennung_im_Setup_passt_zum_Add_in()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PdmWE.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var source = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Pdm.Inventor", "PdmInventorAddin.cs"));

        Assert.Contains($"ClassId = \"{InventorAddin.ClassId}\"", source);
    }

    [Fact]
    public void Deinstallation_entfernt_das_Manifest()
    {
        var script = UninstallScript.Create(new SetupOptions { InstallDirectory = @"C:\Program Files\PDM W+E" });

        Assert.Contains($"Remove-Item -LiteralPath '{InventorAddin.ManifestPath}' -Force", script);
        Assert.Contains(@"Remove-Item -LiteralPath 'C:\Program Files\PDM W+E' -Recurse", script);   // samt Ordner Inventor
    }
}
