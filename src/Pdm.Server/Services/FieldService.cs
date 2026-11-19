using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Feldwerte eines Dokuments nach Felddefinition: Vorgabe aus Projekt / PDM / manueller Eingabe,
/// verglichen mit dem Wert, der beim letzten Check-in in der Datei stand.
/// Das Zurueckschreiben in die Dateien: Inventor ueber "In Datei uebertragen" (E6), HiCAD ueber das Plugin (E7).
/// </summary>
public sealed class FieldService(PdmDbContext db, TimeProvider time, Microsoft.Extensions.Options.IOptions<LifecycleOptions> lifecycle)
{
    private Dictionary<string, string>? _names;

    public Task<List<FieldDefinition>> DefinitionsAsync(CancellationToken ct) =>
        db.FieldDefinitions.AsNoTracking().OrderBy(f => f.SortOrder).ThenBy(f => f.Key).ToListAsync(ct);

    /// <summary>
    /// Anzeigenamen der Benutzer zur Anmeldung (0.69.2): Konstrukteur und „Freigegeben von“ stehen damit so im
    /// Schriftkopf, wie der Benutzer im PDM heisst („Wagner“), nicht als Anmeldename („mwagn“). Ohne Eintrag bleibt
    /// es beim Anmeldenamen ohne Domaene.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> NamesAsync(CancellationToken ct) =>
        _names ??= await db.Users.AsNoTracking()
            .Where(u => u.DisplayName != "")
            .ToDictionaryAsync(u => u.LoginKey, u => u.DisplayName, ct);

    public async Task<IReadOnlyList<DocumentFieldInfo>> GetAsync(Guid documentId, CancellationToken ct)
    {
        var doc = await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Class).FirstOrDefaultAsync(d => d.Id == documentId, ct)
                  ?? throw PdmException.NotFound("Dokument nicht gefunden.");
        var latest = await db.DocumentVersions.AsNoTracking()
            .FirstOrDefaultAsync(v => v.DocumentId == doc.Id && v.VersionNumber == doc.LatestVersion, ct);
        var fileProps = latest?.Properties ?? new Dictionary<string, string>();
        var sheets = latest is null
            ? []
            : await db.DocumentSheets.AsNoTracking().Where(s => s.DocumentVersionId == latest.Id).OrderBy(s => s.SheetIndex).ToListAsync(ct);

