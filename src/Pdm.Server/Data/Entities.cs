using Pdm.Contracts;

namespace Pdm.Server.Data;

/// <summary>
/// Ein verwaltetes Dokument (CAD-Datei, Zeichnung, PDF ...). Identifiziert ueber Ordner + Dateiname
/// im Tresor; die eigentlichen Inhalte stecken in den Versionen.
/// </summary>
public sealed class Document
{
    public Guid Id { get; set; }

    /// <summary>Vom PDM vergebene, eindeutige Dokumentnummer (unabhaengig vom Dateinamen).</summary>
    public string Number { get; set; } = "";

    /// <summary>Logischer Ordner im Tresor, z. B. "25031/01_Baugruppe" (immer mit '/').</summary>
    public string FolderPath { get; set; } = "";

    public string FileName { get; set; } = "";

    /// <summary>Eindeutiger, normalisierter Schluessel aus Ordner und Dateiname (Gross-/Kleinschreibung egal).</summary>
    public string PathKey { get; set; } = "";

    public CadSystem CadSystem { get; set; }

    public DocumentKind Kind { get; set; }

    public LifecycleState State { get; set; } = LifecycleState.InWork;

    /// <summary>Fachlicher Index (A, B, C ...). "-" solange nie freigegeben.</summary>
    public string Revision { get; set; } = "-";

    public int LatestVersion { get; set; }

    public string? LockedBy { get; set; }

    public DateTime? LockedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public string CreatedBy { get; set; } = "";

    public string? ReleasedBy { get; set; }

    public DateTime? ReleasedAtUtc { get; set; }

    public List<DocumentVersion> Versions { get; set; } = new();

    public static string MakePathKey(string folderPath, string fileName) =>
        (NormalizeFolder(folderPath) + "/" + fileName.Trim()).ToUpperInvariant();

    public static string NormalizeFolder(string folderPath) =>
        string.Join("/", folderPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}

/// <summary>
/// Technische Version eines Dokuments = ein Check-in. Unveraenderlich: einmal angelegt, wird sie nie geaendert.
/// </summary>
public sealed class DocumentVersion
{
    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public Document? Document { get; set; }

    public int VersionNumber { get; set; }

    /// <summary>SHA-256 des Dateiinhalts (Kleinbuchstaben-Hex) = Schluessel im Dateitresor.</summary>
    public string BlobHash { get; set; } = "";

    public long Size { get; set; }

    public string CreatedBy { get; set; } = "";

    public DateTime CreatedAtUtc { get; set; }

    public string? Comment { get; set; }

    public Guid CheckInId { get; set; }

    /// <summary>Index, unter dem genau diese Version freigegeben wurde (null = nie freigegeben).</summary>
    public string? ReleasedRevision { get; set; }

    /// <summary>Momentaufnahme der CAD-Eigenschaften (iProperties / HiCAD-Attribute) zum Zeitpunkt des Check-ins.</summary>
    public Dictionary<string, string> Properties { get; set; } = new();

    public List<VersionReference> References { get; set; } = new();
}

/// <summary>
/// CAD-Referenz "wie gespeichert": Elternversion -> exakte Kindversion. Basis fuer Reproduzierbarkeit
/// und Verwendungsnachweis.
/// </summary>
public sealed class VersionReference
{
    public Guid Id { get; set; }

    public Guid ParentVersionId { get; set; }

    public DocumentVersion? ParentVersion { get; set; }

    public Guid ChildVersionId { get; set; }

    public DocumentVersion? ChildVersion { get; set; }
}

/// <summary>Registrierter Dateiinhalt im Tresor (content-addressed, dedupliziert).</summary>
public sealed class FileBlob
{
    public string Hash { get; set; } = "";

    public long Size { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Nummernkreis. <see cref="Revision"/> dient als Konkurrenz-Token gegen doppelte Nummern.</summary>
public sealed class NumberSequence
{
    public string Key { get; set; } = "";

    public long NextValue { get; set; } = 1;

    public long Revision { get; set; }
}

/// <summary>Revisionssicheres Protokoll: Eintraege werden nur angehaengt, nie geaendert.</summary>
public sealed class AuditEntry
{
    public long Id { get; set; }

    public DateTime TimestampUtc { get; set; }

    public string User { get; set; } = "";

    public string Action { get; set; } = "";

    public Guid? DocumentId { get; set; }

    public string? Details { get; set; }
}
