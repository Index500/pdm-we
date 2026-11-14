using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pdm.Contracts;
using Pdm.Server.Data;

namespace Pdm.Server.Services;

/// <summary>
/// Dokument- und Artikelklassen (E11): Klasse mit eigenen Feldern (als Felddefinitionen mit ClassId), Maske = PDM-Felder
/// plus Klassenfelder, automatische Einordnung beim Einchecken ("SubType=SheetMetal" -> Blechteil).
/// </summary>
public sealed partial class ClassService(PdmDbContext db, TimeProvider time, ILogger<ClassService> log)
{
    public async Task<List<ClassInfo>> ListAsync(CancellationToken ct)
    {
        var classes = await db.Classes.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var fields = await db.FieldDefinitions.AsNoTracking().Where(f => f.ClassId != null).OrderBy(f => f.SortOrder).ToListAsync(ct);
        return classes.Select(c => ToInfo(c, fields.Where(f => f.ClassId == c.Id))).ToList();
    }

    private static ClassInfo ToInfo(ItemClass c, IEnumerable<FieldDefinition> fields) =>
        new(c.Id, c.Name, c.Target, c.Description, c.AutoRule,
            fields.Select(f => new ClassFieldInfo(f.Key, f.Label, f.Type, f.Options, f.Required, f.InventorTarget)).ToList());

    /// <summary>Klasse anlegen bzw. aendern (Admin). Felder werden ersetzt; Werte an Dokumenten bleiben erhalten.</summary>
    public async Task<ClassInfo> SaveAsync(ClassSaveRequest request, string user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) throw PdmException.BadRequest("Name der Klasse fehlt.");
        if (request.AutoRule is { Length: > 0 } rule && !RulePattern().IsMatch(rule.Trim()))
        {
            throw PdmException.BadRequest("Regel als „SubType=SheetMetal“, „Kind=Drawing“ oder „Ext=.pdf“ angeben.");
        }
        var errors = new List<string>();
        foreach (var f in request.Fields ?? [])
        {
            if (!KeyPattern().IsMatch(f.Key ?? "")) errors.Add($"Schlüssel „{f.Key}“: nur Kleinbuchstaben, Ziffern, Punkt und Unterstrich.");
            if (string.IsNullOrWhiteSpace(f.Label)) errors.Add($"Feld {f.Key}: Bezeichnung fehlt.");
            if (f.Type == FieldType.Choice && string.IsNullOrWhiteSpace(f.Options)) errors.Add($"Feld {f.Label}: Auswahl ohne Werte.");
            if (f.InventorTarget is { Length: > 0 } t && !t.Contains('|')) errors.Add($"Feld {f.Label}: Inventor-Ziel als „Satz|Name“.");
        }
        if ((request.Fields ?? []).GroupBy(f => f.Key).Any(g => g.Count() > 1)) errors.Add("Feldschlüssel doppelt.");
        if (errors.Count > 0) throw PdmException.BadRequest("Klasse ungültig.", errors);