        var result = new List<DocumentFieldInfo>();
        var names = await NamesAsync(ct);
        // Maske (E11): allgemeine Felder plus die Felder der Klasse des Dokuments
        foreach (var def in (await DefinitionsAsync(ct)).Where(d => d.ClassId is null || d.ClassId == doc.ClassId))
        {
            // Die Zeichnungsnummer gibt es nur an Zeichnungen. An einem Bauteil stuende sie leer da und zeigte als Dateiwert
            // die Bauteilnummer, weil beide auf "Part Number" zielen (0.60.0).
            if (def.SourceField == "DrawingNumber" && !DrawingNumbers.IsDrawingFile(doc.FileName)) continue;
            if (def.Level == FieldLevel.Sheet)
            {
                // Blattfelder (E7) nur, wo das CAD-System ein Ziel dafuer hat (heute HiCAD: Planinhalt je Blatt)
                if (Target(def, doc.CadSystem) is null) continue;
                if (sheets.Count == 0)
                {
                    result.Add(Info(def, doc, null, null, names));
                    continue;
                }
                foreach (var sheet in sheets) result.Add(Info(def, doc, sheet.Name, SheetFileValue(def, doc.CadSystem, sheet.Attributes, fileProps), names));
                continue;
            }
            result.Add(Info(def, doc, null, FileValue(def, doc.CadSystem, fileProps), names));
        }
        return result;
    }

    private DocumentFieldInfo Info(FieldDefinition def, Document doc, string? sheet, string? fileValue, IReadOnlyDictionary<string, string>? names)
    {
        var (value, origin) = Resolve(def, doc, NextRevision, names);
        if (sheet is not null && def.Source == FieldSource.Manual)
        {
            // Blattwert, sonst der Wert des Dokuments als Vorgabe fuer alle Blaetter
            if (doc.Fields.TryGetValue(FieldKeys.ForSheet(def.Key, sheet), out var own)) (value, origin) = (own, "von Hand (Blatt)");
            else if (value is not null) origin = "von Hand (alle Blätter)";
        }
        // Freigabedatum und Freigegeben von werden nicht in die Datei uebertragen (stehen im PDF-Stempel): kein Abgleich
        var notTransferred = IsReleaseField(def) && def.SourceField != "Revision";
        if (notTransferred && value is not null) origin = "PDM · steht im PDF-Stempel";
        // Ohne Ziel im CAD-System des Dokuments kein Abgleich (Probelauf 14.11.2026: HiCAD-Szene zeigte dauerhaft ⚠, weil
        // "Inhalt / Benennung" auf ein Teileattribut zielt und Projektbezeichnung/Konstrukteur fuer HiCAD gar kein Ziel haben)
        bool? inSync = value is null || notTransferred || !Transferable(def, doc.CadSystem)
            ? null
            : string.Equals(Norm(value), Norm(fileValue), StringComparison.Ordinal);
        return new DocumentFieldInfo(sheet is null ? def.Key : FieldKeys.ForSheet(def.Key, sheet), sheet is null ? def.Label : $"{def.Label} · Blatt {sheet}",
            def.Source, value, origin, fileValue, def.InventorTarget, def.HiCadTarget,
            inSync, Editable: def.Source == FieldSource.Manual && doc.State == LifecycleState.InWork,
            def.Type, def.Options, def.Required, def.ClassId is null ? null : doc.Class?.Name, sheet);
    }

    /// <summary>
    /// Feldwerte auf Dokumentebene fuer Suche und Export: der PDM-Wert (Projekt, von Hand, PDM), sonst der Wert in der Datei
    /// beim letzten Check-in. Dokumente brauchen Projekt und Klasse (Include). Leere Werte fehlen im Ergebnis.
    /// </summary>
    public async Task<Dictionary<Guid, Dictionary<string, string>>> ValuesAsync(IReadOnlyList<Document> docs, CancellationToken ct)
    {
        var result = new Dictionary<Guid, Dictionary<string, string>>();
        if (docs.Count == 0) return result;
        var ids = docs.Select(d => d.Id).ToList();
        var props = new Dictionary<Guid, Dictionary<string, string>>();
        foreach (var chunk in ids.Chunk(500))
        {
            var part = await db.DocumentVersions.AsNoTracking()
                .Where(v => chunk.Contains(v.DocumentId))
                .Join(db.Documents, v => v.DocumentId, d => d.Id, (v, d) => new { v.DocumentId, v.VersionNumber, d.LatestVersion, v.Properties })
                .Where(x => x.VersionNumber == x.LatestVersion)
                .ToListAsync(ct);
            foreach (var x in part) props[x.DocumentId] = x.Properties;
        }
        var defs = (await DefinitionsAsync(ct)).Where(d => d.Level != FieldLevel.Sheet).ToList();
        var names = await NamesAsync(ct);
        foreach (var doc in docs)
        {
            var fileProps = props.GetValueOrDefault(doc.Id) ?? new Dictionary<string, string>();
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var def in defs.Where(d => d.ClassId is null || d.ClassId == doc.ClassId))
            {
                var value = Resolve(def, doc, NextRevision, names).Value ?? FileValue(def, doc.CadSystem, fileProps);
                if (!string.IsNullOrWhiteSpace(value)) values[def.Key] = value.Trim();
            }
            result[doc.Id] = values;
        }
        return result;
    }

    /// <summary>
    /// Dokumente, bei denen ein gepflegter PDM-Wert (aus Projekt oder von Hand) nicht in der Datei steht (E13, ⚠ in der Liste).
    /// Werte aus dem PDM selbst (Konstrukteur, Index ...) zaehlen hier nicht, sonst traegt fast jedes Dokument ein ⚠.
    /// </summary>
    public async Task<HashSet<Guid>> MismatchesAsync(IReadOnlyList<Document> docs, CancellationToken ct)
    {
        var result = new HashSet<Guid>();
        // HiCAD-Szenen (E7): wenige, daher ueber die volle Feldliste (inkl. Blattfelder)
        foreach (var scene in docs.Where(d => d.CadSystem == CadSystem.HiCad))
        {
            if ((await GetAsync(scene.Id, ct)).Any(f => f.Source != FieldSource.Pdm && f.HiCadTarget is not null && f.InSync == false)) result.Add(scene.Id);
        }
        var candidates = docs.Where(d => d.CadSystem == CadSystem.Inventor).ToList();
        if (candidates.Count == 0) return result;
        var ids = candidates.Select(d => d.Id).ToList();
        var props = await db.DocumentVersions.AsNoTracking()
            .Where(v => ids.Contains(v.DocumentId))
            .Join(db.Documents, v => v.DocumentId, d => d.Id, (v, d) => new { v.DocumentId, v.VersionNumber, d.LatestVersion, v.Properties })
            .Where(x => x.VersionNumber == x.LatestVersion)
            .ToDictionaryAsync(x => x.DocumentId, x => x.Properties, ct);
        var defs = (await DefinitionsAsync(ct)).Where(d => d.Source != FieldSource.Pdm && d.InventorTarget is not null).ToList();
        foreach (var doc in candidates)
        {
            var fileProps = props.GetValueOrDefault(doc.Id) ?? new Dictionary<string, string>();
            foreach (var def in defs.Where(d => d.ClassId is null || d.ClassId == doc.ClassId))
            {
                var (value, _) = Resolve(def, doc, NextRevision);
                if (value is not null && !string.Equals(Norm(value), Norm(FileValue(def, CadSystem.Inventor, fileProps)), StringComparison.Ordinal))
                {
                    result.Add(doc.Id);
                    break;
                }
            }
        }
        return result;
    }

    public async Task<IReadOnlyList<DocumentFieldInfo>> SetAsync(Guid documentId, SetFieldsRequest req, string user, CancellationToken ct)
    {
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == documentId, ct) ?? throw PdmException.NotFound("Dokument nicht gefunden.");
        if (doc.State != LifecycleState.InWork)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.NotEditable,
                $"{doc.Number} ist {Texts.State(doc.State)} (Index {doc.Revision}). Felder nur in Arbeit änderbar.");
        }
        if (doc.LockedBy is not null && !string.Equals(doc.LockedBy, user, StringComparison.OrdinalIgnoreCase))
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Locked, $"Ausgecheckt von {doc.LockedBy}.");
        }

        var defs = (await DefinitionsAsync(ct)).Where(d => d.ClassId is null || d.ClassId == doc.ClassId).ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        // Blattfelder (E7): "planinhalt@1001" - nur fuer Felder der Ebene Blatt
        FieldDefinition? Def(string key)
        {
            var baseKey = FieldKeys.Split(key, out var sheet);
            return defs.TryGetValue(baseKey, out var d) && (sheet is null || (d.Level == FieldLevel.Sheet && sheet.Trim().Length > 0)) ? d : null;
        }
        var errors = req.Values.Keys.Where(k => Def(k) is not { Source: FieldSource.Manual })
            .Select(k => Def(k) is { } d ? $"'{d.Label}' wird nicht manuell gepflegt (Quelle: {d.Source})." : $"Unbekanntes Feld '{k}' (nicht in der Klasse des Dokuments).")
            .ToList();
        // Typ und Auswahl pruefen (E11)
        errors.AddRange(req.Values.Where(v => Def(v.Key) is not null && !string.IsNullOrWhiteSpace(v.Value))
            .Select(v => ClassService.Validate(Def(v.Key)!, v.Value!.Trim())).Where(e => e is not null).Select(e => e!));
        // Bauteilnummern aus dem EN-Kreis gehoeren zu genau einem Artikel - auch von Hand nicht doppelt (0.60.0)
        var ownArticle = doc.ArticleId ?? Guid.Empty;
        foreach (var (key, value) in req.Values)
        {
            if (Def(key) is not { InventorTarget: { } target } || !target.EndsWith('|' + LibraryParts.PartNumberProperty, StringComparison.OrdinalIgnoreCase)) continue;
            if (PartNumbers.FromFileName(value) is not { } number) continue;
            if (await db.Articles.FirstOrDefaultAsync(a => a.PartNumber == number && a.Id != ownArticle, ct) is { } other)
            {
                errors.Add($"Die Bauteilnummer {number} ist schon vergeben (Artikel {other.Number} „{other.Name}“).");
            }
        }
        if (errors.Count > 0) throw PdmException.BadRequest("Felder können nicht gesetzt werden.", errors);

        var fields = new Dictionary<string, string>(doc.Fields);
        var changes = new List<string>();
        foreach (var (key, value) in req.Values)
        {
            var def = Def(key)!;
            FieldKeys.Split(key, out var sheet);
            var k = sheet is null ? def.Key : FieldKeys.ForSheet(def.Key, sheet.Trim());
            var label = sheet is null ? def.Label : $"{def.Label} (Blatt {sheet.Trim()})";
            if (string.IsNullOrWhiteSpace(value)) { if (fields.Remove(k)) changes.Add($"{label} gelöscht"); }
            else if (!fields.TryGetValue(k, out var old) || old != value.Trim()) { fields[k] = value.Trim(); changes.Add($"{label} = {value.Trim()}"); }
        }
        // 0.64.0: Die Benennung gibt es nur einmal - der Artikel des Dokuments folgt dem Feld (siehe ArticleService.UpdateAsync
        // fuer die Gegenrichtung). Nur das Hauptdokument fuehrt seinen Artikel, und eine geleerte Benennung loescht sie nicht.
        if (req.Values.TryGetValue(FieldKeys.Benennung, out var benennung) && !string.IsNullOrWhiteSpace(benennung)
            && doc.ArticleId is { } articleId
            && await db.Articles.FirstOrDefaultAsync(a => a.Id == articleId && a.MainDocumentId == doc.Id, ct) is { } article
            && article.Name != benennung.Trim())
        {
            changes.Add($"Benennung des Artikels {article.Number}: „{article.Name}“ → „{benennung.Trim()}“");
            article.Name = benennung.Trim();
        }
        if (changes.Count > 0)
        {
            doc.Fields = fields;
            db.AuditEntries.Add(new AuditEntry
            {
                TimestampUtc = time.GetUtcNow().UtcDateTime, User = user, Action = "FieldsSet", DocumentId = doc.Id,
                Details = $"{doc.Number}: {string.Join("; ", changes)}",
            });
            await db.SaveChangesAsync(ct);
        }
        return await GetAsync(documentId, ct);
    }

    /// <summary>
    /// Felder, die erst mit der Freigabe entstehen (Index, Freigabedatum, Freigegeben von). Sie werden nicht uebertragen:
    /// Eine freigegebene Datei ist schreibgeschuetzt, und vor der Freigabe stuenden dort noch die alten Werte.
    /// Im PDF stehen sie ueber den Stempel (E4).
    /// </summary>
    public static bool IsReleaseField(FieldDefinition def) =>
        def.Source == FieldSource.Pdm && def.SourceField is "Revision" or "ReleasedAt" or "ReleasedBy";

    /// <summary>
    /// Uebertragungsplan (E6): je Dokument die PDM-Werte, die von der Datei abweichen, mit iProperty-Ziel. Uebertragen
    /// wird nur in Arbeit und nicht von anderen ausgecheckt; nur Inventor-Dateien (HiCAD folgt mit dem Add-in, E7).
    /// </summary>
    /// <summary>Index, den die naechste Freigabe vergibt (Schema und Stellen wie im Freigabewesen eingestellt).</summary>
    private string NextRevision(string current) =>
        LifecycleService.NextRevision(current, lifecycle.Value.RevisionScheme, lifecycle.Value.RevisionDigits);

    public async Task<List<TransferPlan>> TransferPlanAsync(IReadOnlyList<Guid> documentIds, string user, CancellationToken ct, bool forSubmit = false,
        CadSystem writer = CadSystem.Inventor, string? changeNote = null)
    {
        if (documentIds is null || documentIds.Count == 0) throw PdmException.BadRequest("Keine Dokumente angegeben.");
        var defs = (await DefinitionsAsync(ct)).ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        var docs = await db.Documents.AsNoTracking().Where(d => documentIds.Contains(d.Id)).ToListAsync(ct);
        var plans = new List<TransferPlan>();
        foreach (var doc in docs.OrderBy(d => d.Number, StringComparer.Ordinal))
        {
            var latest = await db.DocumentVersions.AsNoTracking().FirstAsync(v => v.DocumentId == doc.Id && v.VersionNumber == doc.LatestVersion, ct);
            var fields = await GetAsync(doc.Id, ct);
            if (writer == CadSystem.HiCad)
            {
                var plan = HiCadPlan(doc, latest, fields, defs, user, forSubmit);
                if (doc.CadSystem == CadSystem.HiCad)
                    plan = plan with { Values = plan.Values.Concat(await RevisionTableAsync(doc, latest, user, forSubmit, changeNote, ct)).ToList() };
                plans.Add(plan);
                continue;
            }
            var values = fields
                .Where(f => f.InventorTarget is not null && f.Value is not null && f.InSync == false && !IsReleaseField(defs[FieldKeys.Split(f.Key, out _)]))
                .Select(f => Value(f, f.Value!))
                .ToList();
            // Vor "Zur Pruefung" (Entscheidung 14): der kommende Index in den Schriftkopf
            if (forSubmit && doc.State == LifecycleState.InWork
                && fields.FirstOrDefault(f => defs[FieldKeys.Split(f.Key, out _)] is { Source: FieldSource.Pdm, SourceField: "Revision" } && f.InventorTarget is not null) is { } index)
            {
                var next = NextRevision(doc.Revision);
                if (!string.Equals(Norm(index.FileValue), next, StringComparison.Ordinal)) values.Add(Value(index, next) with { Label = "Index (kommend)" });
            }
            string? reason = null;
            if (doc.CadSystem == CadSystem.HiCad)
                reason = "HiCAD-Szene: in HiCAD im PDM-Fenster „Felder übernehmen“ (bzw. „Zur Prüfung“).";
            else if (doc.CadSystem != CadSystem.Inventor || doc.Kind is not (DocumentKind.Part or DocumentKind.Assembly or DocumentKind.Drawing))
                reason = "Nur Inventor-Teile, -Baugruppen und -Zeichnungen sowie HiCAD-Szenen.";
            else if (doc.State != LifecycleState.InWork)
                reason = $"{Texts.State(doc.State)} (Index {doc.Revision}): erst „Neuer Index“, dann übertragen.";
            else if (doc.LockedBy is not null && !string.Equals(doc.LockedBy, user, StringComparison.OrdinalIgnoreCase))
                reason = $"Ausgecheckt von {doc.LockedBy}.";
            plans.Add(new TransferPlan(doc.Id, doc.Number, doc.FolderPath, doc.FileName, latest.VersionNumber, latest.BlobHash,
                reason is null, reason, values));
        }
        return plans;
    }

    /// <summary>
    /// Plan fuer das HiCAD-Plugin (E7): alle Werte mit HiCAD-Ziel "Szene:"/"Blatt:" - das Plugin vergleicht mit der OFFENEN
    /// Szene, nicht mit dem letzten Check-in. Freigabefelder wie bei Inventor nur als kommender Index vor "Zur Pruefung".
    /// </summary>
    private TransferPlan HiCadPlan(Document doc, DocumentVersion latest, IReadOnlyList<DocumentFieldInfo> fields,
        IReadOnlyDictionary<string, FieldDefinition> defs, string user, bool forSubmit)
    {
        var values = new List<TransferValue>();
        foreach (var f in fields)
        {
            var def = defs[FieldKeys.Split(f.Key, out _)];
            if (f.Value is null || IsReleaseField(def) || HiCadValue(f, f.Value) is not { } v) continue;
            values.Add(v);
        }
        if (forSubmit && doc.State == LifecycleState.InWork
            && fields.FirstOrDefault(f => defs[FieldKeys.Split(f.Key, out _)] is { Source: FieldSource.Pdm, SourceField: "Revision" }) is { } index
            && HiCadValue(index, NextRevision(doc.Revision)) is { } next)
        {
            values.Add(next with { Label = "Index (kommend)" });
        }
        string? reason = null;
        if (doc.CadSystem != CadSystem.HiCad) reason = "Keine HiCAD-Szene.";
        else if (doc.State != LifecycleState.InWork) reason = $"{Texts.State(doc.State)} (Index {doc.Revision}): erst „Neuer Index“, dann übernehmen.";
        else if (doc.LockedBy is not null && !string.Equals(doc.LockedBy, user, StringComparison.OrdinalIgnoreCase)) reason = $"Ausgecheckt von {doc.LockedBy}.";
        return new TransferPlan(doc.Id, doc.Number, doc.FolderPath, doc.FileName, latest.VersionNumber, latest.BlobHash, reason is null, reason, values);
    }

    /// <summary>
    /// Indextabelle (HiCAD-Plankopf): die freigegebenen Indizes des Dokuments, vor "Zur Pruefung" zusaetzlich der kommende.
    /// Datum und Name sind die des Eincheckens bei "Zur Pruefung" (die Datei wird bei der Freigabe nicht mehr geaendert,
    /// Entscheidung 14) - so bleibt die Tabelle ueber die Freigabe hinweg gleich. Es stehen die letzten
    /// <see cref="RevisionTable.Rows"/> Indizes darin, der aelteste unten (Zeile A); freie Zeilen werden geleert.
    /// </summary>
    private async Task<List<TransferValue>> RevisionTableAsync(Document doc, DocumentVersion latest, string user, bool forSubmit, string? changeNote,
        CancellationToken ct)
    {
        var released = await db.DocumentVersions.AsNoTracking()
            .Where(v => v.DocumentId == doc.Id && v.ReleasedRevision != null)
            .OrderBy(v => v.VersionNumber)
            .Select(v => new { v.ReleasedRevision, v.CreatedAtUtc, v.CreatedBy, v.ChangeNote })
            .ToListAsync(ct);
        var entries = released
            .Select((v, i) => new[] { v.ReleasedRevision!, LocalDate(v.CreatedAtUtc), Note(v.ChangeNote, i == 0), ShortName(v.CreatedBy) })
            .ToList();
        if (forSubmit && doc.State == LifecycleState.InWork)
        {
            entries.Add([NextRevision(doc.Revision), time.GetLocalNow().ToString("dd.MM.yyyy"), Note(changeNote, entries.Count == 0), ShortName(user)]);
        }
        else if (doc.State == LifecycleState.InReview && latest.ReleasedRevision is null)
        {
            // in Pruefung steht der kommende Index schon in der Datei (geschrieben bei "Zur Pruefung" mit dieser Version)
            entries.Add([NextRevision(doc.Revision), LocalDate(latest.CreatedAtUtc), Note(latest.ChangeNote, entries.Count == 0), ShortName(latest.CreatedBy)]);
        }
        var shown = entries.Skip(Math.Max(0, entries.Count - RevisionTable.Rows)).ToList();
        var values = new List<TransferValue>();
        for (var row = 0; row < RevisionTable.Rows; row++)
        {
            for (var col = 0; col < RevisionTable.Columns.Count; col++)
            {
                var value = row < shown.Count ? shown[row][col] : "";
                values.Add(new TransferValue(RevisionTable.Key(row, col), $"Indextabelle {RevisionTable.RowName(row)} · {RevisionTable.Columns[col]}",
                    HiCadTarget.Scene, RevisionTable.HiCadAttributes[row][col], value, null));
            }
        }
        return values;

        static string Note(string? note, bool first) => !string.IsNullOrWhiteSpace(note) ? note!.Trim() : first ? RevisionTable.FirstIssue : "";
        string LocalDate(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), time.LocalTimeZone).ToString("dd.MM.yyyy");
    }

    private static string ShortName(string user) => user.Substring(user.LastIndexOf('\\') + 1);

    private static TransferValue? HiCadValue(DocumentFieldInfo f, string value)
    {
        if (!HiCadTarget.TryParse(f.HiCadTarget, out var scope, out var attribute)) return null;
        if (string.Equals(scope, HiCadTarget.Scene, StringComparison.OrdinalIgnoreCase))
            return new TransferValue(f.Key, f.Label, HiCadTarget.Scene, attribute, value, f.FileValue);
        if (string.Equals(scope, HiCadTarget.Sheet, StringComparison.OrdinalIgnoreCase))
        {
            // ohne bekannte Blaetter (noch nie mit Blaettern eingecheckt): fuer alle Blaetter
            return new TransferValue(f.Key, f.Label, f.Sheet is null ? HiCadTarget.Sheet : HiCadTarget.SheetSet(f.Sheet), attribute, value, f.FileValue);
        }
        return null;     // "Teil:" folgt spaeter
    }

    private static TransferValue Value(DocumentFieldInfo f, string value)
    {
        var parts = f.InventorTarget!.Split('|', 2);
        return new TransferValue(f.Key, f.Label, parts[0], parts.Length > 1 ? parts[1] : parts[0], value, f.FileValue);
    }

    private static (string? Value, string Origin) Resolve(FieldDefinition def, Document doc, Func<string, string> nextRevision,
        IReadOnlyDictionary<string, string>? names = null)
    {
        switch (def.Source)
        {
            case FieldSource.Project:
                if (doc.Project is null) return (null, "kein Projekt zugeordnet");
                var p = doc.Project;
                var v = def.SourceField switch
                {
                    "Number" => p.Number,
                    "Name" => p.Name,
                    "Customer" => p.Customer,
                    { } other => p.Attributes.GetValueOrDefault(other),
                    _ => null,
                };
                return (v, $"Projekt {p.Number}");
            case FieldSource.Pdm when def.SourceField == "Revision":
                // Entscheidung 14: In Arbeit steht der Index noch nicht fest, ab "Zur Pruefung" der kommende, danach der freigegebene
                return doc.State switch
                {
                    LifecycleState.InWork => (null, "wird bei „Zur Prüfung“ gesetzt"),
                    LifecycleState.InReview => (nextRevision(doc.Revision), "kommender Index (in Prüfung)"),
                    _ => (doc.Revision == "-" ? null : doc.Revision, "PDM"),
                };
            case FieldSource.Pdm:
                var pdm = def.SourceField switch
                {
                    "Revision" => doc.Revision == "-" ? null : doc.Revision,
                    "ReleasedAt" => doc.ReleasedAtUtc is { } r ? ProjectService.FormatDate(r) : null,
                    // Ohne Domaene wie in Inventor ("mwagn" statt "WAGNER\mwagn")
                    "ReleasedBy" => Person(doc.ReleasedBy, names),
                    "CreatedBy" => Person(doc.CreatedBy, names),
                    "DocumentNumber" => doc.Number,
                    // Zeichnungsnummer: alter Kreis ZNG-10001, seit 0.62.0 die Nummer des Modells (EN-10001, EN-10001_2)
                    "DrawingNumber" => DrawingNumbers.IsDrawingFile(doc.FileName)
                        ? DrawingNumbers.FromFileName(doc.FileName) ?? PartNumbers.FromDrawingFileName(doc.FileName)
                        : null,
                    _ => null,
                };
                return (pdm, "PDM");
            default:
                var own = doc.Fields.GetValueOrDefault(def.Key);
                if (!string.IsNullOrWhiteSpace(own)) return (own, "im PDM eingegeben");
                // 0.65.0 (Entscheidung 19): Ein Feld von Hand darf eine Vorbelegung aus dem Projekt haben - erst dessen
                // Attribut zum Feld ("PDM:auftragsnummer"), sonst die Eigenschaft aus SourceField. Felder ohne SourceField
                // (Benennung, Sachnummer, Planinhalt) bleiben leer wie bisher.
                if (def.SourceField is null || doc.Project is not { } project) return (null, "im PDM eingegeben");
                var preset = project.Attributes.GetValueOrDefault(ProjectSettings.FieldPresetKey(def.Key));
                if (string.IsNullOrWhiteSpace(preset))
                {
                    preset = def.SourceField switch { "Number" => project.Number, "Name" => project.Name, "Customer" => project.Customer, _ => null };
                }
                return string.IsNullOrWhiteSpace(preset) ? (null, "im PDM eingegeben") : (preset, $"Projekt {project.Number}");
        }
    }

    /// <summary>Wert in der Datei beim letzten Check-in (iProperty-Name aus dem Inventor-Ziel "Satz|Name").</summary>
    /// <summary>Ziel des Feldes im CAD-System des Dokuments (Inventor: iProperty, HiCAD: "Szene:"/"Blatt:"-Attribut).</summary>
    public static string? Target(FieldDefinition def, CadSystem cad) => cad == CadSystem.HiCad ? def.HiCadTarget : def.InventorTarget;

    /// <summary>
    /// Kann das Feld in diese Datei geschrieben werden? HiCAD-Szene: nur Szenen- und Blattattribute (Teileattribute
    /// "Teil:" gelten fuer Teile, nicht fuer die Szene); Inventor: ein iProperty-Ziel. Sonst kein Abgleich.
    /// </summary>
    public static bool Transferable(FieldDefinition def, CadSystem cad) => cad switch
    {
        CadSystem.HiCad => HiCadTarget.AttributeOf(def.HiCadTarget, HiCadTarget.Scene) is not null
                           || HiCadTarget.AttributeOf(def.HiCadTarget, HiCadTarget.Sheet) is not null,
        CadSystem.Inventor => !string.IsNullOrWhiteSpace(def.InventorTarget),
        _ => false,
    };

    /// <summary>
    /// Wert beim letzten Check-in. Inventor: iProperty-Name; HiCAD: das Plugin liefert die Szenenattribute als Eigenschaften
    /// (Name = Attribut), Blattattribute an den Blaettern.
    /// </summary>
    private static string? FileValue(FieldDefinition def, CadSystem cad, IReadOnlyDictionary<string, string> props)
    {
        var name = cad == CadSystem.HiCad
            ? HiCadTarget.AttributeOf(def.HiCadTarget, HiCadTarget.Scene) ?? HiCadTarget.AttributeOf(def.HiCadTarget, HiCadTarget.Sheet)
            : def.InventorTarget?.Split('|').LastOrDefault();
        return name is not null && props.TryGetValue(name, out var v) ? v : null;
    }

    /// <summary>Blattwert: Blattattribut, sonst das Szenenattribut (das bisher im Schriftkopf stand).</summary>
    private static string? SheetFileValue(FieldDefinition def, CadSystem cad, IReadOnlyDictionary<string, string> sheetAttributes,
        IReadOnlyDictionary<string, string> props)
    {
        if (cad != CadSystem.HiCad) return null;
        var name = HiCadTarget.AttributeOf(def.HiCadTarget, HiCadTarget.Sheet);
        if (name is null) return FileValue(def, cad, props);
        return sheetAttributes.TryGetValue(name, out var v) ? v : props.GetValueOrDefault(name);
    }

    private static string Norm(string? s) => (s ?? "").Trim();

    /// <summary>
    /// Name einer Person im Schriftkopf (0.69.2): der Anzeigename aus der Benutzerverwaltung, sonst der Anmeldename
    /// ohne Domaene wie in Inventor („mwagn“ statt „WAGNER\mwagn“).
    /// </summary>
    private static string? Person(string? user, IReadOnlyDictionary<string, string>? names)
    {
        if (string.IsNullOrWhiteSpace(user)) return null;
        var login = user.Trim();
        return names is not null && names.TryGetValue(login.ToUpperInvariant(), out var name) && name.Length > 0
            ? name
            : WithoutDomain(login);
    }

    private static string? WithoutDomain(string? user) => user?[(user.LastIndexOf('\\') + 1)..];
}
