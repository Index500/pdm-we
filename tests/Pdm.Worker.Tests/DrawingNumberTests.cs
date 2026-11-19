using System.IO;
using Pdm.Contracts;
using Pdm.Derivatives;

namespace Pdm.Worker.Tests;

/// <summary>Fortlaufende Zeichnungsnummern und zentrale Ablage (0.57.0).</summary>
public sealed class DrawingNumberTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pdm-zng-" + Guid.NewGuid().ToString("N"));

    private static JobWork Work(string fileName, DerivativeFormat format) => new(
        Guid.NewGuid(), format, Guid.NewGuid(), "D000001", "26001 - Halle/06_Zeichnungen", fileName, 1, "001", true, DateTime.UtcNow, "mw",
        Path.GetFileNameWithoutExtension(fileName) + "_rev.001." + format.ToString().ToLowerInvariant(), [], [],
        CentralDrawings: DrawingNumbers.IsCentral(fileName, format));

    [Theory]
    [InlineData(1, "ZNG-10001")]
    [InlineData(2, "ZNG-10002")]
    [InlineData(90000, "ZNG-100000")]
    public void Nummern_laufen_ab_10001(long value, string expected) => Assert.Equal(expected, DrawingNumbers.Format(value));

    [Theory]
    [InlineData("ZNG-10001.idw", "ZNG-10001")]
    [InlineData("zng-10002.sza", "ZNG-10002")]
    [InlineData("ZNG-100000.idw", "ZNG-100000")]
    [InlineData("Pfosten_HEB.idw", null)]
    [InlineData("25031_01.idw", null)]
    [InlineData("ZNG-12.idw", null)]
    [InlineData("ZNG-10001a.idw", null)]
    public void Nummer_kommt_aus_dem_Dateinamen(string file, string? expected) => Assert.Equal(expected, DrawingNumbers.FromFileName(file));

    [Theory]
    [InlineData("ZNG-10001.idw", DerivativeFormat.Pdf, true)]
    [InlineData("ZNG-10001.idw", DerivativeFormat.Dwg, true)]
    [InlineData("ZNG-10001.idw", DerivativeFormat.Step, false)]
    [InlineData("ZNG-10001.idw", DerivativeFormat.Dxf, false)]
    [InlineData("Pfosten_HEB.idw", DerivativeFormat.Pdf, false)]
    // 0.62.0: Zeichnungen heissen wie ihr Modell; ihre PDF und DWG liegen genauso zentral
    [InlineData("EN-10001.idw", DerivativeFormat.Pdf, true)]
    [InlineData("EN-10001_2.idw", DerivativeFormat.Dwg, true)]
    [InlineData("EN-10001.ipt", DerivativeFormat.Pdf, false)]      // das Modell selbst nicht
    [InlineData("EN-10001.idw", DerivativeFormat.Step, false)]
    public void Nur_PDF_und_DWG_mit_Nummer_liegen_zentral(string file, DerivativeFormat format, bool central) =>
        Assert.Equal(central, DrawingNumbers.IsCentral(file, format));

    [Fact]
    public void Zentrale_Ablage_liegt_unter_dem_Arbeitsbereich_und_ersetzt_alte_Indizes()
    {
        Directory.CreateDirectory(Path.Combine(_root, "26001 - Halle", "06_Zeichnungen"));
        var work = Work("ZNG-10001.idw", DerivativeFormat.Pdf);
        var central = Path.Combine(_root, DrawingNumbers.CentralFolderName);
        Assert.Equal(central, DerivativeFiles.TargetFolder(work, [_root]));

        Directory.CreateDirectory(central);
        File.WriteAllText(Path.Combine(central, "ZNG-10001_rev.000.pdf"), "alt");
        var output = Path.Combine(_root, "ZNG-10001_rev.001.pdf");
        File.WriteAllText(output, "neu");

        DerivativeFiles.CopyToOrderFolder(work, [output], [_root]);

        Assert.Equal("neu", File.ReadAllText(Path.Combine(central, "ZNG-10001_rev.001.pdf")));
        Assert.True(File.Exists(Path.Combine(central, "Veraltet", "ZNG-10001_rev.000.pdf")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "26001 - Halle", "06_Zeichnungen")));
    }

    [Fact]
    public void Bestehende_Zeichnungen_bleiben_im_Auftragsordner()
    {
        var folder = Path.Combine(_root, "26001 - Halle", "06_Zeichnungen");
        Directory.CreateDirectory(folder);
        Assert.Equal(folder, DerivativeFiles.TargetFolder(Work("Pfosten_HEB.idw", DerivativeFormat.Pdf), [_root]));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
