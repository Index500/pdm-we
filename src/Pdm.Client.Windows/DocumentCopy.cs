using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>Eine zu kopierende Datei: Quelle aus dem Kopiersatz und Ziel im PDM (Ordner mit Auftragsordner vorn, Dateiname).</summary>
public sealed record CopyItem(CopySource Source, string FolderPath, string FileName)
{
    public string TargetPath => FolderPath.TrimEnd('/') + "/" + FileName;
}

/// <summary>Eine entstandene Kopie.</summary>
public sealed record CopyResult(CopySource Source, Guid DocumentId, string Number, string Path);

public sealed record CopyOutcome(IReadOnlyList<CopyResult> Copies, CheckInSummary CheckIn, IReadOnlyList<string> Notes);

/// <summary>
/// Kopieren mit neuer Nummer auf dem Arbeitsplatz:
/// 1. Ziele pruefen (im PDM und im Auftragsordner noch frei, keine doppelten Namen).
/// 2. Inhalte der neuesten Versionen aus dem Tresor unter dem neuen Namen in den Auftragsordner laden
///    (nicht die lokalen Dateien - die koennen nicht eingecheckte Aenderungen haben).
/// 3. In kopierten Baugruppen/Zeichnungen die Referenzen auf die Kopien umbiegen; nicht kopierte Teile bleiben die Originale.
/// 4. iProperties: Bauteilnummer folgt dem neuen Dateinamen (wenn sie bisher dem alten entsprach), der Index wird geleert.
/// 5. Einchecken: die Kopien werden neue Dokumente mit eigener Nummer; Beziehung „Kopie von …“ zum Original.
/// Scheitert etwas vor dem Einchecken oder das Einchecken selbst, werden die neuen Dateien wieder entfernt.
/// </summary>
public static partial class DocumentCopy
{
    public const string CopySuffix = "_Kopie";

    /// <summary>
    /// Platzhalter im Namensvorschlag fuer Bauteile mit EN-Nummer: Die Kopie bekommt eine eigene, frische Bauteilnummer.
    /// Geholt wird sie erst beim Kopieren (<see cref="RunAsync"/>), damit das Blaettern im Dialog keine Nummern verbraucht.
    /// Der Anwender kann den Platzhalter im Dialog durch einen eigenen Namen ersetzen.
    /// </summary>
    public const string NewPartNumber = "(neue EN-Nummer)";

    /// <summary>
    /// Dasselbe fuer Zeichnungen mit Nummer (0.61.0). Die Kopie heisst wie das mitkopierte Modell (0.62.0); gibt es keins
    /// im Kopiersatz, bekommt sie eine eigene Nummer.
    /// </summary>
    public const string NewDrawingNumber = "(neue Zeichnungsnummer)";

    /// <summary>Name, der noch eine Bauteilnummer bekommt (siehe <see cref="NewPartNumber"/>).</summary>
    public static bool NeedsPartNumber(string fileName) =>
        Path.GetFileNameWithoutExtension(fileName).Trim().Equals(NewPartNumber, StringComparison.OrdinalIgnoreCase);

