using System.IO;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Client.Windows.Tests;

/// <summary>
/// Wiederholteile (0.72.0): Teile, die mehrere Auftraege unveraendert verwenden, liegen im Ordner „Wiederholteile“
/// neben den Auftragsordnern. Sie gehoeren keinem Auftrag, behalten ihre Nummer und werden nie kopiert.
/// </summary>
public sealed class RepeatPartTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pdm-wiederholteile-" + Guid.NewGuid().ToString("N"));

    public RepeatPartTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Write(string relative)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void Ordnername_erkennt_Wiederholteile()
    {
        Assert.True(RepeatParts.IsFolder("Wiederholteile"));
        Assert.True(RepeatParts.IsFolder("wiederholteile"));
        Assert.True(RepeatParts.IsFolder("00 - Wiederholteile"));          // Sortiernummer davor ist erlaubt
        Assert.True(RepeatParts.IsFolder("01_Wiederholteile"));
        Assert.False(RepeatParts.IsFolder("Wiederholteile alt"));
        Assert.False(RepeatParts.IsFolder("25007"));
        Assert.False(RepeatParts.IsFolder(""));
        Assert.False(RepeatParts.IsFolder(null));

        Assert.True(RepeatParts.Contains("Wiederholteile/01_Bauteile"));
        Assert.False(RepeatParts.Contains("25007/Wiederholteile"));        // erster Ordner entscheidet
        Assert.Equal("25007", RepeatParts.First("25007/02_Bauteile/x.ipt"));
    }

    [Fact]
    public void Wiederholteil_liegt_im_Arbeitsbereich_und_gehoert_keinem_Auftrag()
    {
        var teil = Write(@"Konstruktion\Wiederholteile\01_Bauteile\Fussplatte.ipt");
        var sortiert = Write(@"Konstruktion\00 - Wiederholteile\Konsole.ipt");
        var imAuftrag = Write(@"Konstruktion\25007 - EWM\Wiederholteile\Platte.ipt");

        var a = WorkspaceCheckIn.Locate(teil)!;
        Assert.Equal(Path.Combine(_root, "Konstruktion"), a.Root);
        Assert.Equal("Wiederholteile/01_Bauteile", a.FolderPath);
        Assert.Equal("Wiederholteile", a.OrderFolder);
        Assert.True(a.IsRepeatPart);

        var b = WorkspaceCheckIn.Locate(sortiert)!;
        Assert.Equal("00 - Wiederholteile", b.OrderFolder);
        Assert.True(b.IsRepeatPart);

        // Ein gleichnamiger Unterordner IM Auftrag bleibt Teil des Auftrags - sonst wuerde ein Auftragsteil
        // unbemerkt zum Teil fuer alle.
        var c = WorkspaceCheckIn.Locate(imAuftrag)!;
        Assert.Equal("25007 - EWM", c.OrderFolder);
        Assert.Equal("25007 - EWM/Wiederholteile", c.FolderPath);
        Assert.False(c.IsRepeatPart);
    }

    [Fact]
    public void Baugruppe_eines_Auftrags_nimmt_das_Wiederholteil_mit_in_den_Checkin()
    {
        var asm = Write(@"Konstruktion\25007 - EWM\01_Baugruppe\Rahmen.iam");
        var teil = Write(@"Konstruktion\Wiederholteile\Fussplatte.ipt");
        var source = new FakeSource
        {
            [asm] = new InventorFileInfo(asm, DocumentKind.Assembly, new Dictionary<string, string>(), [new InventorReference(teil, false)],
                Structure: [new InventorStructureEntry(teil, 4, BomStructure.Normal, "1", 4)]),
            [teil] = new InventorFileInfo(teil, DocumentKind.Part, new Dictionary<string, string> { ["Description"] = "Fußplatte" }, []),
        };

        var plan = WorkspaceCheckIn.Prepare(WorkspaceCheckIn.Locate(asm)!.Root, [asm], source: source, previews: new NoPreview());
        var request = plan.Builder.BuildRequest();

        // Dieselbe Datei, dasselbe Dokument: Die Baugruppe verweist ueber den Auftrag hinweg darauf, kein Bibliotheksteil.
        Assert.Equal(["Rahmen.iam", "Fussplatte.ipt"], request.Files.Select(f => f.FileName));
        Assert.Equal("Wiederholteile", request.Files[1].FolderPath);
        Assert.Single(request.Files[0].References!);
        Assert.Null(request.Files[0].Structure![0].Library);
        Assert.Empty(plan.Warnings.Where(w => w.Contains("außerhalb")));
    }

    private sealed class FakeSource : Dictionary<string, InventorFileInfo>, IInventorFileSource
    {
        public FakeSource() : base(StringComparer.OrdinalIgnoreCase) { }

        public InventorFileInfo Read(string path) => this[path];
    }

    private sealed class NoPreview : IPreviewProvider
    {
        public byte[]? TryCreatePng(string filePath) => null;
    }
}
