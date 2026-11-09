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
    IReadOnlyList<string>? References = null);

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
    string? LockedBy);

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
    string? ReleasedRevision = null);

public sealed record DocumentDetail(DocumentSummary Summary, IReadOnlyList<DocumentVersionInfo> Versions);

public sealed record WhereUsedEntry(Guid DocumentId, string Number, string FolderPath, string FileName, int ParentVersion, int ChildVersion);

public sealed record NextNumberResponse(string Key, string Number);

public sealed record AuditEntryInfo(DateTime TimestampUtc, string User, string Action, Guid? DocumentId, string? Details);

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
