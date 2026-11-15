using System.Runtime.InteropServices;
using Pdm.Client;

namespace Pdm.Inventor;

/// <summary>
/// Automatisierung des Add-ins (Inventor: ApplicationAddIn.Automation). Dieselben Ablaeufe wie die Schaltflaechen, aber
/// ohne Meldungsfenster - das Ergebnis kommt als Text zurueck (bei Fehler mit "Fehler: "). Fuer Skripte und Probelaeufe.
/// Reine IDispatch-Schnittstelle: .NET 8 erzeugt keine Typbibliothek, VBScript braucht keine.
/// </summary>
[ComVisible(true)]
[Guid("6f3c8f0e-5b7a-4b2e-9d3c-2a1e7c4b9a01")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface IAddinAutomation
{
    [DispId(1)]
    string CheckIn();

    [DispId(2)]
    string Status();

    [DispId(3)]
    string PanelText();

    [DispId(4)]
    string Lock();

    [DispId(5)]
    string Unlock();

    [DispId(6)]
    string ApplyFields();

    [DispId(7)]
    string Submit(string changeNote);

    [DispId(8)]
    string SaveWarning();
}

/// <summary>Siehe <see cref="IAddinAutomation"/>.</summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
[ComDefaultInterface(typeof(IAddinAutomation))]
public sealed class AddinAutomation : IAddinAutomation
{
    private readonly PdmInventorAddin _addin;

    internal AddinAutomation(PdmInventorAddin addin) => _addin = addin;

    public string CheckIn() => Do(s =>
    {
        var outcome = s.CheckIn();
        return outcome.Text + (outcome.Warnings.Count > 0 ? " Hinweise: " + string.Join(" | ", outcome.Warnings.Distinct()) : "");
    });

    public string PanelText() => _addin.PanelText;

    public string Status() => Do(s =>
    {
        var (path, dirty) = s.ReadActive();
        var st = Task.Run(() => s.StatusAsync(path, dirty)).GetAwaiter().GetResult();
        if (st.Problem is not null) return st.Problem;
        if (st.Entry is not { } e) return $"Noch nicht im PDM ({st.Location!.FolderPath}/{st.Location.FileName})";
        return $"{e.Number} {AddinSession.StateText(e.State)} Version {e.Version} Ordner {e.FolderPath} " +
               (dirty ? "ungespeichert" : st.FileIsLatest == true ? "aktuell" : "lokal geaendert") +
               (e.LockedBy is { } by ? " ausgecheckt von " + by : "") +
               (st.FieldsToTransfer > 0 ? $" {st.FieldsToTransfer} Feld(er) offen" : "");
    }, refresh: false);

    public string Lock() => Do(s => s.Lock());

    public string Unlock() => Do(s => s.Unlock());

    public string ApplyFields() => Do(s =>
    {
        var (changed, number) = s.ApplyFields();
        return $"{number}: {changed} Feld(er) übernommen";
    });

    public string Submit(string changeNote) => Do(s => s.Submit(string.IsNullOrWhiteSpace(changeNote) ? null : changeNote.Trim()));

    /// <summary>Warnung, die beim Speichern des aktiven Dokuments kaeme (leer = keine).</summary>
    public string SaveWarning() => Do(s =>
    {
        var doc = _addin.ActiveDocument ?? throw new InvalidOperationException("Kein Dokument geöffnet.");
        return string.Join(" | ", s.SaveWarnings(AddinSession.SavedWith(doc)));
    }, refresh: false);

    private string Do(Func<AddinSession, string> work, bool refresh = true)
    {
        if (_addin.Session is not { } session) return "Fehler: Add-in nicht bereit.";
        try { return work(session); }
        catch (Exception ex) { return "Fehler: " + PdmInventorAddin.ErrorText(ex, "Befehl").Replace('\n', ' '); }
        finally { if (refresh) _addin.RefreshPanel(); }
    }
}
