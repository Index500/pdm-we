using System.IO;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Client.Windows.Tests;

/// <summary>Einchecken (0.56.0): Zeichnungen zu den Modellen finden - Referenzen zeigen nur von der Zeichnung zum Modell.</summary>
public sealed class FindDrawingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pdm-zeichnungen-" + Guid.NewGuid().ToString("N"));
    private readonly Fake _inventor = new();

    private sealed class Fake : Dictionary<string, InventorFileInfo>, IInventorFileSource
    {
        public Fake() : base(StringComparer.OrdinalIgnoreCase) { }

        public InventorFileInfo Read(string path) => TryGetValue(path, out var info) ? info : throw new IOException("nicht lesbar");
    }

    private string File_(string relative, params (string Path, bool Missing)[] references)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        _inventor[path] = new InventorFileInfo(path, DocumentKind.Drawing, new Dictionary<string, string>(),
            references.Select(r => new InventorReference(r.Path, r.Missing)).ToList());
        return path;
    }

    [Fact]
    public void Findet_nur_neue_Zeichnungen_der_gewaehlten_Modelle()
    {
        var asm = File_("25031 - Halle/01_Baugruppe/Halle.iam");
        var part = File_("25031 - Halle/02_Bauteile/Blech.ipt");
        var other = File_("25031 - Halle/02_Bauteile/Anderes.ipt");
        var ofAsm = File_("25031 - Halle/06_Zeichnungen/Halle.idw", (asm, false));
        var ofPart = File_("25031 - Halle/06_Zeichnungen/Blech.idw", (part, false));
        File_("25031 - Halle/06_Zeichnungen/Anderes.idw", (other, false));                     // anderes Modell
        File_("25031 - Halle/06_Zeichnungen/Fehlt.idw", (asm, true));                          // Referenz nicht aufgeloest
        File_("25031 - Halle/06_Zeichnungen/OldVersions/Halle.0001.idw", (asm, false));        // alte Staende
        File_("25031 - Halle/06_Zeichnungen/Veraltet/Halle_alt.idw", (asm, false));
        var chosen = File_("25031 - Halle/06_Zeichnungen/Gewaehlt.idw", (asm, false));         // schon im Check-in
        var unchanged = File_("25031 - Halle/06_Zeichnungen/Unveraendert.idw", (asm, false));  // schon im PDM
        var broken = File_("25031 - Halle/06_Zeichnungen/Kaputt.idw");
        _inventor.Remove(broken);
        File_("25032 - Fremd/06_Zeichnungen/Halle.idw", (asm, false));                         // anderer Auftrag

        var found = WorkspaceCheckIn.FindDrawings(_root, [asm, part, chosen], source: _inventor, skip: p => p == unchanged);

        Assert.Equal(new[] { ofPart, ofAsm }.Order(StringComparer.OrdinalIgnoreCase), found);
    }

    [Fact]
    public void Ohne_Modell_wird_nichts_gesucht()
    {
        var asm = File_("25031 - Halle/01_Baugruppe/Halle.iam");
        var drawing = File_("25031 - Halle/06_Zeichnungen/Halle.idw", (asm, false));

        Assert.Empty(WorkspaceCheckIn.FindDrawings(_root, [drawing], source: _inventor));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
