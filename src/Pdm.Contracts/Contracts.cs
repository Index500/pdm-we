using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pdm.Contracts;

/// <summary>CAD-System, aus dem ein Dokument stammt.</summary>
public enum CadSystem { None, Inventor, HiCad }

/// <summary>Art des Dokuments.</summary>
public enum DocumentKind { Other, Part, Assembly, Drawing, Scene, Derived }

/// <summary>Lebenszyklus-Status (siehe Konzept §5.4).</summary>
public enum LifecycleState { InWork, InReview, Released, Obsolete }

/// <summary>
/// Statusuebergaenge: Submit (In Arbeit -> In Pruefung), Reject (In Pruefung -> In Arbeit),
/// Release (In Pruefung -> Freigegeben, vergibt den naechsten Index), Revise (Freigegeben -> In Arbeit fuer einen neuen Index),
/// Obsolete (Freigegeben -> Ungueltig).
/// </summary>
public enum LifecycleAction { Submit, Reject, Release, Revise, Obsolete }

/// <summary>Statuswechsel fuer ein oder mehrere Dokumente in EINER Transaktion (z. B. Baugruppe mit Teilen freigeben).</summary>
public sealed record LifecycleRequest(IReadOnlyList<Guid> DocumentIds, LifecycleAction Action, string? Comment = null);

// ------------------------------------------------------------------ Einchecken

/// <summary>
/// Eine Datei im Check-in. <see cref="ClientId"/> ist eine beliebige, im Request eindeutige Kennung
/// (z. B. der lokale Pfad); <see cref="References"/> verweist auf ClientIds anderer Dateien desselben Requests.
/// </summary>
public sealed record CheckInFile(
    string ClientId,
    string FolderPath,
    string FileName,
    CadSystem CadSystem,
    DocumentKind Kind,
    string BlobHash,
    long Size,
    IReadOnlyDictionary<string, string>? Properties = null,
    IReadOnlyList<string>? References = null,
    string? PreviewHash = null,
    IReadOnlyList<SheetInfo>? Sheets = null);

/// <summary>
/// Blatt einer Zeichnung (Inventor-Blatt bzw. HiCAD-Blatt). <see cref="Index"/> ist die Reihenfolge ab 1,
/// <see cref="Name"/> der Name im CAD ("Blatt:1"), <see cref="Attributes"/> blattspezifische Werte (Format, Massstab ...).
/// </summary>
public sealed record SheetInfo(int Index, string Name, IReadOnlyDictionary<string, string>? Attributes = null);

/// <summary>Ein Check-in: alle Dateien werden in EINER Transaktion uebernommen - alles oder nichts.</summary>
public sealed record CheckInRequest(IReadOnlyList<CheckInFile> Files, string? Comment = null, bool KeepLocked = false);

public sealed record CheckInResultFile(string ClientId, Guid DocumentId, string DocumentNumber, int Version, bool Created, bool NewVersion);

public sealed record CheckInResult(Guid TransactionId, IReadOnlyList<CheckInResultFile> Files);

// ------------------------------------------------------------------ Tresor

public sealed record MissingBlobsRequest(IReadOnlyList<string> Hashes);

public sealed record MissingBlobsResponse(IReadOnlyList<string> Missing);

// ------------------------------------------------------------------ Abfragen

public sealed record DocumentSummary(
    Guid Id,
    string Number,
    string FolderPath,
    string FileName,
    CadSystem CadSystem,
    DocumentKind Kind,
    LifecycleState State,
    string Revision,
    int LatestVersion,
    string? LockedBy,
    Guid? ProjectId = null,
    string? ProjectNumber = null,
    string? PreviewHash = null);

public sealed record ReferenceInfo(Guid DocumentId, string FolderPath, string FileName, int Version);

public sealed record DocumentVersionInfo(
    int Version,
    string BlobHash,
    long Size,
    string CreatedBy,
    DateTime CreatedAtUtc,
    string? Comment,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyList<ReferenceInfo> References,
    string? ReleasedRevision = null,
    string? PreviewHash = null);

// ------------------------------------------------------------------ Projekte und Felder

public enum ProjectStatus { Open, Closed }

/// <summary>Projekt (= Auftrag). Dokumente werden ueber den ersten Ordner ("25031 - ...") automatisch zugeordnet.</summary>
public sealed record ProjectInfo(
    Guid Id,
    string Number,
    string Name,
    string? Customer,
    ProjectStatus Status,
    IReadOnlyDictionary<string, string> Attributes,
    int DocumentCount,
    DateTime CreatedAtUtc,
    string CreatedBy);

public sealed record ProjectSaveRequest(
    string Number,
    string Name,
    string? Customer = null,
    ProjectStatus Status = ProjectStatus.Open,
    IReadOnlyDictionary<string, string>? Attributes = null);

/// <summary>Auf welcher Ebene ein Feld gepflegt wird.</summary>
public enum FieldLevel { Project, Document, Sheet }

