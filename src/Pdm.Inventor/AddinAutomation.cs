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

    [DispId(9)]
    string RenameTo(string folderPath, string fileName);

    [DispId(10)]
    string CopyTo(string projectNumber, string skipFileNames);

    [DispId(11)]
    string Derive();

    [DispId(12)]
    string Derivatives();

    [DispId(13)]
    string NewWithNumber(string projectNumber, string subFolder, string templatePath, string benennung);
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

    public string RenameTo(string folderPath, string fileName) => Do(s =>
    {
        var (_, plan) = s.RenamePreview(folderPath, fileName);
        return s.Rename(plan, _addin.Thread!, new Progress<string>(_ => { })).Replace('\n', ' ');
    });

    /// <summary>Kopie mit den Vorschlaegen des Dialogs (alles aus dem Auftragsordner, ausser den mit ";" genannten Dateinamen).</summary>
    public string CopyTo(string projectNumber, string skipFileNames) => Do(s =>
    {
        var plan = s.CopyPlan();
        var order = Pdm.Client.Windows.LocalWorkspace.FindOrderFolder(projectNumber) ?? throw new InvalidOperationException("Auftragsordner " + projectNumber + " fehlt.");
        var skip = (skipFileNames ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var root = plan.Files.First(f => f.IsRoot);
        var sourceOrder = root.FolderPath.Split('/', 2)[0];
        var target = s.Projects().FirstOrDefault(p => p.Number.Equals(projectNumber, StringComparison.OrdinalIgnoreCase));
        var drawingNumbers = Pdm.Contracts.ProjectSettings.UsesDrawingNumbers(target?.Attributes);
        var items = plan.Files.Where(f => f.IsRoot || (f.FolderPath.StartsWith(sourceOrder, StringComparison.OrdinalIgnoreCase) && !skip.Contains(f.FileName)))
            .Select(f => new Pdm.Client.Windows.CopyItem(f, Pdm.Client.Windows.DocumentCopy.SuggestFolder(f.FolderPath, System.IO.Path.GetFileName(order)),
                Pdm.Client.Windows.DocumentCopy.SuggestName(f.FileName, Pdm.Client.Windows.DocumentCopy.ProjectNumberOf(sourceOrder), projectNumber, drawingNumbers))).ToList();
        return s.Copy(plan, items, System.IO.Path.GetDirectoryName(order)!, _addin.Thread!, new Progress<string>(_ => { }), open: true).Replace('\n', ' ');
    });

    /// <summary>
    /// Neu mit PDM-Nummer ohne Dialog: leerer <paramref name="templatePath"/> = das aktive, noch nicht gespeicherte
    /// Dokument speichern; sonst Vorlage (voller Pfad oder Name aus der Vorlagenliste). Leerer
    /// <paramref name="subFolder"/> = Vorschlag nach Art der Datei.
    /// </summary>
    public string NewWithNumber(string projectNumber, string subFolder, string templatePath, string benennung) => Do(s =>
    {
        var number = (projectNumber ?? "").Trim();
        var project = s.Projects().FirstOrDefault(p => p.Number.Equals(number, StringComparison.OrdinalIgnoreCase))
                      ?? throw new InvalidOperationException("Projekt " + number + " gibt es nicht.");
        var order = Pdm.Client.Windows.LocalWorkspace.FindOrderFolder(project.Number)
                    ?? throw new InvalidOperationException("Auftragsordner " + number + " fehlt.");
        Pdm.Client.Windows.TemplateFile? template = null;
        var wanted = (templatePath ?? "").Trim();
        if (wanted.Length > 0)
        {
            template = Pdm.Client.Windows.CadTemplates.Find(Pdm.Client.Windows.CadTemplates.InventorExtensions)
                           .FirstOrDefault(t => t.Path.Equals(wanted, StringComparison.OrdinalIgnoreCase) || t.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                       ?? (System.IO.File.Exists(wanted)
                           ? new Pdm.Client.Windows.TemplateFile(System.IO.Path.GetFileName(wanted), wanted, "Datei")
                           : throw new InvalidOperationException("Vorlage nicht gefunden: " + wanted));
        }
        var extension = template is not null ? System.IO.Path.GetExtension(template.Path) : s.UnsavedActive()?.Extension ?? "";
        var folder = string.IsNullOrWhiteSpace(subFolder) ? Pdm.Client.Windows.CadTemplates.SuggestSubFolder(order, extension) : subFolder.Trim();
        return s.NewWithNumber(new NewFileChoice(project, order, folder.Replace('\\', '/').Trim('/'), template, (benennung ?? "").Trim(), Open: true),
            new Progress<string>(_ => { })).Replace('\n', ' ');
    });

    public string Derive() => Do(s => s.RequestDerivatives());

    public string Derivatives() => Do(s =>
    {
        var (path, dirty) = s.ReadActive();
        var st = Task.Run(() => s.StatusAsync(path, dirty)).GetAwaiter().GetResult();
        return string.Join(" | ", (st.Derivatives ?? []).Select(d => $"{d.Format} V{d.Version} {(d.Current ? "aktuell" : "veraltet")} {d.FileName}")) + $" | offen: {st.OpenJobs}";
    }, refresh: false);

    private string Do(Func<AddinSession, string> work, bool refresh = true)
    {
        if (_addin.Session is not { } session) return "Fehler: Add-in nicht bereit.";
        try { return work(session); }
        catch (Exception ex) { return "Fehler: " + PdmInventorAddin.ErrorText(ex, "Befehl").Replace('\n', ' '); }
        finally { if (refresh) _addin.RefreshPanel(); }
    }
}
