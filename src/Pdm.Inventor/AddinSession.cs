using System.Collections.Concurrent;
using System.IO;
using Pdm.Client;
using Pdm.Client.Windows;
using Pdm.Contracts;
using Inv = Inventor;

namespace Pdm.Inventor;

/// <summary>Stand des aktiven Dokuments gegenueber dem PDM.</summary>
internal sealed record DocumentStatus(
    string? Path,
    WorkspaceLocation? Location,
    WorkspaceEntry? Entry,
    bool? FileIsLatest,
    bool Dirty,
    string? Problem,
    string? CurrentUser = null,
    int FieldsToTransfer = 0)
{
    /// <summary>Vom angemeldeten Benutzer ausgecheckt.</summary>
    public bool LockedByMe => Entry?.LockedBy is { } by && string.Equals(by, CurrentUser, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Ergebnis eines Check-ins fuer die Meldung an den Anwender.</summary>
internal sealed record CheckInOutcome(CheckInSummary Summary, IReadOnlyList<string> Warnings, bool Saved)
{
    public string Text
    {
        get
        {
            var files = Summary.Result.Files;
            var created = files.Count(f => f.Created);
            return $"Eingecheckt: {files.Count} Datei(en), davon {created} neu und {Summary.NewVersions} neue Version(en)" +
                   (Saved ? " (vorher gespeichert)." : ".");
        }
    }
}

/// <summary>
/// Logik des Add-ins. COM-Zugriffe nur auf dem Inventor-Thread; Serveraufrufe aus diesen Ablaeufen warten blockierend
/// (Task.Run, damit nichts auf den Inventor-Thread zurueck will). <see cref="StatusAsync"/> fragt nur den Server und laeuft
/// im Hintergrund.
/// </summary>
internal sealed class AddinSession(Inv.Application app, PdmClient client)
{
    private static readonly TimeSpan CacheAge = TimeSpan.FromSeconds(60);

    /// <summary>Stand je Auftragsordner (fuer die Warnung beim Speichern ohne Wartezeit).</summary>
    private readonly ConcurrentDictionary<string, (DateTime At, IReadOnlyList<WorkspaceEntry> Entries)> _entries = new(StringComparer.OrdinalIgnoreCase);

    private string? _me;

    public PdmClient Client { get; } = client;

    /// <summary>Aktives Dokument: Pfad und ungespeicherte Aenderungen (Inventor-Thread).</summary>
    public (string? Path, bool Dirty) ReadActive()
    {
        var doc = app.ActiveDocument;
        if (doc is null) return (null, false);
        var path = doc.FullFileName;
        return (string.IsNullOrWhiteSpace(path) ? "" : path, NeedsSave(doc));
    }

    public async Task<DocumentStatus> StatusAsync(string? path, bool dirty)
    {
        if (path is null) return new DocumentStatus(null, null, null, null, false, "Kein Dokument geöffnet.");
        if (path.Length == 0) return new DocumentStatus(path, null, null, null, dirty, "Noch nicht gespeichert. Bitte im Auftragsordner speichern.");
        if (WorkspaceCheckIn.Locate(path) is not { } location)
        {
            return new DocumentStatus(path, null, null, null, dirty, NotInOrderFolder);
        }
        var me = await MeAsync().ConfigureAwait(false);
        var entry = Find(await EntriesAsync(location.OrderFolder, refresh: true).ConfigureAwait(false), location);
        bool? latest = null;
        var fields = 0;
        if (entry is not null && File.Exists(path))
        {
            var hash = await Task.Run(() => FileHash.Sha256(path)).ConfigureAwait(false);
            latest = string.Equals(hash, entry.BlobHash, StringComparison.OrdinalIgnoreCase);
            if (entry.State == LifecycleState.InWork)
            {
                var plan = (await Client.GetTransferPlanAsync([entry.DocumentId], writer: CadSystem.Inventor).ConfigureAwait(false)).FirstOrDefault();
                fields = plan is { Allowed: true } ? plan.Values.Count : 0;
            }
        }
        return new DocumentStatus(path, location, entry, latest, dirty, null, me, fields);
    }

    // ------------------------------------------------------------------ Einchecken

    /// <summary>
    /// Aktives Dokument speichern (mit allen geaenderten abhaengigen Dateien) und einchecken - samt Teilen und Unterbaugruppen,
    /// bei Zeichnungen samt Modell. Laeuft auf dem Inventor-Thread; das Hochladen wartet blockierend.
    /// </summary>
    public CheckInOutcome CheckIn(IProgress<string>? progress = null, string comment = "Eingecheckt aus Inventor")
    {
        var (doc, path, location) = Active();

        var saved = false;
        if (NeedsSave(doc))
        {
            progress?.Report("Speichere …");
            doc.Save2(true, Type.Missing);
            saved = true;
            AddinLog.Info("Gespeichert: " + path);
        }

        progress?.Report("Lese Struktur …");
        var plan = WorkspaceCheckIn.Prepare(location.Root, [path], progress, new RunningInventorSource(app));
        progress?.Report("Lade ins PDM …");
        var summary = Wait(() => plan.Builder.ExecuteAsync(Client, comment));
        AddinLog.Info($"Eingecheckt: {path} -> {string.Join(", ", summary.Result.Files.Select(f => f.DocumentNumber + " V" + f.Version))}");
        foreach (var w in plan.Warnings) AddinLog.Info("Hinweis: " + w);
        _entries.TryRemove(location.OrderFolder, out _);
        return new CheckInOutcome(summary, plan.Warnings, saved);
    }

    // ------------------------------------------------------------------ Auschecken

    public string Lock()
    {
        var entry = RequireEntry();
        var doc = Wait(() => Client.LockAsync(entry.DocumentId));
        Forget(entry);
        AddinLog.Info("Ausgecheckt: " + doc.Number);
        return $"{doc.Number} ist für dich ausgecheckt. Andere können es jetzt nicht einchecken.";
    }

    public string Unlock()
    {
        var entry = RequireEntry();
        var doc = Wait(() => Client.UnlockAsync(entry.DocumentId));
        Forget(entry);
        AddinLog.Info("Sperre aufgehoben: " + doc.Number);
        return $"Sperre von {doc.Number} aufgehoben.";
    }

    // ------------------------------------------------------------------ Felder und Zur Pruefung

    /// <summary>
    /// PDM-Felder (Projekt, Kunde, Benennung, Index …) in die iProperties des geoeffneten Dokuments schreiben. Gespeichert wird
    /// nicht - das Dokument ist danach geaendert und wird mit dem naechsten Einchecken uebernommen.
    /// <paramref name="forSubmit"/>: mit dem kommenden Index (wie im HiCAD-Plugin).
    /// </summary>
    public (int Changed, string Number) ApplyFields(bool forSubmit = false, string? changeNote = null)
    {
        var (doc, _, _) = Active();
        var entry = RequireEntry();
        var plan = Wait(() => Client.GetTransferPlanAsync([entry.DocumentId], forSubmit: forSubmit, writer: CadSystem.Inventor, changeNote: changeNote)).Single();
        if (!plan.Allowed) throw new InvalidOperationException(plan.Reason ?? "Felder übernehmen ist nicht möglich.");
        int changed = InventorPropertyWriter.Apply(doc.PropertySets, InventorPropertyWriter.FromPlan(plan), entry.FileName);
        if (changed > 0)
        {
            try { doc.Update(); } catch (Exception ex) { AddinLog.Error("Aktualisieren nach Feldern", ex); }
        }
        AddinLog.Info($"Felder übernommen: {plan.Number} {changed} Wert(e)" + (forSubmit ? " (Zur Prüfung)" : ""));
        return (changed, plan.Number);
    }

    /// <summary>
    /// Zur Pruefung: kommenden Index und PDM-Felder in die iProperties, speichern, einchecken, Status „In Prüfung“.
    /// </summary>
    public string Submit(string? changeNote, IProgress<string>? progress = null)
    {
        var entry = RequireEntry();
        if (entry.State != LifecycleState.InWork)
        {
            throw new InvalidOperationException($"{entry.Number} ist {AddinSession.StateText(entry.State)} – zur Prüfung geht nur, was in Arbeit ist.");
        }
        progress?.Report("Übernehme Felder …");
        var (changed, _) = ApplyFields(forSubmit: true, changeNote);
        var checkIn = CheckIn(progress, "Zur Prüfung aus Inventor");
        progress?.Report("Zur Prüfung …");
        var result = Wait(() => Client.ChangeStateAsync(LifecycleAction.Submit, [entry.DocumentId], null, changeNote: changeNote)).Single();
        var index = Wait(() => Client.GetFieldsAsync(result.Id)).FirstOrDefault(f => f.Key == "index")?.Value ?? result.Revision;
        Forget(entry);
        AddinLog.Info($"Zur Prüfung: {result.Number}, kommender Index {index}");
        return $"{result.Number} ist zur Prüfung gegeben (kommender Index {index}). {changed} Feld(er) übernommen. {checkIn.Text}";
    }

    // ------------------------------------------------------------------ Warnung beim Speichern

    /// <summary>
    /// Warnungen fuer Dateien, deren Speichern verlorene Arbeit bedeutet (freigegeben, in Pruefung, von anderen ausgecheckt).
    /// Nutzt den zuletzt geholten Stand; fehlt er, wird hoechstens kurz beim Server nachgefragt. Ist der Server nicht
    /// erreichbar, wird nicht gewarnt - Speichern darf nie am PDM haengen.
    /// </summary>
    public IReadOnlyList<string> SaveWarnings(IEnumerable<string> paths)
    {
        var warnings = new List<string>();
        try
        {
            var me = _me ?? Wait(MeAsync, TimeSpan.FromSeconds(3));
            foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (WorkspaceCheckIn.Locate(path) is not { } location) continue;
                var entries = _entries.TryGetValue(location.OrderFolder, out var cached) && DateTime.UtcNow - cached.At < CacheAge
                    ? cached.Entries
                    : Wait(() => EntriesAsync(location.OrderFolder, refresh: true), TimeSpan.FromSeconds(3));
                if (Find(entries, location) is { } entry && SaveRules.Warning(entry, me) is { } warning) warnings.Add(warning);
            }
        }
        catch (Exception ex)
        {
            AddinLog.Info("Warnung beim Speichern übersprungen: " + ex.Message);
        }
        return warnings;
    }

    /// <summary>Pfade, die ein Speichern von <paramref name="doc"/> mit schreibt: das Dokument und seine geaenderten Referenzen.</summary>
    public static List<string> SavedWith(Inv.Document doc)
    {
        var paths = new List<string>();
        try
        {
            if (!string.IsNullOrWhiteSpace(doc.FullFileName)) paths.Add(doc.FullFileName);
            foreach (Inv.Document r in doc.AllReferencedDocuments)
            {
                if (r.Dirty && !string.IsNullOrWhiteSpace(r.FullFileName)) paths.Add(r.FullFileName);
            }
        }
        catch (Exception ex) { AddinLog.Error("Referenzen lesen", ex); }
        return paths;
    }

    // ------------------------------------------------------------------ Hilfen

    public const string NotInOrderFolder =
        "Die Datei liegt in keinem Auftragsordner. Das PDM erkennt das Projekt am Ordnernamen, der mit der Projektnummer beginnt " +
        "(z. B. „25007“ oder „26012 - Kunde“).";

    private (Inv.Document Doc, string Path, WorkspaceLocation Location) Active()
    {
        var doc = app.ActiveDocument ?? throw new InvalidOperationException("Kein Dokument geöffnet.");
        var path = doc.FullFileName;
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("Das Dokument ist noch nicht gespeichert. Bitte zuerst im Auftragsordner speichern.");
        }
        var location = WorkspaceCheckIn.Locate(path) ?? throw new InvalidOperationException(NotInOrderFolder + "\n\n" + path);
        return (doc, path, location);
    }

    /// <summary>PDM-Eintrag des aktiven Dokuments (frisch vom Server), sonst Fehler „zuerst einchecken“.</summary>
    private WorkspaceEntry RequireEntry()
    {
        var (_, _, location) = Active();
        return Find(Wait(() => EntriesAsync(location.OrderFolder, refresh: true)), location)
               ?? throw new InvalidOperationException("Das Dokument ist noch nicht im PDM. Bitte zuerst „Speichern und einchecken“.");
    }

    private async Task<IReadOnlyList<WorkspaceEntry>> EntriesAsync(string orderFolder, bool refresh)
    {
        if (!refresh && _entries.TryGetValue(orderFolder, out var cached)) return cached.Entries;
        var entries = await Client.GetWorkspaceAsync(orderFolder).ConfigureAwait(false);
        _entries[orderFolder] = (DateTime.UtcNow, entries);
        return entries;
    }

    private async Task<string?> MeAsync()
    {
        if (_me is not null) return _me;
        try { _me = (await Client.GetMeAsync().ConfigureAwait(false)).Login; }
        catch (Exception ex) { AddinLog.Info("Benutzer nicht ermittelt: " + ex.Message); }
        return _me;
    }

    private static WorkspaceEntry? Find(IReadOnlyList<WorkspaceEntry> entries, WorkspaceLocation location) =>
        entries.FirstOrDefault(e => string.Equals(e.FolderPath, location.FolderPath, StringComparison.OrdinalIgnoreCase)
                                    && string.Equals(e.FileName, location.FileName, StringComparison.OrdinalIgnoreCase));

    private void Forget(WorkspaceEntry entry) => _entries.TryRemove(entry.FolderPath.Split('/')[0], out _);

    /// <summary>Serveraufruf vom Inventor-Thread aus abwarten (im Threadpool, damit nichts auf diesen Thread zurueck will).</summary>
    private static T Wait<T>(Func<Task<T>> call) => Task.Run(call).GetAwaiter().GetResult();

    private static T Wait<T>(Func<Task<T>> call, TimeSpan timeout)
    {
        var task = Task.Run(call);
        if (!task.Wait(timeout)) throw new TimeoutException("Der PDM-Server antwortet nicht.");
        return task.GetAwaiter().GetResult();
    }

    private static bool NeedsSave(Inv.Document doc)
    {
        try
        {
            if (doc.Dirty) return true;
            foreach (Inv.Document r in doc.AllReferencedDocuments)
            {
                if (r.Dirty) return true;
            }
        }
        catch (Exception ex)
        {
            AddinLog.Error("Änderungen prüfen", ex);
        }
        return false;
    }

    public static string StateText(LifecycleState state) => state switch
    {
        LifecycleState.InWork => "In Arbeit",
        LifecycleState.InReview => "In Prüfung",
        LifecycleState.Released => "Freigegeben",
        LifecycleState.Obsolete => "Ungültig",
        _ => state.ToString(),
    };
}
