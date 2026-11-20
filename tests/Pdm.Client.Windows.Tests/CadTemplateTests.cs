using System.IO;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Client.Windows.Tests;

/// <summary>
/// „Neu mit PDM-Nummer“ (Explorer und Inventor-Add-in): aus welchem Nummernkreis der Dateiname kommt und in welchen
/// Unterordner des Auftrags die neue Datei vorgeschlagen wird.
/// </summary>
public sealed class CadTemplateTests : IDisposable
{
    private readonly string _order = Path.Combine(Path.GetTempPath(), "pdm-vorlagen-" + Guid.NewGuid().ToString("N"), "25033 - Autohaus");

    public CadTemplateTests() => Directory.CreateDirectory(_order);

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_order)!, recursive: true); } catch (IOException) { }
    }

    private static ProjectInfo Project(bool drawingNumbers) => new(
        Guid.NewGuid(), "25033", "Autohaus", "Günster", ProjectStatus.Open,
        drawingNumbers ? new Dictionary<string, string> { [ProjectSettings.DrawingNumbersKey] = "ja" } : new Dictionary<string, string>(),
        0, DateTime.UtcNow, "mw");

    [Theory]
    [InlineData(true, "Norm.ipt", "EN")]                      // Bauteile, Baugruppen und Inventor-Zeichnungen: EN-Kreis
    [InlineData(true, "Rahmen.iam", "EN")]
    [InlineData(false, "Norm.ipt", "EN")]                     // unabhaengig von der alten Projekteinstellung
    [InlineData(true, "Wagner_Vorlage_ZNG.idw", "EN")]        // 0.62.0: auch Zeichnungen, ZNG wird nicht mehr vergeben
    [InlineData(false, "Wagner_Vorlage_ZNG.idw", "EN")]
    [InlineData(false, "Halle.sza", "25033")]                 // HiCAD-Szene: Projektkreis (Plankopf hat kein Feld dafuer)
    [InlineData(true, "Zeichnungsliste.xlsx", "25033")]
    public void Nummernkreis_haengt_an_Projekt_und_Dateiart(bool drawingNumbers, string file, string expected) =>
        Assert.Equal(expected, CadTemplates.NumberKey(Project(drawingNumbers), file));

    /// <summary>
    /// 0.70.0 (Entscheidung 19): Heißt das Projekt nach der Sache, wäre „SCHALLSCHUTZWAND_01.sza“ kein brauchbarer
    /// Dateiname. Der Projektkreis läuft deshalb unter dem Kurzzeichen, wenn eines gepflegt ist.
    /// </summary>
    [Fact]
    public void Projektkreis_laeuft_unter_dem_Kurzzeichen()
    {
        var mitKurzzeichen = Project(drawingNumbers: false) with
        {
            Number = "SCHALLSCHUTZWAND",
            Attributes = new Dictionary<string, string> { [ProjectSettings.ShortKeyKey] = " SSW " },
        };

        Assert.Equal("SSW", CadTemplates.NumberKey(mitKurzzeichen, "Halle.sza"));
        Assert.Equal("EN", CadTemplates.NumberKey(mitKurzzeichen, "Rahmen.iam"));           // Bauteile bleiben beim EN-Kreis
        Assert.Equal("25033", CadTemplates.NumberKey(Project(drawingNumbers: false), "Halle.sza"));   // ohne Kurzzeichen wie bisher
    }

    [Theory]
    [InlineData("EN-10001.idw", "EN-10001")]                  // Zeichnung heisst wie ihr Modell
    [InlineData("EN-10001_2.idw", "EN-10001_2")]              // zweite Zeichnung zum selben Modell
    [InlineData("EN-10001_12.idw", "EN-10001_12")]
    [InlineData("EN-10001_2a.idw", null)]
    [InlineData("EN-10001_.idw", null)]
    [InlineData("ZNG-10001.idw", null)]
    public void Zeichnungsnummer_kommt_aus_dem_Namen(string file, string? expected) =>
        Assert.Equal(expected, PartNumbers.FromDrawingFileName(file));

    [Theory]
    [InlineData("EN-10001", 1, "EN-10001")]
    [InlineData("EN-10001", 2, "EN-10001_2")]
    [InlineData("EN-10001", 3, "EN-10001_3")]
    public void Weitere_Zeichnungen_zaehlen_hoch(string model, int index, string expected) =>
        Assert.Equal(expected, PartNumbers.ForDrawing(model, index));

    [Theory]
    [InlineData("EN-10001_2.idw", "EN-10001")]
    [InlineData("EN-10001.idw", "EN-10001")]
    [InlineData("25033_01.ipt", null)]
    public void Modell_zur_Zeichnungsnummer(string file, string? expected) => Assert.Equal(expected, PartNumbers.ModelOf(file));

    [Fact]
    public void Unterordner_folgt_der_Ablage_des_Auftrags()
    {
        Directory.CreateDirectory(Path.Combine(_order, "06_Zeichnungen", "01_Baugruppe"));
        Directory.CreateDirectory(Path.Combine(_order, "06_Zeichnungen", "02_Bauteile"));

        Assert.Equal("06_Zeichnungen", CadTemplates.SuggestSubFolder(_order, ".idw"));
        Assert.Equal("06_Zeichnungen", CadTemplates.SuggestSubFolder(_order, ".dwg"));
        Assert.Equal("06_Zeichnungen/01_Baugruppe", CadTemplates.SuggestSubFolder(_order, ".iam"));
        Assert.Equal("06_Zeichnungen/02_Bauteile", CadTemplates.SuggestSubFolder(_order, ".IPT"));
    }

    [Fact]
    public void Ohne_passende_Unterordner_bleibt_es_bei_06_Zeichnungen()
    {
        Assert.Equal("06_Zeichnungen", CadTemplates.SuggestSubFolder(_order, ".ipt"));

        Directory.CreateDirectory(Path.Combine(_order, "06_Zeichnungen"));
        Assert.Equal("06_Zeichnungen", CadTemplates.SuggestSubFolder(_order, ".iam"));
    }

    [Fact]
    public void Bauteilnummer_ist_immer_der_Dateiname()
    {
        var values = CadTemplates.NewFileValues("EN-10001.ipt", benennung: "", benennungTarget: Benennung, currentDescription: null);

        Assert.Equal([("Design Tracking Properties", "Part Number", "EN-10001")], values);
    }

    [Theory]
    [InlineData(1, "EN-10001")]
    [InlineData(2, "EN-10002")]
    [InlineData(90000, "EN-100000")]
    public void Bauteilnummern_laufen_ab_10001(long value, string expected) => Assert.Equal(expected, PartNumbers.Format(value));

    [Theory]
    [InlineData("EN-10001.ipt", "EN-10001")]
    [InlineData("en-10002.iam", "EN-10002")]
    [InlineData("EN-10001", "EN-10001")]          // auch die blosse Bauteilnummer aus den iProperties
    [InlineData("EN-10001_Kopie.ipt", null)]
    [InlineData("EN-123.ipt", null)]
    [InlineData("25033_01.ipt", null)]
    [InlineData("ZNG-10001.idw", null)]
    public void Bauteilnummer_kommt_aus_dem_Namen(string file, string? expected) => Assert.Equal(expected, PartNumbers.FromFileName(file));

    [Theory]
    [InlineData("EN-10001.ipt", true)]
    [InlineData("Blech.iam", true)]
    [InlineData("ZNG-10001.idw", false)]
    [InlineData("Halle.sza", false)]
    public void Nur_Bauteile_und_Baugruppen_bekommen_eine_Bauteilnummer(string file, bool expected) =>
        Assert.Equal(expected, PartNumbers.IsPartFile(file));

    [Fact]
    public void Benennung_geht_in_ihr_Feldziel_und_in_Description()
    {
        var values = CadTemplates.NewFileValues("25033_01.ipt", "  Konsole links  ", Benennung, currentDescription: "");

        Assert.Equal(
        [
            ("Design Tracking Properties", "Part Number", "25033_01"),
            ("Inventor User Defined Properties", "BENENNUNG3", "Konsole links"),
            ("Design Tracking Properties", "Description", "Konsole links"),
        ], values);
    }

    [Fact]
    public void Vorhandene_Description_der_Vorlage_bleibt_stehen()
    {
        var values = CadTemplates.NewFileValues("ZNG-10001.idw", "Grundriss", Benennung, currentDescription: "Text aus der Vorlage");

        Assert.DoesNotContain(values, v => v.Name == "Description");
        Assert.Contains(values, v => v is { Name: "BENENNUNG3", Value: "Grundriss" });
    }

    [Fact]
    public void Feldziel_kommt_aus_den_Definitionen_des_Servers()
    {
        var definitions = new[]
        {
            new FieldDefinitionInfo("index", "Index", FieldLevel.Document, FieldSource.Pdm, "Revision", "Inventor User Defined Properties|CAK_INDEX", null, 60),
            new FieldDefinitionInfo("benennung", "Inhalt / Benennung", FieldLevel.Document, FieldSource.Manual, null, "Inventor User Defined Properties|BENENNUNG3", null, 40),
            new FieldDefinitionInfo("planinhalt", "Planinhalt", FieldLevel.Sheet, FieldSource.Manual, null, null, "Blatt:_SZNATTRS04", 45),
        };

        Assert.Equal(Benennung, CadTemplates.InventorTarget(definitions, "benennung"));
        Assert.Null(CadTemplates.InventorTarget(definitions, "planinhalt"));
        Assert.Null(CadTemplates.InventorTarget(definitions, "gibtsnicht"));
    }

    private static (string Set, string Name) Benennung => ("Inventor User Defined Properties", "BENENNUNG3");

    /// <summary>Wie der Server sie seit 0.65.0 fuehrt: Im Schriftkopf steht die Auftragsnummer, die Projektnummer hat kein Ziel.</summary>
    private static FieldDefinitionInfo[] ProjectDefinitions =>
    [
        new("projektnummer", "Projektnummer", FieldLevel.Project, FieldSource.Project, "Number", null, null, 10),
        new("auftragsnummer", "Auftragsnummer", FieldLevel.Document, FieldSource.Manual, "Number", "Design Tracking Properties|Project", null, 11),
        new("kunde", "Kunde", FieldLevel.Document, FieldSource.Project, "Customer", "Inventor User Defined Properties|BENENNUNG1", null, 20),
        new("projektbezeichnung", "Projektbezeichnung", FieldLevel.Document, FieldSource.Project, "Name", "Inventor User Defined Properties|BENENNUNG2", null, 30),
    ];

    /// <summary>
    /// 0.66.0 (Entscheidung 19): Die neue Datei gehört dorthin, wo gerade gearbeitet wird - auch wenn der Ordner anders
    /// heißt als das Projekt (Konstruktion im Altprojekt, Auftragsnummer am Dokument). Der Auftragsordner des Projekts
    /// steht daneben zur Wahl; ist beides dasselbe, bleibt ein Eintrag.
    /// </summary>
    [Fact]
    public void Neue_Datei_geht_dorthin_wo_gearbeitet_wird()
    {
        var project = Project(drawingNumbers: false);
        var roots = new[] { Path.GetDirectoryName(_order)! };
        var konstruktion = Path.Combine(Path.GetDirectoryName(_order)!, "Konstruktion 25033");
        Directory.CreateDirectory(konstruktion);

        Assert.Equal([konstruktion, _order], CadTemplates.TargetFolders(project, konstruktion, roots));
        Assert.Equal([_order], CadTemplates.TargetFolders(project, _order + Path.DirectorySeparatorChar, roots));
        Assert.Equal([_order], CadTemplates.TargetFolders(project, null, roots));
        Assert.Equal([konstruktion], CadTemplates.TargetFolders(project, konstruktion, [Path.Combine(konstruktion, "leer")]));
    }

    /// <summary>Im Ordner, in dem gearbeitet wird, erfindet das PDM keine Ablage: ohne „06_Zeichnungen“ liegt die Datei darin.</summary>
    [Fact]
    public void Ohne_Zeichnungsordner_bleibt_die_Datei_im_Arbeitsordner()
    {
        Assert.Equal("", CadTemplates.SuggestSubFolder(_order, ".ipt", flatIfMissing: true));
        Assert.Equal("06_Zeichnungen", CadTemplates.SuggestSubFolder(_order, ".ipt"));

        Directory.CreateDirectory(Path.Combine(_order, "06_Zeichnungen", "02_Bauteile"));
        Assert.Equal("06_Zeichnungen/02_Bauteile", CadTemplates.SuggestSubFolder(_order, ".ipt", flatIfMissing: true));
    }

    /// <summary>0.64.0: Was beim Anlegen schon feststeht, kommt gleich in die Datei - sonst bleibt der Schriftkopf leer.</summary>
    [Fact]
    public void Projektfelder_gehen_in_die_neue_Datei()
    {
        var values = CadTemplates.ProjectValues(ProjectDefinitions, Project(drawingNumbers: false));

        Assert.Equal(
        [
            ("Design Tracking Properties", "Project", "25033"),      // Auftragsnummer, ohne eigenen Wert die Projektnummer
            ("Inventor User Defined Properties", "BENENNUNG1", "Günster"),
            ("Inventor User Defined Properties", "BENENNUNG2", "Autohaus"),
        ], values);
    }

    /// <summary>
    /// 0.70.1: Dieselbe Regel für Schriftkopf, Zeichnungsliste und ERP - die Auftragsnummer kommt aus dem Projekt,
    /// sein Attribut geht vor, sonst gilt die Projektnummer (Altprojekte bleiben damit unverändert).
    /// </summary>
    [Fact]
    public void Auftragsnummer_kommt_aus_dem_Projekt_sonst_die_Projektnummer()
    {
        var alt = Project(drawingNumbers: false);                                 // 25033, kein Attribut
        var benannt = alt with
        {
            Number = "SCHALLSCHUTZWAND",
            Attributes = new Dictionary<string, string> { [ProjectSettings.OrderNumberKey] = " 26033 " },
        };

        Assert.Equal("25033", ProjectSettings.OrderNumber(alt.Attributes, alt.Number));
        Assert.Equal("26033", ProjectSettings.OrderNumber(benannt.Attributes, benannt.Number));
        Assert.Contains(CadTemplates.ProjectValues(ProjectDefinitions, benannt), v => v is { Name: "Project", Value: "26033" });
    }

    [Fact]
    public void Projekt_ohne_Kunden_und_Felder_ohne_Ziel_bleiben_aussen_vor()
    {
        var ohneKunde = Project(drawingNumbers: false) with { Customer = null };

        Assert.DoesNotContain(CadTemplates.ProjectValues(ProjectDefinitions, ohneKunde), v => v.Name == "BENENNUNG1");
        Assert.Empty(CadTemplates.ProjectValues([ProjectDefinitions[0] with { InventorTarget = null }], ohneKunde));
    }

    [Fact]
    public void Vorschlagsliste_zeigt_zwei_Ebenen()
    {
        Directory.CreateDirectory(Path.Combine(_order, "06_Zeichnungen", "01_Baugruppe"));
        Directory.CreateDirectory(Path.Combine(_order, "03_Angebot"));

        Assert.Equal(["03_Angebot", "06_Zeichnungen", "06_Zeichnungen/01_Baugruppe"], CadTemplates.SubFolders(_order));
    }
}