        var name = request.Name.Trim();
        if (await db.Classes.AnyAsync(c => c.Name == name && c.Id != request.Id, ct))
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.Duplicate, $"Die Klasse „{name}“ gibt es schon.");
        }
        var cls = request.Id is { } id
            ? await db.Classes.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw PdmException.NotFound("Klasse nicht gefunden.")
            : db.Classes.Add(new ItemClass { Id = Guid.NewGuid() }).Entity;
        cls.Name = name;
        cls.Target = request.Target;
        cls.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        cls.AutoRule = string.IsNullOrWhiteSpace(request.AutoRule) ? null : request.AutoRule.Trim();

        var keys = (request.Fields ?? []).Select(f => f.Key).ToList();
        var taken = await db.FieldDefinitions.Where(f => keys.Contains(f.Key) && f.ClassId != cls.Id).Select(f => f.Key).ToListAsync(ct);
        if (taken.Count > 0) throw PdmException.BadRequest($"Feldschlüssel schon vergeben: {string.Join(", ", taken)}");
        db.FieldDefinitions.RemoveRange(await db.FieldDefinitions.Where(f => f.ClassId == cls.Id).ToListAsync(ct));
        var sort = 1000;
        foreach (var f in request.Fields ?? [])
        {
            db.FieldDefinitions.Add(new FieldDefinition
            {
                Key = f.Key, Label = f.Label.Trim(), Level = FieldLevel.Document, Source = FieldSource.Manual, ClassId = cls.Id,
                Type = f.Type, Options = f.Options?.Trim(), Required = f.Required,
                InventorTarget = string.IsNullOrWhiteSpace(f.InventorTarget) ? null : f.InventorTarget.Trim(), SortOrder = sort += 10,
            });
        }
        db.AuditEntries.Add(new AuditEntry
        {
            TimestampUtc = time.GetUtcNow().UtcDateTime, User = user, Action = "ClassSaved",
            Details = $"Klasse „{cls.Name}“ ({cls.Target}): {string.Join(", ", (request.Fields ?? []).Select(f => f.Label))}",
        });
        await db.SaveChangesAsync(ct);
        return (await ListAsync(ct)).Single(c => c.Id == cls.Id);
    }

    /// <summary>Klasse eines Dokuments setzen (in Arbeit, nicht von anderen ausgecheckt).</summary>
    public async Task SetDocumentClassAsync(Guid documentId, Guid? classId, string user, CancellationToken ct)
    {
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == documentId, ct) ?? throw PdmException.NotFound("Dokument nicht gefunden.");
        if (doc.State != LifecycleState.InWork)
        {
            throw new PdmException(StatusCodes.Status409Conflict, PdmProblemCodes.NotEditable, $"{doc.Number} ist {Texts.State(doc.State)}. Klasse nur in Arbeit änderbar.");
        }
        ItemClass? cls = null;
        if (classId is { } id)
        {
            cls = await db.Classes.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw PdmException.NotFound("Klasse nicht gefunden.");
            if (cls.Target != ClassTarget.Document) throw PdmException.BadRequest($"„{cls.Name}“ ist eine Artikelklasse.");
        }
        if (doc.ClassId == classId) return;
        doc.ClassId = classId;
        db.AuditEntries.Add(new AuditEntry
        {
            TimestampUtc = time.GetUtcNow().UtcDateTime, User = user, Action = "ClassSet", DocumentId = doc.Id,
            Details = $"{doc.Number} {doc.FileName}: Klasse {(cls is null ? "entfernt" : "„" + cls.Name + "“")}",
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Beim Einchecken (Transaktion, ohne Speichern): Dokumente ohne Klasse nach der Regel einordnen.</summary>
    public async Task AutoAssignAsync(IEnumerable<(Document Doc, DocumentVersion Version)> files, CancellationToken ct)
    {
        var rules = await db.Classes.AsNoTracking().Where(c => c.AutoRule != null && c.Target == ClassTarget.Document).OrderBy(c => c.Name).ToListAsync(ct);
        if (rules.Count == 0) return;
        foreach (var (doc, version) in files.Where(f => f.Doc.ClassId is null))
        {
            var hit = rules.FirstOrDefault(c => Matches(c.AutoRule!, doc, version));
            if (hit is not null) doc.ClassId = hit.Id;
        }
    }

    public static bool Matches(string rule, Document doc, DocumentVersion version)
    {
        var parts = rule.Split('=', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2) return false;
        return parts[0].ToUpperInvariant() switch
        {
            "SUBTYPE" => string.Equals(version.Properties.GetValueOrDefault(PdmPropertyNames.SubType), parts[1], StringComparison.OrdinalIgnoreCase),
            "KIND" => string.Equals(doc.Kind.ToString(), parts[1], StringComparison.OrdinalIgnoreCase),
            "EXT" => doc.FileName.EndsWith(parts[1], StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    /// <summary>Wert eines Feldes pruefen (Typ und Auswahl); Fehlertext oder null.</summary>
    public static string? Validate(FieldDefinition def, string value) => def.Type switch
    {
        FieldType.Number when !decimal.TryParse(value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out _)
            => $"„{def.Label}“ muss eine Zahl sein.",
        FieldType.Choice when !(def.Options ?? "").Split(';', StringSplitOptions.TrimEntries).Contains(value, StringComparer.OrdinalIgnoreCase)
            => $"„{def.Label}“: erlaubt sind {def.Options?.Replace(";", ", ")}.",
        _ => null,
    };

    /// <summary>Vorbelegung (einmalig, wenn noch keine Klasse existiert): "Blechteil" mit Material, Dicke, Oberflaeche.</summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct)
    {
        if (await db.Classes.AnyAsync(ct)) return;
        await SaveAsync(new ClassSaveRequest(null, "Blechteil", ClassTarget.Document, "Laser-/Kantteile; automatisch für Inventor-Blechteile", "SubType=SheetMetal",
        [
            new ClassFieldInfo("blech.material", "Material", FieldType.Text, null, true, "Inventor User Defined Properties|WERKSTOFF"),
            new ClassFieldInfo("blech.dicke", "Dicke (mm)", FieldType.Number, null, true, "Inventor User Defined Properties|DICKE"),
            new ClassFieldInfo("blech.oberflaeche", "Oberfläche", FieldType.Choice, "roh;verzinkt;feuerverzinkt;pulverbeschichtet;lackiert", false,
                "Inventor User Defined Properties|OBERFLAECHE"),
        ]), "PDM", ct);
        log.LogInformation("Klassen: Vorbelegung „Blechteil“ angelegt");
    }

    [GeneratedRegex(@"^(SubType|Kind|Ext)\s*=\s*\S+$", RegexOptions.IgnoreCase)]
    private static partial Regex RulePattern();

    [GeneratedRegex(@"^[a-z][a-z0-9._]{1,62}$")]
    private static partial Regex KeyPattern();
}
