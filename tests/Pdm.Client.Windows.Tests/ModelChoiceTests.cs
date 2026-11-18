using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Client.Windows.Tests;

/// <summary>3D-Ansicht im Explorer: welches STEP gezeigt wird.</summary>
public sealed class ModelChoiceTests
{
    private static DocumentSummary Doc(string file, DocumentKind kind = DocumentKind.Assembly, CadSystem cad = CadSystem.Inventor, int version = 3, string revision = "002") =>
        new(Guid.NewGuid(), "D000010", "25031 - Werkstatt/01_Baugruppe", file, cad, kind, LifecycleState.Released, revision, version, null);

    private static DerivativeInfo Step(int version, bool current, string revision = "002", DerivativeFormat format = DerivativeFormat.Step,
        string? file = null, long size = 2_000_000) =>
        new(Guid.NewGuid(), Guid.NewGuid(), version, revision, true, format, file ?? $"25031_v{version}.stp", "hash" + version, size,
            new DateTime(2026, 11, version, 8, 0, 0, DateTimeKind.Utc), "alice", "Test", current);

    [Fact]
    public void Aktuelles_STEP_vor_veraltetem()
    {
        var current = Step(3, true);
        var choice = ModelChoice.Pick(Doc("25031.iam"), [Step(2, false, "001"), current, Step(3, true, format: DerivativeFormat.Dxf, file: "x.dxf")], null)!;
        Assert.Equal(current.BlobHash, choice.BlobHash);
        Assert.Null(choice.Banner);
        Assert.False(choice.ZUp);
        Assert.Contains("aus Version 3, Index 002", choice.Info);
        Assert.Contains("1,9 MB", choice.Info.Replace('.', ','));
        Assert.False(choice.IsLarge);
    }

    [Fact]
    public void Veraltet_HiCAD_mit_Z_oben_und_gross()
    {
        var choice = ModelChoice.Pick(Doc("Halle.SZA", DocumentKind.Scene, CadSystem.HiCad, version: 4, revision: "003"),
            [Step(3, false, size: 200_000_000)], null)!;
        Assert.StartsWith("Veraltet: Das Modell zeigt Version 3, Index 002, aktuell ist Version 4, Index 003.", choice.Banner);
        Assert.True(choice.ZUp);
        Assert.True(choice.IsLarge);
        Assert.False(choice.IsTooLarge);                                                          // 190 MB: geht noch
        Assert.True((choice with { Size = 600_000_000 }).IsTooLarge);                              // wie BV TAXI NAGEL (586 MB)
    }

    [Fact]
    public void Zeichnung_zeigt_ihre_Baugruppe_vor_einem_Teil()
    {
        static RelationInfo Rel(RelationType type, DocumentSummary doc) => new(type, doc, null, null);
        var part = Doc("Blech_1000.ipt", DocumentKind.Part);
        var asm = Doc("25031.iam");
        var pdf = Doc("Datenblatt.pdf", DocumentKind.Other, CadSystem.None);

        Assert.Equal(asm, ModelChoice.MainModel([Rel(RelationType.Drawing, part), Rel(RelationType.Drawing, asm), Rel(RelationType.Datasheet, pdf)]));
        Assert.Equal(part, ModelChoice.MainModel([Rel(RelationType.Drawing, part)]));
        Assert.Null(ModelChoice.MainModel([Rel(RelationType.Reference, asm), Rel(RelationType.Datasheet, pdf)]));   // nur Zeichnung-zu-Modell zaehlt
        Assert.Null(ModelChoice.MainModel([new RelationInfo(RelationType.Drawing, null, null, null)]));
    }

    [Fact]
    public void STEP_Dokument_zeigt_sich_selbst_und_ohne_STEP_nichts()
    {
        var own = ModelChoice.Pick(Doc("Lieferant.step", DocumentKind.Other, CadSystem.None), [], "abc", 1234)!;
        Assert.Equal("v-abc", own.Key);
        Assert.Equal(1234, own.Size);
        Assert.Null(ModelChoice.Pick(Doc("25031.iam"), [Step(3, true, format: DerivativeFormat.Pdf, file: "x.pdf")], null));
        Assert.True(ModelChoice.CanHaveModel(Doc("Halle.SZA", DocumentKind.Scene, CadSystem.HiCad)));
        Assert.False(ModelChoice.CanHaveModel(Doc("25031.idw", DocumentKind.Drawing)));
    }

    [Fact]
    public void Leichte_3D_Ansicht_wird_bevorzugt()
    {
        var step = Step(3, true, size: 600_000_000);
        var mesh = Step(3, true, format: DerivativeFormat.Mesh, file: "Halle_rev.002_3D.stl", size: 70_000_000);
        var oldMesh = Step(2, false, "001", format: DerivativeFormat.Mesh, file: "Halle_rev.001_3D.stl");

        var choice = ModelChoice.Pick(Doc("Halle.SZA", DocumentKind.Scene, CadSystem.HiCad), [step, mesh, oldMesh], null)!;
        Assert.Equal(mesh.BlobHash, choice.BlobHash);
        Assert.Equal("m-" + mesh.Id.ToString("N"), choice.Key);
        Assert.False(choice.IsTooLarge);                                                            // 67 MB statt 572 MB
        Assert.Contains("3D-Ansicht Halle_rev.002_3D.stl", choice.Info);
        Assert.Contains("(STEP 572,2 MB)", choice.Info.Replace('.', ','));

        // nur eine 3D-Ansicht eines aelteren Stands: dann das aktuelle STEP
        Assert.Equal(step.BlobHash, ModelChoice.Pick(Doc("Halle.SZA", DocumentKind.Scene, CadSystem.HiCad), [step, oldMesh], null)!.BlobHash);
        Assert.Equal(mesh, ModelChoice.MeshFor(step, [mesh with { FileName = "x.wrl" }, mesh]));            // nur STL/GLB
    }
}
