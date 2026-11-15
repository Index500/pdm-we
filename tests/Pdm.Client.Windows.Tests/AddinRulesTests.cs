using System.Runtime.InteropServices;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Client.Windows.Tests;

/// <summary>Inventor-Add-in Stufe 2: Warnung beim Speichern und Schreiben der PDM-Felder in ein geoeffnetes Dokument.</summary>
public sealed class AddinRulesTests
{
    private static WorkspaceEntry Entry(LifecycleState state, string? lockedBy = null) =>
        new(Guid.NewGuid(), "D000007", "25007/02_Bauteile", "Blech.ipt", 3, "abc", 10, DateTime.UtcNow, state, lockedBy);

    [Theory]
    [InlineData(LifecycleState.InWork, null, null)]
    [InlineData(LifecycleState.InWork, @"WAGNER\mwagner", null)]                 // eigene Sperre: alles gut
    [InlineData(LifecycleState.InWork, @"wagner\MWAGNER", null)]                 // Gross-/Kleinschreibung egal
    [InlineData(LifecycleState.InWork, @"WAGNER\kollege", @"von WAGNER\kollege ausgecheckt")]
    [InlineData(LifecycleState.Released, null, "freigegeben")]
    [InlineData(LifecycleState.InReview, null, "in Prüfung")]
    [InlineData(LifecycleState.Obsolete, null, "ungültig")]
    public void Warnung_beim_Speichern(LifecycleState state, string? lockedBy, string? expected)
    {
        var warning = SaveRules.Warning(Entry(state, lockedBy), @"WAGNER\mwagner");

        if (expected is null) Assert.Null(warning);
        else
        {
            Assert.NotNull(warning);
            Assert.Contains(expected, warning);
            Assert.StartsWith("D000007 Blech.ipt", warning);
        }
    }

    [Fact]
    public void Felder_werden_nur_bei_Abweichung_geschrieben_und_eigene_Eigenschaften_angelegt()
    {
        var design = new FakeSet { ["Description"] = new FakeProperty("Blech 200x100x5"), ["Project"] = new FakeProperty("alt") };
        var custom = new FakeSet();
        var sets = new FakeSets { ["Design Tracking Properties"] = design, [InventorPropertyWriter.CustomSet] = custom };

        var written = InventorPropertyWriter.Apply(sets,
        [
            ("Design Tracking Properties", "Description", " Blech 200x100x5 "),   // gleich (Leerzeichen egal) -> nicht anfassen
            ("Design Tracking Properties", "Project", "25007"),
            (InventorPropertyWriter.CustomSet, "Kunde", "Autohaus Günster"),
        ], "Blech.ipt");

        Assert.Equal(2, written);
        Assert.Equal(0, design["Description"].Sets);
        Assert.Equal("25007", design["Project"].Value);
        Assert.Equal("Autohaus Günster", custom["Kunde"].Value);
    }

    [Fact]
    public void Unbekannte_Standard_Eigenschaft_wird_verstaendlich_gemeldet()
    {
        var sets = new FakeSets { ["Design Tracking Properties"] = new FakeSet() };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            InventorPropertyWriter.Apply(sets, [("Design Tracking Properties", "Gibtsnicht", "x")], "Blech.ipt"));
        Assert.Contains("Gibtsnicht", ex.Message);

        var missingSet = Assert.Throws<InvalidOperationException>(() =>
            InventorPropertyWriter.Apply(sets, [("Fremder Satz", "A", "x")], "Blech.ipt"));
        Assert.Contains("Blech.ipt", missingSet.Message);
    }

    // Nachbau der Inventor-Objekte, so weit Apply sie anspricht (Item, Add, Value)

    public sealed class FakeSets : Dictionary<string, FakeSet>
    {
        public FakeSet Item(string name) => TryGetValue(name, out var s) ? s : throw new COMException("fehlt");
    }

    public sealed class FakeSet : Dictionary<string, FakeProperty>
    {
        public FakeProperty Item(string name) => TryGetValue(name, out var p) ? p : throw new COMException("fehlt");

        public FakeProperty Add(object value, string name) => this[name] = new FakeProperty(value);
    }

    public sealed class FakeProperty(object? value)
    {
        private object? _value = value;

        public int Sets { get; private set; }

        public object? Value
        {
            get => _value;
            set { _value = value; Sets++; }
        }
    }
}