/// <summary>Woher der Wert eines Feldes kommt.</summary>
public enum FieldSource
{
    /// <summary>Im PDM am Dokument eingegeben.</summary>
    Manual,
    /// <summary>Vom Projekt geerbt (einmal eingeben, ueberall verwenden).</summary>
    Project,
    /// <summary>Vom PDM gesetzt (Index, Freigabe, Dokumentnummer ...).</summary>
    Pdm,
}

/// <summary>
/// Felddefinition mit Mapping auf die CAD-Systeme ("fest definierte Spalten").
/// <see cref="InventorTarget"/>: "PropertySet|Name", z. B. "Inventor User Defined Properties|BENENNUNG1".
/// <see cref="HiCadTarget"/>: "Ebene:Attribut", z. B. "Teil:$BB" oder "Blatt:..." (null = noch festzulegen).
/// </summary>
public sealed record FieldDefinitionInfo(
    string Key,
    string Label,
    FieldLevel Level,
    FieldSource Source,
    string? SourceField,
    string? InventorTarget,
    string? HiCadTarget,
    int SortOrder);

/// <summary>
/// Wert eines Feldes an einem Dokument: was das PDM vorgibt (<see cref="Value"/>), woher es kommt (<see cref="Origin"/>),
/// was zuletzt in der Datei stand (<see cref="FileValue"/>) und ob beides uebereinstimmt.
/// </summary>
public sealed record DocumentFieldInfo(
    string Key,
    string Label,
    FieldSource Source,
    string? Value,
    string Origin,
    string? FileValue,
    string? InventorTarget,
    string? HiCadTarget,
    bool? InSync,
    bool Editable);

/// <summary>Manuelle Feldwerte eines Dokuments setzen (leerer Wert = loeschen).</summary>
public sealed record SetFieldsRequest(IReadOnlyDictionary<string, string?> Values);

/// <summary>
/// Beziehung Modell &lt;-&gt; Zeichnung (aus den Referenzen der neuesten Zeichnungsversion).
/// Je nach Abfrage ist <see cref="DocumentId"/> die Zeichnung (fuer ein Modell) oder das Modell (fuer eine Zeichnung).
/// <see cref="ModelVersion"/> ist die Modellversion, die die Zeichnung zeigt; weicht sie von
/// <see cref="ModelLatestVersion"/> ab, ist die Zeichnung veraltet. <see cref="Primary"/> = false: Das Modell steckt nur
/// ueber ein anderes Modell der Zeichnung mit drin (Blech in der Baugruppenzeichnung); fuer die Freigaberegel zaehlt es nicht.
/// </summary>
public sealed record DrawingRelation(
    Guid DocumentId,
    string Number,
    string FolderPath,
    string FileName,
    DocumentKind Kind,
    LifecycleState State,
    string Revision,
    int ModelVersion,
    int ModelLatestVersion,
    bool Primary = true)
{
    public bool UpToDate => ModelVersion == ModelLatestVersion;
}

public sealed record DocumentDetail(DocumentSummary Summary, IReadOnlyList<DocumentVersionInfo> Versions);

public sealed record WhereUsedEntry(Guid DocumentId, string Number, string FolderPath, string FileName, int ParentVersion, int ChildVersion);

public sealed record NextNumberResponse(string Key, string Number);

public sealed record AuditEntryInfo(DateTime TimestampUtc, string User, string Action, Guid? DocumentId, string? Details);

/// <summary>
/// Oeffentliche Serverinfo (ohne Anmeldung, GET /api/info): fuer Setup (Verbindungstest) und Versionspruefung der Arbeitsplaetze.
/// </summary>
public sealed record ServerInfo(string Product, string Version, int ApiLevel, string Machine, string Database);

/// <summary>Stand der Schnittstelle. Wird erhoeht, wenn aeltere Arbeitsplaetze nicht mehr mit dem Server zusammenpassen.</summary>
public static class PdmApiInfo
{
    public const int ApiLevel = 1;
}

/// <summary>Fehlerantwort des Servers mit maschinenlesbarem Code.</summary>
public sealed record PdmProblem(string Code, string Message, IReadOnlyList<string>? Details = null);

public static class PdmProblemCodes
{
    public const string InvalidRequest = "invalid-request";
    public const string MissingBlobs = "missing-blobs";
    public const string Locked = "locked";
    public const string HashMismatch = "hash-mismatch";
    public const string NotFound = "not-found";
    public const string NotEditable = "not-editable";
    public const string InvalidTransition = "invalid-transition";
    public const string ChildrenNotReleased = "children-not-released";
    public const string FourEyes = "four-eyes";
    public const string Duplicate = "duplicate";
    public const string DrawingsNotReleased = "drawings-not-released";
}

/// <summary>Gemeinsame JSON-Einstellungen fuer Server und Clients.</summary>
public static class PdmJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    public static void Apply(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.PropertyNameCaseInsensitive = true;
        if (!options.Converters.OfType<JsonStringEnumConverter>().Any())
        {
            options.Converters.Add(new JsonStringEnumConverter());
        }
    }

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions();
        Apply(options);
        return options;
    }
}