    /// <summary>Name, der noch eine Zeichnungsnummer bekommt (siehe <see cref="NewDrawingNumber"/>).</summary>
    public static bool NeedsDrawingNumber(string fileName) =>
        Path.GetFileNameWithoutExtension(fileName).Trim().Equals(NewDrawingNumber, StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- Vorschlaege fuer Ordner und Namen

    /// <summary>
    /// Begleitdateien, die Inventor selbst erzeugt und verwaltet (Simulation im Ordner „AIP\FEA“: Netz, Ergebnisse,
    /// Zwischenstaende). Sie sind keine Konstruktion, bekommen keine Nummer und werden beim Kopieren nicht
    /// vorgeschlagen - die Kopie rechnet ihre Simulation neu. Ankreuzen kann man sie weiterhin (0.68.0).
    /// </summary>
    public static bool IsSimulationFile(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".fmsh" or ".fres" or ".fwiz" or ".fins" or ".fsat" or ".ftes";

    /// <summary>
    /// Derselbe Auftrag? Die Projektnummer vorn entscheidet ("25031 - Autohaus" und "25031 - Autohaus (Halle 2)" sind
    /// derselbe Auftrag); hat einer der beiden Ordner keine Nummer, zaehlt der Name.
    /// </summary>
    public static bool SameOrder(string sourceOrderFolder, string targetOrderFolder) =>
        ProjectNumberOf(sourceOrderFolder) is { } s && ProjectNumberOf(targetOrderFolder) is { } t
            ? string.Equals(s, t, StringComparison.OrdinalIgnoreCase)
            : string.Equals(sourceOrderFolder, targetOrderFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Vorauswahl im Kopierdialog (0.71.0).
    ///
    /// <paramref name="reuseUnchanged"/> - Variante im selben Auftrag: Nur die Wurzel wird kopiert und bekommt eine neue
    /// EN-Nummer. Die Teile darunter sind unveraendert, bleiben dieselben Dokumente und behalten ihre Nummer; die Kopie
    /// verwendet sie mit. Wird so ein Teil spaeter doch anders, kopiert man es einzeln (frische EN-Nummer) und ersetzt es
    /// in der Kopie. Vorher bekam auch bei einer Variante jedes Teil eine neue Nummer.
    ///
    /// Sonst - anderer Auftrag: alles aus dem Auftragsordner des Originals. Weiterverwenden hiesse hier, dass die
    /// Baugruppe des neuen Auftrags auf Dateien im alten zeigt - genau die Querverweise, die das PDM aufloesen soll.
    ///
    /// Nicht vorgewaehlt sind in beiden Faellen Dateien aus anderen Ordnern (Normteile aus der Bibliothek), Wiederholteile
    /// (0.72.0 - sie werden ueberall weiterverwendet und nie kopiert, ausser man kopiert genau sie) und die Begleitdateien
    /// der Simulation (0.68.0). Eine Zeichnung ist dabei, wenn ihr Modell mitkopiert wird.
    /// </summary>
    /// <returns>Die Dokumente aus dem Kopiersatz, die der Dialog ankreuzt.</returns>
    public static HashSet<Guid> Preselect(CopyPlan plan, string sourceOrderFolder, bool reuseUnchanged, bool includeDrawings)
    {
        bool InOrder(CopySource s) => s.FolderPath.Split('/', 2)[0].Equals(sourceOrderFolder, StringComparison.OrdinalIgnoreCase);
        // Ein Wiederholteil unter der Wurzel bleibt dasselbe Dokument - auch wenn man eine Variante aus dem
        // Wiederholteil-Ordner selbst kopiert. Nur die Wurzel bekommt eine neue Nummer.
        bool Reused(CopySource s) => !s.IsRoot && RepeatParts.Contains(s.FolderPath);
        var copies = plan.Files
            .Where(f => !f.IsDrawing && (f.IsRoot || (!reuseUnchanged && InOrder(f) && !Reused(f) && !IsSimulationFile(f.FileName))))
            .Select(f => f.DocumentId)
            .ToHashSet();
        if (!includeDrawings) return copies;
        foreach (var d in plan.Files.Where(f => f.IsDrawing && InOrder(f) && !IsSimulationFile(f.FileName)))
        {
            // Die Zeichnung einer Baugruppe verweist auch auf deren Teile - mitkopiert wird sie, sobald eins ihrer
            // Modelle kopiert wird; die Zeichnung eines weiterverwendeten Teils bleibt beim Original.
            if ((!reuseUnchanged && !Reused(d)) || d.Children.Any(copies.Contains)) copies.Add(d.DocumentId);
        }
        return copies;
    }

    /// <summary>
    /// Hauptmodell einer Zeichnung unter den mitkopierten Modellen (0.68.1): Die Zeichnung einer Baugruppe verweist auch
    /// auf deren Teile - massgeblich ist das kopierte Wurzelelement, sonst eine Baugruppe, sonst das erste Modell.
    /// Vorher entschied die Reihenfolge der Referenzen, und die Zeichnung bekam die Nummer eines beliebigen Teils.
    /// </summary>
    public static CopySource? MainModel(IEnumerable<CopySource> models)
    {
        var list = models as IReadOnlyList<CopySource> ?? models.ToList();
        return list.FirstOrDefault(m => m.IsRoot)
               ?? list.FirstOrDefault(m => m.Kind == DocumentKind.Assembly)
               ?? list.FirstOrDefault();
    }

    /// <summary>Projektnummer vorn im Auftragsordner ("25031 - Autohaus" -> "25031"), sonst null.</summary>
    public static string? ProjectNumberOf(string orderFolder) => LeadingNumber().Match(orderFolder) is { Success: true } m ? m.Value : null;

    /// <summary>Gleicher Unterordner im Ziel-Auftragsordner.</summary>
    public static string SuggestFolder(string sourceFolderPath, string targetOrderFolder)
    {
        var parts = sourceFolderPath.Split('/', 2);
        return parts.Length == 1 ? targetOrderFolder : targetOrderFolder + "/" + parts[1];
    }

    /// <summary>
    /// Anderer Auftrag und der Name beginnt mit der alten Projektnummer: Nummer tauschen ("25031_03.ipt" -> "26012_03.ipt").
    /// Sonst "_Kopie" anhaengen. Dateien, die nach ihrer Nummer heissen, bekommen stattdessen einen Platzhalter fuer eine
    /// frische Nummer (<see cref="NewPartNumber"/>, <see cref="NewDrawingNumber"/>).
    /// </summary>
    public static string SuggestName(string fileName, string? sourceNumber, string? targetNumber)
    {
        // Die Kopie eines Bauteils ist ein eigenes Teil und bekommt eine eigene Nummer aus dem PDM (0.60.0). Seit 0.67.0
        // auch dann, wenn das Original noch einen Klartextnamen aus der Zeit davor traegt - sonst muesste man die Nummer
        // hinterher von Hand nachholen und dabei raten, welche frei ist.
        if (PartNumbers.IsPartFile(fileName)) return NewPartNumber + Path.GetExtension(fileName);
        // Inventor-Zeichnung: Nummer des mitkopierten Modells, sonst eine eigene (0.62.0). HiCAD-Szenen bleiben aussen vor.
        if (PartNumbers.IsNumbered(fileName)) return NewDrawingNumber + Path.GetExtension(fileName);
        if (sourceNumber is { Length: > 0 } s && targetNumber is { Length: > 0 } t && !string.Equals(s, t, StringComparison.OrdinalIgnoreCase)
            && fileName.StartsWith(s, StringComparison.OrdinalIgnoreCase) && (fileName.Length == s.Length || !char.IsDigit(fileName[s.Length])))
        {
            return t + fileName[s.Length..];
        }
        return Path.GetFileNameWithoutExtension(fileName) + CopySuffix + Path.GetExtension(fileName);
    }

    // ---------------------------------------------------------------- Ablauf

    public static async Task<CopyOutcome> RunAsync(PdmClient client, CopyPlan plan, IReadOnlyList<CopyItem> items, string workspaceRoot,
        IReadOnlyList<string>? roots = null, IReferenceReplacer? replacer = null, IPropertyFileWriter? properties = null,
        IInventorFileSource? source = null, IPreviewProvider? previews = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (items.Count == 0) throw new InvalidOperationException("Nichts zu kopieren.");
        var root = Path.GetFullPath(workspaceRoot);
        items = await WithPartNumbersAsync(client, items, progress, ct).ConfigureAwait(false);

        // ---- 1. Ziele pruefen
        var problems = new List<string>();
        foreach (var dup in items.GroupBy(i => i.TargetPath, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            problems.Add($"{dup.Key}: {dup.Count()} Dateien bekämen denselben Namen");
        }
        foreach (var i in items)
        {
            if (!string.Equals(Path.GetExtension(i.FileName), Path.GetExtension(i.Source.FileName), StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{i.FileName}: die Endung muss bleiben ({Path.GetExtension(i.Source.FileName)})");
            }
        }
        foreach (var taken in await client.ExistingPathsAsync(items.Select(i => i.TargetPath), ct).ConfigureAwait(false))
        {
            problems.Add($"{taken}: gibt es im PDM schon");
        }
        var target = items.ToDictionary(i => i.Source.DocumentId, i => LocalPath(root, i.FolderPath, i.FileName));
        problems.AddRange(target.Values.Where(File.Exists).Select(p => $"{p}: gibt es im Auftragsordner schon"));
        if (problems.Count > 0) throw new CopyRejectedException("Die Kopie lässt sich so nicht anlegen.", problems);

        // Ziel des PDM-Feldes „Index“ in Inventor (Standard: CAK_INDEX) - die Kopie startet ohne Index
        var index = (await client.GetFieldDefinitionsAsync(ct).ConfigureAwait(false)).FirstOrDefault(d => d.Key == "index")?.InventorTarget?.Split('|', 2) is [var set, var name]
            ? (set, name) : ((string Set, string Name)?)null;

        var created = new List<string>();
        var createdDirs = new List<string>();
        var notes = new List<string>();
        var bySource = items.ToDictionary(i => i.Source.DocumentId);
        var sources = items.Select(i => i.Source).ToList();
        try
        {
            // ---- 2. Inhalte aus dem Tresor
            foreach (var i in items)
            {
                var path = target[i.Source.DocumentId];
                progress?.Report($"Lade {i.Source.FileName} als {i.FileName} ...");
                var dir = Path.GetDirectoryName(path)!;
                if (!Directory.Exists(dir))
                {
                    createdDirs.Add(dir);
                    Directory.CreateDirectory(dir);
                }
                created.Add(path);
                await client.DownloadBlobAsync(i.Source.BlobHash, path, ct).ConfigureAwait(false);
                if (!string.Equals(FileHash.Sha256(path), i.Source.BlobHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException($"Download von {i.Source.FileName} ist beschädigt.");
                }
                File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
            }

            // ---- 3./4. Referenzen und iProperties (nur Inventor)
            var inventor = items.Where(i => i.Source.CadSystem == CadSystem.Inventor).ToList();
            // kopierte Kinder -> Kopie; nicht kopierte -> Original im Arbeitsbereich (in der Datei steht der Pfad vom letzten
            // Speichern, der muss nicht der heutige sein - sonst zeigte die Kopie auf eine Datei ausserhalb des Auftrags)
            var all = plan.Files.ToDictionary(f => f.DocumentId);
            var order = plan.Files.Select((f, i) => (f.DocumentId, i)).ToDictionary(x => x.DocumentId, x => x.i);
            var refWork = inventor
                .Select(i => (Item: i, Map: i.Source.Children.Where(all.ContainsKey)
                    .Select(c => (Old: OriginalPath(root, roots, all[c]),
                                  New: target.TryGetValue(c, out var copy) ? copy : LocalWorkspace.FindFile(all[c].FolderPath, all[c].FileName, roots)?.Path))
                    .Where(m => m.New is not null).Select(m => (m.Old, New: m.New!)).ToList()))
                .Where(x => x.Map.Count > 0)
                .OrderBy(x => x.Item.Source.IsDrawing ? 1 : 0).ThenByDescending(x => order[x.Item.Source.DocumentId]).ToList();
            var propWork = inventor.Select(i => (Item: i, Values: PropertyChanges(i, index))).Where(x => x.Values.Count > 0).ToList();
            // erst die iProperties, dann die Referenzen - und Kinder vor Eltern, Zeichnungen zuletzt: Was referenziert, wird nach dem
            // Referenzierten gespeichert, sonst fragt Inventor beim Oeffnen „Baugruppe aktualisieren?“ (Probelauf 16.11.2026)
            if (propWork.Count > 0)
            {
                using var own = properties is null ? new InventorPropertyWriter() : null;
                var w = properties ?? own!;
                foreach (var (item, values) in propWork)
                {
                    progress?.Report($"Passe die iProperties von {item.FileName} an ...");
                    w.Write(target[item.Source.DocumentId], values);
                }
            }
            if (refWork.Count > 0)
            {
                using var own = replacer is null ? new InventorReferenceFixer() : null;
                var r = replacer ?? own!;
                foreach (var (item, map) in refWork)
                {
                    progress?.Report($"Biege die Referenzen in {item.FileName} auf die Kopien um ...");
                    var n = r.Replace(target[item.Source.DocumentId], map);
                    if (n < map.Count) notes.Add($"{item.FileName}: {n} von {map.Count} Referenzen umgebogen – bitte in Inventor prüfen");
                }
            }

            // ---- 5. Einchecken
            progress?.Report("Checke die Kopien ein ...");
            var checkIn = WorkspaceCheckIn.Prepare(root, items.Select(i => target[i.Source.DocumentId]).ToList(), progress, source, previews);
            notes.AddRange(checkIn.Warnings);
            var first = sources.FirstOrDefault(s => s.IsRoot) ?? sources[0];
            var summary = await checkIn.Builder.ExecuteAsync(client, $"Kopie von {first.Number} {first.FileName}", progress: progress, ct: ct).ConfigureAwait(false);

            var byPath = summary.Result.Files.ToDictionary(f => Path.GetFullPath(f.ClientId), StringComparer.OrdinalIgnoreCase);
            var copies = new List<CopyResult>();
            foreach (var i in items)
            {
                var path = target[i.Source.DocumentId];
                if (!byPath.TryGetValue(Path.GetFullPath(path), out var f)) { notes.Add($"{i.FileName}: wurde nicht eingecheckt"); continue; }
                copies.Add(new CopyResult(i.Source, f.DocumentId, f.DocumentNumber, path));
            }
            created.Clear();        // ab hier gehoeren die Dateien zum PDM

            foreach (var c in copies)
            {
                try
                {
                    await client.AddRelationAsync(new RelationCreateRequest(c.DocumentId, null, c.Source.DocumentId, RelationType.Other,
                        $"Kopie von {c.Source.Number} Version {c.Source.Version}"), ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is PdmClientException or HttpRequestException)
                {
                    notes.Add($"{c.Number}: Beziehung „Kopie von {c.Source.Number}“ nicht angelegt ({ex.Message})");
                }
            }
            return new CopyOutcome(copies, summary, notes);
        }
        finally
        {
            foreach (var p in created) { try { File.Delete(p); } catch (Exception) { } }
            foreach (var d in Enumerable.Reverse(createdDirs))
            {
                try { if (created.Count > 0 && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch (Exception) { }
            }
        }
    }

    private static string LocalPath(string root, string folderPath, string fileName) =>
        Path.Combine([root, .. folderPath.Split('/', StringSplitOptions.RemoveEmptyEntries), fileName]);

    /// <summary>Wo das Original liegt - so steht es (meist) als Referenz in der Datei; sonst greift der eindeutige Dateiname.</summary>
    private static string OriginalPath(string root, IReadOnlyList<string>? roots, CopySource s) =>
        LocalWorkspace.FindFile(s.FolderPath, s.FileName, roots)?.Path ?? LocalPath(root, s.FolderPath, s.FileName);

    /// <summary>
    /// Platzhalter durch frische Nummern ersetzen - erst jetzt vom Server geholt. Zuerst die Modelle, denn eine
    /// mitkopierte Zeichnung heisst wie ihr Modell (EN-10001.idw, die zweite zum selben Modell EN-10001_2); nur eine
    /// Zeichnung ohne mitkopiertes Modell bekommt eine eigene Nummer.
    /// </summary>
    private static async Task<IReadOnlyList<CopyItem>> WithPartNumbersAsync(PdmClient client, IReadOnlyList<CopyItem> items,
        IProgress<string>? progress, CancellationToken ct)
    {
        if (!items.Any(i => NeedsPartNumber(i.FileName) || NeedsDrawingNumber(i.FileName))) return items;
        progress?.Report("Hole Nummern …");
        var names = new Dictionary<Guid, string>();             // Quelldokument -> neuer Dateiname
        var models = new Dictionary<Guid, string>();            // kopiertes Modell -> seine neue Nummer
        foreach (var item in items.Where(i => NeedsPartNumber(i.FileName)))
        {
            var number = await client.NextNumberAsync(PartNumbers.Key, ct).ConfigureAwait(false);
            models[item.Source.DocumentId] = number;
            names[item.Source.DocumentId] = number + Path.GetExtension(item.FileName);
        }
        var perModel = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var bySource = items.ToDictionary(i => i.Source.DocumentId, i => i.Source);
        foreach (var item in items.Where(i => NeedsDrawingNumber(i.FileName)))
        {
            // Die Zeichnung einer Baugruppe verweist auch auf deren Teile. Massgeblich ist ihr Hauptmodell: das
            // kopierte Wurzelelement, sonst eine Baugruppe, sonst das erste mitkopierte Modell (0.68.1). Vorher zaehlte
            // die Reihenfolge der Referenzen - so bekam die Zeichnung der Baugruppe die Nummer eines ihrer Bleche.
            var children = item.Source.Children
                .Select(c => bySource.GetValueOrDefault(c))
                .Where(c => c is not null && models.ContainsKey(c.DocumentId))
                .Select(c => c!)
                .ToList();
            var main = MainModel(children);
            var model = main is null
                ? await client.NextNumberAsync(PartNumbers.Key, ct).ConfigureAwait(false)
                : models[main.DocumentId];
            perModel[model] = perModel.GetValueOrDefault(model) + 1;
            names[item.Source.DocumentId] = PartNumbers.ForDrawing(model, perModel[model]) + Path.GetExtension(item.FileName);
        }
        return items.Select(i => names.TryGetValue(i.Source.DocumentId, out var name) ? i with { FileName = name } : i).ToList();
    }

    /// <summary>Bauteilnummer folgt dem neuen Namen (wenn sie dem alten entsprach); Index der Kopie leer.</summary>
    public static List<(string Set, string Name, string Value)> PropertyChanges(CopyItem item, (string Set, string Name)? index)
    {
        var list = new List<(string, string, string)>();
        var props = item.Source.Properties;
        var oldBase = Path.GetFileNameWithoutExtension(item.Source.FileName);
        var newBase = Path.GetFileNameWithoutExtension(item.FileName);
        // Eine Datei mit EN- oder ZNG-Nummer traegt immer ihre eigene Nummer, auch wenn im Original etwas anderes stand
        // (0.60.0; Zeichnungen tragen die Zeichnungsnummer in der Part Number, Entscheidung 16)
        if ((PartNumbers.FromDrawingFileName(newBase) is not null || DrawingNumbers.FromFileName(newBase) is not null)
            && !string.Equals(oldBase, newBase, StringComparison.Ordinal))
        {
            list.Add(("Design Tracking Properties", LibraryParts.PartNumberProperty, newBase));
        }
        else if (props.TryGetValue(LibraryParts.PartNumberProperty, out var pn) && string.Equals(pn.Trim(), oldBase, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(oldBase, newBase, StringComparison.Ordinal))
        {
            list.Add(("Design Tracking Properties", LibraryParts.PartNumberProperty, newBase));
        }
        if (index is { } ix && props.TryGetValue(ix.Name, out var rev) && !string.IsNullOrWhiteSpace(rev)) list.Add((ix.Set, ix.Name, ""));
        return list;
    }

    [GeneratedRegex(@"^\d{4,}")]
    private static partial Regex LeadingNumber();
}

/// <summary>Kopie abgelehnt, mit den einzelnen Gruenden.</summary>
public sealed class CopyRejectedException(string message, IReadOnlyList<string> details) : InvalidOperationException(message + Environment.NewLine + "• " + string.Join(Environment.NewLine + "• ", details))
{
    public IReadOnlyList<string> Details { get; } = details;
}
