using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Feldwerte eines Dokuments nach Felddefinition: Vorgabe aus Projekt / PDM / manueller Eingabe,
/// verglichen mit dem Wert, der beim letzten Check-in in der Datei stand.
/// Das Zurueckschreiben in die Dateien folgt in Etappe E6/E7 (Job-Server bzw. Add-in).
/// </summary>
public sealed class FieldService(PdmDbContext db, TimeProvider time)
{
    public Task<List<FieldDefinition>> DefinitionsAsync(CancellationToken ct) =>
        db.FieldDefinitions.AsNoTracking().OrderBy(f => f.SortOrder).ThenBy(f => f.Key).ToListAsync(ct);

    public async Task<IReadOnlyList<DocumentFieldInfo>> GetAsync(Guid documentId, CancellationToken ct)
    {
        var doc = await db.Documents.AsNoTracking().Include(d => d.Project).FirstOrDefaultAsync(d => d.Id == documentId, ct)
                  ?? throw PdmException.NotFound("Dokument nicht gefunden.");
        var latest = await db.DocumentVersions.AsNoTracking()
            .FirstOrDefaultAsync(v => v.DocumentId == doc.Id && v.VersionNumber == doc.LatestVersion, ct);
        var fileProps = latest?.Properties ?? new Dictionary<string, string>();

        var result = new List<DocumentFieldInfo>();
        foreach (var def in await DefinitionsAsync(ct))
        {
            var (value, origin) = Resolve(def, doc);
            var fileValue = FileValue(def, fileProps);
            bool? inSync = value is null ? null : string.Equals(Norm(value), Norm(fileValue), StringComparison.Ordinal);
            result.Add(new DocumentFieldInfo(def.Key, def.Label, def.Source, value, origin, fileValue, def.InventorTarget, def.HiCadTarget,
                inSync, Editable: def.Source == FieldSource.Manual && doc.State == LifecycleState.InWork));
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

        var defs = (await DefinitionsAsync(ct)).ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        var errors = req.Values.Keys.Where(k => !defs.TryGetValue(k, out var d) || d.Source != FieldSource.Manual)
            .Select(k => defs.ContainsKey(k) ? $"'{defs[k].Label}' wird nicht manuell gepflegt (Quelle: {defs[k].Source})." : $"Unbekanntes Feld '{k}'.")
            .ToList();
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

    private static (string? Value, string Origin) Resolve(FieldDefinition def, Document doc)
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
