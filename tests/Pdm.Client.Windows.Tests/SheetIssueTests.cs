namespace Pdm.Client.Windows.Tests;

/// <summary>Ausgabe je Blatt (0.53.0): Vermerk im Umlauf und Anzeige im Dialog.</summary>
public sealed class SheetIssueTests
{
    [Fact]
    public void Vermerk_nennt_die_Blaetter()
    {
        Assert.Equal("Blatt 2 (einzeln)", SheetIssue.Note([2], null));
        Assert.Equal("Blätter 1, 3 (einzeln) · für die Montage", SheetIssue.Note([3, 1, 3], " für die Montage "));
        Assert.Equal("nur Notiz", SheetIssue.Note(null, "nur Notiz"));               // Gesamt-PDF: Notiz bleibt
        Assert.Null(SheetIssue.Note([], null));
    }

    [Fact]
    public void Blattbezeichnung_mit_Namen_nur_wenn_er_mehr_sagt()
    {
        Assert.Equal("Blatt 2 – Grundriss", SheetIssue.Label(2, "Grundriss"));
        Assert.Equal("Blatt 2", SheetIssue.Label(2, "2"));
        Assert.Equal("Blatt 1", SheetIssue.Label(1, null));
    }
}
