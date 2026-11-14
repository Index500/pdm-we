using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Feldwerte eines Dokuments nach Felddefinition: Vorgabe aus Projekt / PDM / manueller Eingabe,
/// verglichen mit dem Wert, der beim letzten Check-in in der Datei stand.
/// Das Zurueckschreiben in die Dateien folgt in Etappe E6/E7 (Job-Server bzw. Add-in).
/// </summary>
public sealed class FieldService(PdmDbContext db, TimeProvider time, Microsoft.Extensions.Options.IOptions<LifecycleOptions> lifecycle)
{
    public Task<List<FieldDefinition>> DefinitionsAsync(CancellationToken ct) =>
        db.FieldDefinitions.AsNoTracking().OrderBy(f => f.SortOrder).ThenBy(f => f.Key).ToListAsync(ct);

    public async Task<IReadOnlyList<DocumentFieldInfo>> GetAsync(Guid documentId, CancellationToken ct)
    {
        var doc = await db.Documents.AsNoTracking().Include(d => d.Project).Include(d => d.Class).FirstOrDefaultAsync(d => d.Id == documentId, ct)
                  ?? throw PdmException.NotFound("Dokument nicht gefunden.");
        var latest = await db.DocumentVersions.AsNoTracking()
            .FirstOrDefaultAsync(v => v.DocumentId == doc.Id && v.VersionNumber == doc.LatestVersion, ct);
        var fileProps = latest?.Properties ?? new Dictionary<string, string>();

        var result = new List<DocumentFieldInfo>();
        // Maske (E11): allgemeine Felder plus die Felder der Klasse des Dokuments
        foreach (var def in (await DefinitionsAsync(ct)).Where(d => d.ClassId is null || d.ClassId == doc.ClassId))
        {
            var (value, origin) = Resolve(def, doc, NextRevision);
            var fileValue = FileValue(def, fileProps);
            // Freigabedatum und Freigegeben von werden nicht in die Datei uebertragen (stehen im PDF-Stempel): kein Abgleich
            var notTransferred = IsReleaseField(def) && def.SourceField != "Revision";
            if (notTransferred && value is not null) origin = "PDM · steht im PDF-Stempel";
            bool? inSync = value is null || notTransferred ? null : string.Equals(Norm(value), Norm(fileValue), StringComparison.Ordinal);
            result.Add(new DocumentFieldInfo(def.Key, def.Label, def.Source, value, origin, fileValue, def.InventorTarget, def.HiCadTarget,
                inSync, Editable: def.Source == FieldSource.Manual && doc.State == LifecycleState.InWork,
                def.Type, def.Options, def.Required, def.ClassId is null ? null : doc.Class?.Name));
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
                if (value is not null && !string.Equals(Norm(value), Norm(FileValue(def, fileProps)), StringComparison.Ordinal))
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
        var errors = req.Values.Keys.Where(k => !defs.TryGetValue(k, out var d) || d.Source != FieldSource.Manual)
            .Select(k => defs.ContainsKey(k) ? $"'{defs[k].Label}' wird nicht manuell gepflegt (Quelle: {defs[k].Source})." : $"Unbekanntes Feld '{k}' (nicht in der Klasse des Dokuments).")
            .ToList();
        // Typ und Auswahl pruefen (E11)
        errors.AddRange(req.Values.Where(v => defs.ContainsKey(v.Key) && !string.IsNullOrWhiteSpace(v.Value))
            .Select(v => ClassService.Validate(defs[v.Key], v.Value!.Trim())).Where(e => e is not null).Select(e => e!));
        if (errors.Count > 0) throw PdmException.BadRequest("Felder können nicht gesetzt werden.", errors);

        var fields = new Dictionary<string, string>(doc.Fields);
        var changes = new List<string>();
        foreach (var (key, value) in req.Values)
        {
            var k = defs[key].Key;
            if (string.IsNullOrWhiteSpace(value)) { if (fields.Remove(k)) changes.Add($"{defs[k].Label} gelöscht"); }
            else if (!fields.TryGetValue(k, out var old) || old != value.Trim()) { fields[k] = value.Trim(); changes.Add($"{defs[k].Label} = {value.Trim()}"); }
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

    public async Task<List<TransferPlan>> TransferPlanAsync(IReadOnlyList<Guid> documentIds, string user, CancellationToken ct, bool forSubmit = false)
    {
        if (documentIds is null || documentIds.Count == 0) throw PdmException.BadRequest("Keine Dokumente angegeben.");
        var defs = (await DefinitionsAsync(ct)).ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        var docs = await db.Documents.AsNoTracking().Where(d => documentIds.Contains(d.Id)).ToListAsync(ct);
        var plans = new List<TransferPlan>();
        foreach (var doc in docs.OrderBy(d => d.Number, StringComparer.Ordinal))
        {
            var latest = await db.DocumentVersions.AsNoTracking().FirstAsync(v => v.DocumentId == doc.Id && v.VersionNumber == doc.LatestVersion, ct);
            var fields = await GetAsync(doc.Id, ct);
            var values = fields
                .Where(f => f.InventorTarget is not null && f.Value is not null && f.InSync == false && !IsReleaseField(defs[f.Key]))
                .Select(f => Value(f, f.Value!))
                .ToList();
            // Vor "Zur Pruefung" (Entscheidung 14): der kommende Index in den Schriftkopf
            if (forSubmit && doc.State == LifecycleState.InWork
                && fields.FirstOrDefault(f => defs[f.Key] is { Source: FieldSource.Pdm, SourceField: "Revision" } && f.InventorTarget is not null) is { } index)
            {
                var next = NextRevision(doc.Revision);
                if (!string.Equals(Norm(index.FileValue), next, StringComparison.Ordinal)) values.Add(Value(index, next) with { Label = "Index (kommend)" });
            }
            string? reason = null;
            if (doc.CadSystem != CadSystem.Inventor || doc.Kind is not (DocumentKind.Part or DocumentKind.Assembly or DocumentKind.Drawing))
                reason = "Nur Inventor-Teile, -Baugruppen und -Zeichnungen (HiCAD folgt mit dem Add-in).";
            else if (doc.State != LifecycleState.InWork)
                reason = $"{Texts.State(doc.State)} (Index {doc.Revision}): erst „Neuer Index“, dann übertragen.";
            else if (doc.LockedBy is not null && !string.Equals(doc.LockedBy, user, StringComparison.OrdinalIgnoreCase))
                reason = $"Ausgecheckt von {doc.LockedBy}.";
            plans.Add(new TransferPlan(doc.Id, doc.Number, doc.FolderPath, doc.FileName, latest.VersionNumber, latest.BlobHash,
                reason is null, reason, values));
        }
        return plans;
    }

    private static TransferValue Value(DocumentFieldInfo f, string value)
    {
        var parts = f.InventorTarget!.Split('|', 2);
        return new TransferValue(f.Key, f.Label, parts[0], parts.Length > 1 ? parts[1] : parts[0], value, f.FileValue);
    }

    private static (string? Value, string Origin) Resolve(FieldDefinition def, Document doc, Func<string, string> nextRevision)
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
                    "ReleasedBy" => WithoutDomain(doc.ReleasedBy),
                    "CreatedBy" => WithoutDomain(doc.CreatedBy),
                    "DocumentNumber" => doc.Number,
                    _ => null,
                };
                return (pdm, "PDM");
            default:
                return (doc.Fields.GetValueOrDefault(def.Key), "im PDM eingegeben");
        }
    }

    /// <summary>Wert in der Datei beim letzten Check-in (iProperty-Name aus dem Inventor-Ziel "Satz|Name").</summary>
    private static string? FileValue(FieldDefinition def, IReadOnlyDictionary<string, string> props)
    {
        var name = def.InventorTarget?.Split('|').LastOrDefault();
        return name is not null && props.TryGetValue(name, out var v) ? v : null;
    }

    private static string Norm(string? s) => (s ?? "").Trim();

    private static string? WithoutDomain(string? user) => user?[(user.LastIndexOf('\\') + 1)..];
}
