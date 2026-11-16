using Pdm.Contracts;

namespace Pdm.Client.Windows.Tests;

/// <summary>Konvertierungsoptionen je Projekt (Version 0.46.0): Lesen der Attribute und Pruefen des Unterordners.</summary>
public sealed class ProjectSettingsTests
{
    [Fact]
    public void Standardwerte_wenn_nichts_eingestellt_ist()
    {
        Assert.Null(ProjectSettings.ReleaseFormats(null));
        Assert.True(ProjectSettings.IsOrderFolderCopy(new Dictionary<string, string>()));
        Assert.True(ProjectSettings.IsPdfFooter(null));
        Assert.Null(ProjectSettings.OrderSubfolder(new Dictionary<string, string> { [ProjectSettings.OrderSubfolderKey] = "  " }));
    }

    [Fact]
    public void Formate_und_Schalter_werden_gelesen()
    {
        var a = new Dictionary<string, string>
        {
            [ProjectSettings.ReleaseFormatsKey] = "pdf, STEP;unbekannt",
            [ProjectSettings.OrderFolderCopyKey] = "Nein",
            [ProjectSettings.PdfFooterKey] = "false",
        };
        Assert.Equal(new HashSet<DerivativeFormat> { DerivativeFormat.Pdf, DerivativeFormat.Step }, ProjectSettings.ReleaseFormats(a));
        Assert.Empty(ProjectSettings.ReleaseFormats(new Dictionary<string, string> { [ProjectSettings.ReleaseFormatsKey] = "" })!);   // alles aus
        Assert.False(ProjectSettings.IsOrderFolderCopy(a));
        Assert.False(ProjectSettings.IsPdfFooter(a));
        Assert.Equal("Pdf,Step,Dxf", ProjectSettings.FormatList([DerivativeFormat.Dxf, DerivativeFormat.Pdf, DerivativeFormat.Step, DerivativeFormat.Pdf]));
    }

    [Theory]
    [InlineData("08_Fertigung", null)]
    [InlineData(@"Ableitungen\{Format}", null)]
    [InlineData("../Fremd", "hinausführen")]
    [InlineData(@"C:\Ablage", "relativ")]
    [InlineData("/Ablage", "relativ")]
    [InlineData("Ablage?", "Ungültiges Zeichen")]
    [InlineData("{Projekt}", "Ungültiges Zeichen")]
    public void Unterordner_wird_geprueft(string subfolder, string? error)
    {
        var result = ProjectSettings.CheckSubfolder(subfolder);
        if (error is null) Assert.Null(result);
        else Assert.Contains(error, result);
    }

    [Fact]
    public void Platzhalter_Format_wird_ersetzt()
    {
        Assert.Equal("Ableitungen/PDF", ProjectSettings.ResolveSubfolder(@" Ableitungen\{format} ", DerivativeFormat.Pdf));
        Assert.Equal("08_Fertigung", ProjectSettings.ResolveSubfolder("08_Fertigung/", DerivativeFormat.Step));
        Assert.Null(ProjectSettings.ResolveSubfolder(null, DerivativeFormat.Dxf));
    }
}
