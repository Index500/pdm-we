using System.IO;
using Pdm.Client;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Client.Windows.Tests;

/// <summary>
/// Einchecken aus dem Inventor-Add-in: Lage der Datei im PDM und Check-in mit dem Leser des laufenden Inventor
/// (hier ein gestellter Leser - Apprentice darf im Inventor-Prozess nicht laufen).
/// </summary>
public sealed class AddinCheckInTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pdm-addintest-" + Guid.NewGuid().ToString("N"));

    public AddinCheckInTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Write(string relative, string content = "x")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Lage_im_PDM_wie_beim_Einchecken_im_Explorer()
    {
        var konstruktion = Write(@"Konstruktion\25007\Workspaces\Arbeitsbereich\01_Baugruppe\Übersicht.iam");
        var auftrag = Write(@"Aufträge\2026\26012 - Kunde\06_Zeichnungen\26012.idw");
        var fremd = Write(@"Vorlagen\Norm.ipt");

        var a = WorkspaceCheckIn.Locate(konstruktion)!;
        Assert.Equal(Path.Combine(_root, "Konstruktion"), a.Root);
        Assert.Equal("25007/Workspaces/Arbeitsbereich/01_Baugruppe", a.FolderPath);
        Assert.Equal("25007", a.OrderFolder);
        Assert.Equal("Übersicht.iam", a.FileName);
        Assert.Equal(WorkspaceCheckIn.FindWorkspaceRoot(konstruktion), a.Root);   // dieselbe Wurzel wie im Explorer

        var b = WorkspaceCheckIn.Locate(auftrag)!;
        Assert.Equal("26012 - Kunde/06_Zeichnungen", b.FolderPath);
        Assert.Equal("26012 - Kunde", b.OrderFolder);

        Assert.Null(WorkspaceCheckIn.Locate(fremd));
    }

    [Fact]
    public void Baugruppe_aus_dem_laufenden_Inventor_mit_Teilen_und_Normteil()
    {
        var asm = Write(@"Konstruktion\25007\01_Baugruppe\Übersicht.iam");
        var part = Write(@"Konstruktion\25007\02_Bauteile\Blech.ipt");
        var screw = Write(@"ContentCenter\ISO 4017 M8 x 20.ipt");
        var source = new FakeInventor
        {
            [asm] = new InventorFileInfo(asm, DocumentKind.Assembly, new Dictionary<string, string> { ["Part Number"] = "25007" },
                [new InventorReference(part, false), new InventorReference(screw, false)],
                Structure: [new InventorStructureEntry(part, 2, BomStructure.Normal, "1", 2), new InventorStructureEntry(screw, 8, BomStructure.Purchased, "2", 8)]),
            [part] = new InventorFileInfo(part, DocumentKind.Part, new Dictionary<string, string> { ["Description"] = "Blech 200x100x5" }, []),
            [screw] = new InventorFileInfo(screw, DocumentKind.Part,
                new Dictionary<string, string> { ["Part Number"] = "ISO 4017 - M8 x 20", [PdmPropertyNames.ContentFamily] = "ISO 4017" }, []),
        };

        var plan = WorkspaceCheckIn.Prepare(WorkspaceCheckIn.Locate(asm)!.Root, [asm], source: source, previews: new NoPreviews());
        var request = plan.Builder.BuildRequest();

        Assert.Equal(["Übersicht.iam", "Blech.ipt"], request.Files.Select(f => f.FileName));
        var top = request.Files[0];
        Assert.Equal("25007/01_Baugruppe", top.FolderPath);
        Assert.Single(top.References!);
        Assert.Equal(2, top.Structure!.Count);
        Assert.Equal(2, top.Structure[0].Occurrences);
        Assert.NotNull(top.Structure[1].Library);                     // Content-Center-Teil wird Bibliotheksteil
        Assert.Equal(8, top.Structure[1].Occurrences);
        Assert.Equal([asm, part, screw], source.Read_);                // nur ueber den gegebenen Leser, nicht ueber Apprentice
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("Apprentice"));
    }

    private sealed class FakeInventor : Dictionary<string, InventorFileInfo>, IInventorFileSource
    {
        public FakeInventor() : base(StringComparer.OrdinalIgnoreCase) { }

        public List<string> Read_ { get; } = new();

        public InventorFileInfo Read(string path)
        {
            Read_.Add(path);
            return this[path];
        }
    }

    private sealed class NoPreviews : IPreviewProvider
    {
        public byte[]? TryCreatePng(string filePath) => null;
    }
}
