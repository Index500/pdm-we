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
    int FieldsToTransfer = 0,
    IReadOnlyList<DerivativeInfo>? Derivatives = null,
    int OpenJobs = 0,
    IReadOnlyList<string>? RepeatPartOrders = null)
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
        if (path.Length == 0)
        {
            return new DocumentStatus(path, null, null, null, dirty,
                "Noch nicht gespeichert. „Neu mit PDM-Nummer“ speichert es mit der nächsten Nummer im Auftragsordner.");
        }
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
        IReadOnlyList<DerivativeInfo>? derivatives = null;
        var openJobs = 0;
        if (entry is not null)
        {
            try
            {
                derivatives = await Client.GetDerivativesAsync(entry.DocumentId).ConfigureAwait(false);
                openJobs = (await Client.GetJobsAsync(entry.DocumentId, openOnly: true).ConfigureAwait(false)).Count;
            }
            catch (PdmClientException ex) { AddinLog.Info("Ableitungen nicht gelesen: " + ex.Problem.Message); }
        }
        // Wiederholteil (0.72.0): Welche Auftraege haengen daran? Das gehoert in die Leiste, bevor jemand es aendert.
        IReadOnlyList<string>? orders = null;
        if (entry is not null && location.IsRepeatPart)
        {
            try { orders = RepeatParts.Orders((await Client.GetWhereUsedAsync(entry.DocumentId).ConfigureAwait(false)).Select(w => w.FolderPath)); }
            catch (PdmClientException ex) { AddinLog.Info("Verwendung nicht gelesen: " + ex.Problem.Message); }
        }
        return new DocumentStatus(path, location, entry, latest, dirty, null, me, fields, derivatives, openJobs, orders);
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
        // Hinweise des Arbeitsplatzes und des Servers zusammen zeigen (0.69.0)
        var hints = plan.Warnings.Concat(summary.Result.Notes ?? []).ToList();
        foreach (var w in hints) AddinLog.Info("Hinweis: " + w);
        _entries.TryRemove(location.OrderFolder, out _);
        return new CheckInOutcome(summary, hints, saved);
    }

    // ------------------------------------------------------------------ Auschecken

    public string Lock()
    {
        var entry = RequireEntry();
        var doc = Wait(() => Client.LockAsync(entry.DocumentId));
        Forget(entry);
        AddinLog.Info("Ausgecheckt: " + doc.Number);
        return $"{doc.Number} ist für dich ausgecheckt. Andere können es jetzt nicht einchecken." + RepeatPartNote(entry);
    }

    /// <summary>
    /// Hinweis beim Auschecken eines Wiederholteils (0.72.0): Es gehoert keinem Auftrag, sondern wird von mehreren
    /// verwendet - eine Aenderung trifft sie alle. Scheitert die Abfrage, bleibt der Hinweis ohne Auftragsliste.
    /// </summary>
    private string RepeatPartNote(WorkspaceEntry entry)
    {
        if (!RepeatParts.Contains(entry.FolderPath)) return "";
        const string head = "\n\nWiederholteil: Es gehört keinem Auftrag. ";
        try
        {
            var orders = RepeatParts.Orders(Wait(() => Client.GetWhereUsedAsync(entry.DocumentId)).Select(w => w.FolderPath));
            return orders.Count == 0
                ? head + "Zurzeit verwendet es keine Baugruppe."
                : head + $"Eine Änderung wirkt in diesen Aufträgen: {string.Join(", ", orders)}. "
                       + "Soll der bisherige Stand dort bleiben, zuerst im Explorer „Neuer Index“.";
        }
        catch (Exception ex)
        {
            AddinLog.Info("Verwendung nicht gelesen: " + ex.Message);
            return head + "Eine Änderung wirkt in allen Aufträgen, die es verwenden.";
        }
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
        // Nur Zeichnungen brauchen danach ein Update, damit der Schriftkopf die neuen Werte zeigt. Bei Bauteilen und
        // Baugruppen aendert ein Update nichts an den iProperties - es laesst Inventor aber ueber eine gesperrte
        // Konstruktionsansichtsdarstellung meckern (0.69.1).
        if (changed > 0 && doc.DocumentType == Inv.DocumentTypeEnum.kDrawingDocumentObject)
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

    // ------------------------------------------------------------------ Ableitungen (Stufe 3)

    /// <summary>Ableitungen fuer die neueste Version anfordern (PDF, DWG, STEP, DXF je nach Art); erzeugt werden sie vom Worker.</summary>
    public string RequestDerivatives()
    {
        var entry = RequireEntry();
        var jobs = Wait(() => Client.RequestDerivativesAsync([entry.DocumentId]));
        AddinLog.Info($"Ableitungen angefordert: {entry.Number} {string.Join(", ", jobs.Select(j => j.Format))}");
        return jobs.Count == 0
            ? $"{entry.Number}: keine neuen Aufträge – die Ableitungen sind schon da oder in Arbeit."
            : $"{entry.Number}: {jobs.Count} Ableitung(en) angefordert ({string.Join(", ", jobs.Select(j => j.Format.ToString().ToUpperInvariant()))}). " +
              "Der Worker erzeugt sie; das Statusfenster zeigt sie, sobald sie fertig sind.";
    }

    /// <summary>Ableitung aus dem Tresor holen (temporaerer Ordner) und mit dem Standardprogramm oeffnen.</summary>
    public string OpenDerivative(DerivativeInfo derivative)
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PdmWE", "Ableitungen");
        Directory.CreateDirectory(dir);
        var file = System.IO.Path.Combine(dir, derivative.FileName);
        Wait(async () => { await Client.DownloadBlobAsync(derivative.BlobHash, file).ConfigureAwait(false); return 0; });
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
        return file;
    }

    // ------------------------------------------------------------------ Umbenennen / Verschieben (Stufe 3)

    /// <summary>Ordner, die es im Auftragsordner des aktiven Dokuments im PDM schon gibt (Vorschlag im Dialog).</summary>
    public IReadOnlyList<string> KnownFolders()
    {
        var (_, _, location) = Active();
        return Wait(() => EntriesAsync(location.OrderFolder, refresh: false)).Select(e => e.FolderPath)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public (WorkspaceEntry Entry, RenamePlan Plan) RenamePreview(string folderPath, string fileName)
    {
        var entry = RequireEntry();
        return (entry, Wait(() => DocumentRename.PreviewAsync(Client, entry.DocumentId, folderPath, fileName)));
    }

    /// <summary>
    /// Umbenennen aus Inventor: Alle geoeffneten Dokumente muessen gespeichert sein - sie werden geschlossen (die Datei muss frei
    /// sein, Verwender bekommen die Referenz nachgezogen), danach wieder geoeffnet, das umbenannte Dokument unter neuem Namen.
    /// </summary>
    public string Rename(RenamePlan plan, InventorThread thread, IProgress<string> progress)
    {
        var (_, path, location) = Active();
        var dirty = OpenDocuments().Where(d => d.Dirty).Select(d => System.IO.Path.GetFileName(d.FullFileName)).ToList();
        if (dirty.Count > 0)
        {
            throw new InvalidOperationException("Bitte zuerst speichern und einchecken – ungespeichert sind: " + string.Join(", ", dirty.Take(10)));
        }
        var visible = VisiblePaths(path);
        app.Documents.CloseAll(false);
        RenameOutcome? outcome = null;
        try
        {
            var editing = thread.Editing(new RunningInventorEditing(app));
            var source = thread.Source(new RunningInventorSource(app));
            outcome = thread.Run(() => DocumentRename.RunAsync(Client, plan, null, editing, source, null, progress));
        }
        finally
        {
            Reopen(visible, path, outcome?.NewPath);
            _entries.TryRemove(location.OrderFolder, out _);
        }
        AddinLog.Info($"Umbenannt: {plan.Number} {plan.OldFolderPath}/{plan.OldFileName} -> {plan.FolderPath}/{plan.FileName} (V{outcome.Plan.NewVersion})");
        return $"{plan.Number} heißt jetzt {plan.FolderPath}/{plan.FileName} (Version {outcome.Plan.NewVersion})."
               + (outcome.CheckIn is { } c ? $" {c.NewVersions} Baugruppe(n)/Zeichnung(en) mit nachgezogener Referenz eingecheckt." : "")
               + (outcome.Notes.Count > 0 ? "\n\nHinweise:\n• " + string.Join("\n• ", outcome.Notes.Distinct().Take(10)) : "");
    }

    // ------------------------------------------------------------------ Kopieren (Stufe 3)

    public CopyPlan CopyPlan(bool includeDrawings = true)
    {
        var entry = RequireEntry();
        return Wait(() => Client.GetCopyPlanAsync(new CopyPlanRequest(entry.DocumentId, includeDrawings)));
    }

    public IReadOnlyList<ProjectInfo> Projects() => Wait(() => Client.GetProjectsAsync());

    /// <summary>Kopie anlegen (Inhalte aus dem Tresor, Referenzen und iProperties im laufenden Inventor) und die Wurzel oeffnen.</summary>
    public string Copy(CopyPlan plan, IReadOnlyList<CopyItem> items, string workspaceRoot, InventorThread thread, IProgress<string> progress, bool open)
    {
        var editing = thread.Editing(new RunningInventorEditing(app));
        var source = thread.Source(new RunningInventorSource(app));
        var outcome = thread.Run(() => DocumentCopy.RunAsync(Client, plan, items, workspaceRoot, null, editing, editing, source, null, progress));
        var top = outcome.Copies.FirstOrDefault(c => c.Source.IsRoot);
        var resaved = "";
        if (open && top is not null)
        {
            try
            {
                var doc = RunningInventorEditing.Silent(app, () => app.Documents.Open(top.Path, true));
                // Inventor aktualisiert beim ersten sichtbaren Oeffnen die Pfade zu Originalen in anderen Ordnern (Probelauf 16.11.2026):
                // gleich speichern und einchecken, damit die Kopie nicht mit „ungespeichert“ startet
                if (NeedsSave(doc))
                {
                    var checkIn = CheckIn(progress, "Kopie in Inventor geöffnet und gespeichert");
                    resaved = $"\nDie Kopie wurde in Inventor geöffnet, gespeichert und eingecheckt ({checkIn.Summary.NewVersions} neue Version).";
                }
            }
            catch (Exception ex) { AddinLog.Error("Kopie öffnen", ex); }
        }
        AddinLog.Info($"Kopiert: {string.Join(", ", outcome.Copies.Select(c => $"{c.Source.Number}->{c.Number}"))}");
        return $"{outcome.Copies.Count} Datei(en) kopiert" + (top is null ? "." : $", {top.Source.Number} → {top.Number} {System.IO.Path.GetFileName(top.Path)}.") + resaved
               + "\n\n" + string.Join("\n", outcome.Copies.Take(20).Select(c => $"{c.Source.Number} {c.Source.FileName}  →  {c.Number} {System.IO.Path.GetFileName(c.Path)}"))
               + (outcome.Notes.Count > 0 ? "\n\nHinweise:\n• " + string.Join("\n• ", outcome.Notes.Distinct().Take(10)) : "");
    }

    // ------------------------------------------------------------------ Neu mit PDM-Nummer

    /// <summary>Aktives Dokument, solange es noch nicht gespeichert ist: Anzeigename und Endung; sonst null.</summary>
    public (string Name, string Extension)? UnsavedActive()
    {
        var doc = app.ActiveDocument;
        if (doc is null || !string.IsNullOrWhiteSpace(doc.FullFileName)) return null;
        string? extension = doc.DocumentType switch
        {
            Inv.DocumentTypeEnum.kPartDocumentObject => ".ipt",
            Inv.DocumentTypeEnum.kAssemblyDocumentObject => ".iam",
            Inv.DocumentTypeEnum.kDrawingDocumentObject => ".idw",
            Inv.DocumentTypeEnum.kPresentationDocumentObject => ".ipn",
            _ => null,
        };
        return extension is null ? null : (doc.DisplayName, extension);
    }

    /// <summary>
    /// Auftragsordner, in dem gerade gearbeitet wird (0.66.0, Entscheidung 19): der des aktiven Dokuments; ist das noch
    /// nicht gespeichert, der des ersten geoeffneten Dokuments mit Pfad - meist die Baugruppe, zu der das neue Teil
    /// gehoert. Eine neue Datei gehoert dorthin, auch wenn der Ordner anders heisst als das gewaehlte Projekt
    /// (Konstruktion im Altprojekt, Auftragsnummer am Dokument). null, wenn nichts davon im Arbeitsbereich liegt.
    /// </summary>
    public string? WorkingOrderFolder()
    {
        foreach (var path in OpenPaths())
        {
            if (WorkspaceCheckIn.Locate(path) is { } location) return System.IO.Path.Combine(location.Root, location.OrderFolder);
        }
        return null;
    }

    /// <summary>Pfade der geoeffneten Dokumente, das aktive zuerst; ungespeicherte bleiben aussen vor.</summary>
    private IEnumerable<string> OpenPaths()
    {
        var (active, _) = ReadActive();
        if (!string.IsNullOrEmpty(active)) yield return active!;
        var paths = new List<string>();
        try
        {
            foreach (Inv.Document d in app.Documents)
            {
                var path = d.FullFileName;
                if (!string.IsNullOrWhiteSpace(path) && !string.Equals(path, active, StringComparison.OrdinalIgnoreCase)) paths.Add(path);
            }
        }
        catch (Exception ex) { AddinLog.Error("Geöffnete Dokumente lesen", ex); }
        foreach (var path in paths) yield return path;
    }

    /// <summary>Projekt des aktiven Dokuments (am Auftragsordner im Pfad erkannt) als Vorauswahl im Dialog, sonst null.</summary>
    public ProjectInfo? ActiveProject(IReadOnlyList<ProjectInfo> projects)
    {
        var (path, _) = ReadActive();
        if (string.IsNullOrEmpty(path) || WorkspaceCheckIn.Locate(path) is not { } location) return null;
        return projects.FirstOrDefault(p => location.OrderFolder.StartsWith(p.Number, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Neu mit PDM-Nummer: Der Dateiname ist die naechste Nummer des Projekts (25031_01), bei Zeichnungen nummerierter
    /// Projekte die fortlaufende Zeichnungsnummer (ZNG-10001). Entweder wird das aktive, noch nicht gespeicherte Dokument
    /// so im Auftragsordner gespeichert, oder eine Vorlage dorthin kopiert und geoeffnet. Danach wird eingecheckt.
    /// </summary>
    public string NewWithNumber(NewFileChoice choice, IProgress<string>? progress = null)
    {
        var orderFolder = System.IO.Path.GetFullPath(choice.OrderFolder);
        var targetFolder = choice.SubFolder.Length == 0
            ? orderFolder
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(orderFolder, choice.SubFolder.Replace('/', System.IO.Path.DirectorySeparatorChar)));
        if (!targetFolder.StartsWith(orderFolder, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Der Unterordner muss im Auftragsordner liegen: " + choice.SubFolder);
        }

        Inv.Document? doc = null;
        string extension;
        if (choice.Template is null)
        {
            doc = app.ActiveDocument ?? throw new InvalidOperationException("Kein Dokument geöffnet.");
            if (!string.IsNullOrWhiteSpace(doc.FullFileName))
            {
                throw new InvalidOperationException(
                    "Das aktive Dokument ist schon gespeichert und im PDM geführt.\n"
                    + "Eine geänderte Fassung als eigenes Teil (mit eigener Nummer, das Original bleibt) gibt „Kopieren …“.\n"
                    + "Nur einen anderen Namen oder Ordner gibt „Umbenennen …“.");
            }
            extension = UnsavedActive()?.Extension
                ?? throw new InvalidOperationException("Diese Art von Dokument kann das PDM nicht mit einer Nummer anlegen.");
        }
        else
        {
            extension = System.IO.Path.GetExtension(choice.Template.Path).ToLowerInvariant();
        }

        Directory.CreateDirectory(targetFolder);
        string target;
        // Eine Zeichnung heisst wie das Modell, das sie darstellt (0.62.0); nur ohne Modell bekommt sie eine eigene Nummer
        if (doc is not null && DrawingNumbers.IsDrawingFile("neu" + extension) && DrawingModel(doc) is { } model)
        {
            target = FreeDrawingPath(targetFolder, orderFolder, model, extension);
            AddinLog.Info($"Zeichnung zu Modell {model}: {System.IO.Path.GetFileName(target)}");
        }
        else
        {
            var key = CadTemplates.NumberKey(choice.Project, "neu" + extension);
            do
            {
                var number = Wait(() => Client.NextNumberAsync(key));
                target = System.IO.Path.Combine(targetFolder, number + extension);
            } while (File.Exists(target));
        }

        var fileName = System.IO.Path.GetFileName(target);
        if (doc is not null)
        {
            progress?.Report("Speichere " + fileName + " …");
            doc.SaveAs(target, false);
            AddinLog.Info("Neu mit PDM-Nummer gespeichert: " + target);
            WriteNewFileProperties(doc, fileName, choice.Benennung, choice.Project, progress);
            var checkIn = CheckIn(progress, "Neu angelegt in Inventor");
            var number = SetNewFields(checkIn.Summary, target, choice.Benennung, progress);
            return $"Gespeichert als {fileName}" + (choice.SubFolder.Length > 0 ? " in " + choice.SubFolder : "") + $" ({number}).\n"
                   + $"Bauteilnummer {System.IO.Path.GetFileNameWithoutExtension(target)}"
                   + (choice.Benennung.Length > 0 ? $", Benennung „{choice.Benennung}“" : "") + ".\n" + checkIn.Text;
        }

        var template = choice.Template!;
        progress?.Report("Lege " + fileName + " an …");
        File.Copy(template.Path, target);
        File.SetAttributes(target, File.GetAttributes(target) & ~FileAttributes.ReadOnly);
        // Nummer und Benennung gehoeren vor dem ersten Check-in in die Datei: dafuer die Kopie kurz in Inventor oeffnen
        var copy = RunningInventorEditing.Silent(app, () => app.Documents.Open(target, choice.Open));
        try
        {
            WriteNewFileProperties(copy, fileName, choice.Benennung, choice.Project, progress);
            copy.Save2(true, Type.Missing);
        }
        finally
        {
            if (!choice.Open)
            {
                try { copy.Close(true); } catch (Exception ex) { AddinLog.Error("Vorlage schließen", ex); }
            }
        }
        var plan = WorkspaceCheckIn.Prepare(System.IO.Path.GetDirectoryName(orderFolder)!, [target], progress, new RunningInventorSource(app));
        progress?.Report("Lade ins PDM …");
        var summary = Wait(() => plan.Builder.ExecuteAsync(Client, $"Neu aus Vorlage „{template.Name}“"));
        _entries.TryRemove(System.IO.Path.GetFileName(orderFolder), out _);
        AddinLog.Info($"Neu aus Vorlage „{template.Name}“: {target} -> {summary.Result.Files.First().DocumentNumber}");
        var created = SetNewFields(summary, target, choice.Benennung, progress);
        return $"{fileName} aus „{template.Name}“ angelegt und als {created} eingecheckt.\n"
               + $"Bauteilnummer {System.IO.Path.GetFileNameWithoutExtension(target)}"
               + (choice.Benennung.Length > 0 ? $", Benennung „{choice.Benennung}“" : "") + ".";
    }

    /// <summary>
    /// Nummer des Modells, das eine (noch nicht gespeicherte) Zeichnung darstellt: die erste Referenz mit EN-Nummer.
    /// null, wenn die Zeichnung noch keine Ansicht hat oder das Modell keine EN-Nummer traegt.
    /// </summary>
    private static string? DrawingModel(Inv.Document doc)
    {
        try
        {
            // Die Zeichnung einer Baugruppe verweist auch auf deren Teile: Die Baugruppe zaehlt, sonst das erste Modell
            // mit Nummer (0.68.1) - vorher entschied die Reihenfolge der Referenzen.
            string? first = null;
            foreach (Inv.Document r in doc.ReferencedDocuments)
            {
                if (PartNumbers.FromFileName(System.IO.Path.GetFileName(r.FullFileName)) is not { } number) continue;
                if (r.DocumentType == Inv.DocumentTypeEnum.kAssemblyDocumentObject) return number;
                first ??= number;
            }
            return first;
        }
        catch (Exception ex) { AddinLog.Error("Modell der Zeichnung lesen", ex); }
        return null;
    }

    /// <summary>
    /// Freier Name fuer die Zeichnung zu einem Modell: EN-10001.idw, sonst EN-10001_2, _3 … Geprueft werden der
    /// Auftragsordner auf der Platte und alle Dateien dieses Auftrags im PDM (die zweite Zeichnung kann woanders liegen).
    /// </summary>
    private string FreeDrawingPath(string targetFolder, string orderFolder, string model, string extension)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var e in Wait(() => EntriesAsync(System.IO.Path.GetFileName(orderFolder), refresh: true))) taken.Add(e.FileName);
        }
        catch (Exception ex) { AddinLog.Info("Vorhandene Zeichnungen nicht geprüft: " + ex.Message); }
        for (var i = 1; i <= 99; i++)
        {
            var name = PartNumbers.ForDrawing(model, i) + extension;
            var path = System.IO.Path.Combine(targetFolder, name);
            if (!File.Exists(path) && !taken.Contains(name)) return path;
        }
        throw new InvalidOperationException($"Zu {model} gibt es schon 99 Zeichnungen.");
    }

    /// <summary>
    /// Bauteilnummer (Part Number) = Dateiname, also die Nummer aus dem PDM, und die Benennung in ihr Feldziel. Geschrieben
    /// wird in das geoeffnete Dokument; gespeichert wird hier nicht (das erledigt der Check-in bzw. der Aufrufer).
    /// </summary>
    private void WriteNewFileProperties(Inv.Document doc, string fileName, string benennung, ProjectInfo project, IProgress<string>? progress)
    {
        try
        {
            progress?.Report("Schreibe Bauteilnummer, Benennung und Projekt …");
            var definitions = Wait(() => Client.GetFieldDefinitionsAsync());
            var target = CadTemplates.InventorTarget(definitions, FieldKeys.Benennung);
            dynamic sets = doc.PropertySets;
            string? description = null;
            try { description = Convert.ToString(sets.Item(CadTemplates.DesignTracking).Item("Description").Value); }
            catch (Exception) { /* Eigenschaft fehlt: dann wird sie geschrieben */ }
            // Projektfelder gehoeren gleich mit hinein (0.64.0): Der Schriftkopf ist damit ab dem ersten Speichern vollstaendig
            var values = CadTemplates.NewFileValues(fileName, benennung, target, description)
                .Concat(CadTemplates.ProjectValues(definitions, project)).ToList();
            var written = InventorPropertyWriter.Apply(sets, values, fileName);
            AddinLog.Info($"Neu angelegt: {written} von {values.Count} iProperty/-ies geschrieben "
                          + $"({string.Join(", ", values.Select(v => v.Name + " = " + v.Value))}); gleiche Werte bleiben unberührt.");
        }
        catch (Exception ex)
        {
            // Die Datei ist schon gespeichert - lieber ohne Nummer im Schriftkopf weiterlaufen als den Vorgang abbrechen
            AddinLog.Error("Bauteilnummer und Benennung schreiben", ex);
        }
    }

    /// <summary>
    /// Nach dem Check-in dasselbe im PDM: Benennung als Feld, und bei Modellen die Sachnummer = Bauteilnummer. Zeichnungen
    /// tragen in der Part Number die Zeichnungsnummer, die das PDM schon aus dem Dateinamen kennt.
    /// </summary>
    /// <returns>Dokumentnummer der neuen Datei (D000123).</returns>
    private string SetNewFields(CheckInSummary summary, string target, string benennung, IProgress<string>? progress)
    {
        var created = summary.Result.Files.FirstOrDefault(f => string.Equals(System.IO.Path.GetFullPath(f.ClientId), target, StringComparison.OrdinalIgnoreCase))
                      ?? summary.Result.Files.First();
        var values = new Dictionary<string, string?>();
        if (benennung.Length > 0) values["benennung"] = benennung;
        if (!DrawingNumbers.IsDrawingFile(target)) values["sachnummer"] = System.IO.Path.GetFileNameWithoutExtension(target);
        if (values.Count > 0)
        {
            try
            {
                progress?.Report("Setze die Felder im PDM …");
                Wait(() => Client.SetFieldsAsync(created.DocumentId, values));
            }
            catch (Exception ex)
            {
                AddinLog.Error("Felder im PDM setzen", ex);
            }
        }
        return created.DocumentNumber;
    }

    private List<Inv.Document> OpenDocuments()
    {
        var list = new List<Inv.Document>();
        foreach (Inv.Document d in app.Documents) list.Add(d);
        return list;
    }

    /// <summary>Sichtbare Dokumente, das aktive zuletzt (es soll nach dem Wiederoeffnen wieder vorn sein).</summary>
    private List<string> VisiblePaths(string active)
    {
        var list = new List<string>();
        foreach (Inv.Document d in app.Documents.VisibleDocuments)
        {
            if (!string.IsNullOrWhiteSpace(d.FullFileName) && !string.Equals(d.FullFileName, active, StringComparison.OrdinalIgnoreCase)) list.Add(d.FullFileName);
        }
        list.Add(active);
        return list;
    }

    private void Reopen(IEnumerable<string> paths, string renamedFrom, string? renamedTo)
    {
        foreach (var p in paths)
        {
            var target = renamedTo is not null && string.Equals(System.IO.Path.GetFullPath(p), System.IO.Path.GetFullPath(renamedFrom), StringComparison.OrdinalIgnoreCase)
                ? renamedTo
                : p;
            if (!File.Exists(target)) continue;
            try { RunningInventorEditing.Silent(app, () => app.Documents.Open(target, true)); }
            catch (Exception ex) { AddinLog.Error("Wieder öffnen " + target, ex); }
        }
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
        "(z. B. „25007“ oder „26012 - Kunde“). Teile, die in mehreren Aufträgen verwendet werden, gehören in den Ordner " +
        "„" + RepeatParts.FolderName + "“ neben die Auftragsordner.";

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
