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

    /// <summary>Fachlicher Index (Standard 001, 002 ...; siehe LifecycleOptions). "-" solange nie freigegeben.</summary>
    public string Revision { get; set; } = "-";

    public int LatestVersion { get; set; }

    public string? LockedBy { get; set; }

    public DateTime? LockedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public string CreatedBy { get; set; } = "";

    public string? ReleasedBy { get; set; }

    public DateTime? ReleasedAtUtc { get; set; }

    public Guid? ProjectId { get; set; }

    public Project? Project { get; set; }

    /// <summary>Artikel, den dieses Dokument beschreibt (Modell = Hauptdokument). Null bei Zeichnungen und Sonstigem.</summary>
    public Guid? ArticleId { get; set; }

    public Article? Article { get; set; }

    /// <summary>Dokumentklasse (E11), z. B. "Blechteil" - bestimmt die zusaetzlichen Felder der Maske.</summary>
    public Guid? ClassId { get; set; }

    public ItemClass? Class { get; set; }

    /// <summary>Vorschaubild der neuesten Version (fuer Listen ohne Versions-Join).</summary>
    public string? LatestPreviewHash { get; set; }

    /// <summary>Im PDM eingegebene Feldwerte (Felder mit Quelle "Manual").</summary>
    public Dictionary<string, string> Fields { get; set; } = new();

    public List<DocumentVersion> Versions { get; set; } = new();

    /// <summary>
    /// Im Papierkorb seit (null = aktiv). Geloeschte Dokumente blendet ein Abfragefilter ueberall aus; ihr
    /// <see cref="PathKey"/> wird frei gemacht, damit dieselbe Datei neu eingecheckt werden kann.
    /// </summary>
    public DateTime? DeletedAtUtc { get; set; }

    public string? DeletedBy { get; set; }

    /// <summary>PathKey eines Dokuments im Papierkorb (eindeutig, kollidiert nie mit einem echten Pfad).</summary>
    public static string TrashPathKey(Guid id) => "~PAPIERKORB/" + id.ToString("N").ToUpperInvariant();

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

    /// <summary>
    /// Ordner und Dateiname, unter denen genau diese Version im Tresor lag (null = vor dem Umbenennen-Feature eingecheckt,
    /// dann gilt der Name des Dokuments). Damit findet ein alter Stand seine Kinder unter ihrem damaligen Namen.
    /// </summary>
    public string? FolderPath { get; set; }

    public string? FileName { get; set; }

    /// <summary>SHA-256 des Dateiinhalts (Kleinbuchstaben-Hex) = Schluessel im Dateitresor.</summary>
    public string BlobHash { get; set; } = "";

    public long Size { get; set; }

    public string CreatedBy { get; set; } = "";

    public DateTime CreatedAtUtc { get; set; }

    public string? Comment { get; set; }

    public Guid CheckInId { get; set; }

    /// <summary>Index, unter dem genau diese Version freigegeben wurde (null = nie freigegeben).</summary>
    public string? ReleasedRevision { get; set; }

    /// <summary>Wann und von wem diese Version freigegeben wurde (E5, fuer "ersetzt Index ... vom").</summary>
    public DateTime? ReleasedAtUtc { get; set; }

    public string? ReleasedBy { get; set; }

    /// <summary>Aenderungstext fuer die Indextabelle, angegeben bei "Zur Pruefung" dieser Version.</summary>
    public string? ChangeNote { get; set; }

    /// <summary>Vorschaubild (PNG im Tresor) dieser Version.</summary>
    public string? PreviewHash { get; set; }

    /// <summary>Momentaufnahme der CAD-Eigenschaften (iProperties / HiCAD-Attribute) zum Zeitpunkt des Check-ins.</summary>
    public Dictionary<string, string> Properties { get; set; } = new();

    public List<VersionReference> References { get; set; } = new();

    /// <summary>Blaetter (nur Zeichnungen), wie beim Check-in gemeldet.</summary>
    public List<DocumentSheet> Sheets { get; set; } = new();

    /// <summary>Struktur (nur Baugruppen, E9): Positionen wie im CAD.</summary>
    public List<StructureItem> Structure { get; set; } = new();
}

/// <summary>
/// Position der Struktur einer Baugruppenversion (E9): Kind-Dokument ODER Bibliotheksartikel (Normteil/Kaufteil ohne Dokument),
/// Vorkommen, Stuecklistenstruktur und - sofern im CAD vorhanden - Pos.-Nr. und Menge aus der strukturierten Stueckliste.
/// </summary>
public sealed class StructureItem
{
    public Guid Id { get; set; }

    public Guid ParentVersionId { get; set; }

    /// <summary>Reihenfolge wie im CAD.</summary>
    public int Sort { get; set; }

    public Guid? ChildDocumentId { get; set; }

    public Document? ChildDocument { get; set; }

    public Guid? ChildArticleId { get; set; }

    public Article? ChildArticle { get; set; }

    public int Occurrences { get; set; }

    public BomStructure BomStructure { get; set; }

    public string? ItemNumber { get; set; }

    public decimal? Quantity { get; set; }

    public string? TotalQuantity { get; set; }

    /// <summary>HiCAD-Szene (E7g): Position der Szenen-Baugruppe, in der die Position steckt (null = oberste Ebene).</summary>
    public string? Within { get; set; }
}

/// <summary>Blatt einer Zeichnungsversion (Unterobjekt, z. B. fuer blattspezifische Felder und Ableitungen je Blatt).</summary>
public sealed class DocumentSheet
{
    public Guid Id { get; set; }

    public Guid DocumentVersionId { get; set; }

    /// <summary>Reihenfolge ab 1.</summary>
    public int SheetIndex { get; set; }

    public string Name { get; set; } = "";

    public Dictionary<string, string> Attributes { get; set; } = new();

    /// <summary>Vorschaubild des Blatts (SHA-256 im Tresor), Version 0.50.0.</summary>
    public string? PreviewHash { get; set; }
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

/// <summary>
/// Auftrag an den Worker (Job-Server), z. B. "PDF aus D000001 Version 3". Ein Worker holt ihn ab (Status Running,
/// befristet bis <see cref="LeaseUntilUtc"/>); meldet er sich nicht zurueck, wird der Auftrag erneut vergeben.
/// </summary>
public sealed class Job
{
    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public Document? Document { get; set; }

    public int VersionNumber { get; set; }

    public DerivativeFormat Format { get; set; }

    public JobTrigger Trigger { get; set; }

    public JobStatus Status { get; set; } = JobStatus.Queued;

    public string CreatedBy { get; set; } = "";

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? StartedAtUtc { get; set; }

    public DateTime? FinishedAtUtc { get; set; }

    public DateTime? LeaseUntilUtc { get; set; }

    public string? Worker { get; set; }

    public int Attempts { get; set; }

    public string? Message { get; set; }

    public Guid? DerivativeId { get; set; }

    /// <summary>Konkurrenz-Token: Zwei Worker duerfen denselben Auftrag nicht gleichzeitig uebernehmen.</summary>
    public long Revision { get; set; }
}

/// <summary>Abgeleitete Datei (PDF, DWG, STEP, DXF) aus einer exakten Dokumentversion; Inhalt liegt im Tresor.</summary>
public sealed class Derivative
{
    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public int VersionNumber { get; set; }

    /// <summary>Index der Quelle beim Erzeugen ("-" = nie freigegeben).</summary>
    public string Revision { get; set; } = "-";

    /// <summary>Stammt aus einer freigegebenen Version (sonst Stempel „ENTWURF“).</summary>
    public bool Released { get; set; }

    public DerivativeFormat Format { get; set; }

    public string FileName { get; set; } = "";

    public string BlobHash { get; set; } = "";

    public long Size { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public string CreatedBy { get; set; } = "";

    /// <summary>Womit erzeugt, z. B. "Inventor 2025.2".</summary>
    public string? Generator { get; set; }

    public Guid JobId { get; set; }
}

/// <summary>
/// Artikel (Erweiterung E8): was gefertigt oder gekauft wird, mit eigener Nummer (A000001, Entscheidung 9).
/// Status und Index folgen dem Hauptdokument; die Sachnummer kommt aus der Datei ("Part Number").
/// </summary>
public sealed class Article
{
    public Guid Id { get; set; }

    public string Number { get; set; } = "";

    public ArticleKind Kind { get; set; }

    /// <summary>Benennung. Beim Anlegen aus der Datei, danach im PDM gepflegt.</summary>
    public string Name { get; set; } = "";

    /// <summary>Sachnummer wie heute (Inventor "Part Number"), wird bei jedem Check-in aus der Datei uebernommen.</summary>
    public string? PartNumber { get; set; }

    /// <summary>Normbezeichnung, z. B. "DIN 625 - 6005" (bei Normteilen).</summary>
    public string? StandardDesignation { get; set; }

    public LifecycleState State { get; set; } = LifecycleState.InWork;

    public string Revision { get; set; } = "-";

    public Guid? ProjectId { get; set; }

    public Project? Project { get; set; }

    public Guid? MainDocumentId { get; set; }

    /// <summary>
    /// Bibliotheksartikel (Normteil, Kaufteil; Entscheidung 10): Schluessel zum Wiedererkennen ueber alle Auftraege
    /// (Normbezeichnung bzw. Sachnummer, gross geschrieben). null bei Artikeln mit Hauptdokument.
    /// </summary>
    public string? LibraryKey { get; set; }

    /// <summary>
    /// HiCAD-Szenenteil (Entscheidung 15): Positionsnummer in der Szene <see cref="MainDocumentId"/>. Ein Artikel je
    /// Position und Szene; Status und Index folgen der Szene. null bei allen anderen Artikeln.
    /// </summary>
    public string? ScenePosition { get; set; }

    /// <summary>Werkstoff aus dem CAD (HiCAD-Teil), bei jedem Check-in aktualisiert.</summary>
    public string? Material { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public string CreatedBy { get; set; } = "";

    public string? ReleasedBy { get; set; }

    public DateTime? ReleasedAtUtc { get; set; }

    /// <summary>Mit dem Hauptdokument in den Papierkorb gelegt (null = aktiv).</summary>
    public DateTime? DeletedAtUtc { get; set; }
}

/// <summary>Projekt (= Auftrag), z. B. 25031 "Diagonale Abstützung" fuer "Autohaus Günster".</summary>
public sealed class Project
{
    public Guid Id { get; set; }

    /// <summary>Projektnummer, eindeutig (Gross-/Kleinschreibung egal, gespeichert in Grossbuchstaben).</summary>
    public string Number { get; set; } = "";

    public string Name { get; set; } = "";

    public string? Customer { get; set; }

    public ProjectStatus Status { get; set; } = ProjectStatus.Open;

    /// <summary>Weitere Projektfelder (frei konfigurierbar).</summary>
    public Dictionary<string, string> Attributes { get; set; } = new();

    public DateTime CreatedAtUtc { get; set; }

    public string CreatedBy { get; set; } = "";

    /// <summary>
    /// Projektteam: Anmeldenamen, durch ";" getrennt. Leer = alle Konstrukteure duerfen aendern (wie vor den Teams). Sonst nur das Team
    /// und der Admin; lesen duerfen alle, pruefen und freigeben bleibt bei der Rolle Pruefer.
    /// </summary>
    public string? Team { get; set; }

    public IReadOnlyList<string> TeamList => (Team ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>Felddefinition mit Mapping auf Inventor-iProperties und HiCAD-Attribute.</summary>
public sealed class FieldDefinition
{
    public string Key { get; set; } = "";

    public string Label { get; set; } = "";

    public FieldLevel Level { get; set; }

    public FieldSource Source { get; set; }

    /// <summary>Quelle bei Project ("Number", "Name", "Customer" oder Zusatzfeld) bzw. Pdm ("Revision", "ReleasedAt", ...).</summary>
    public string? SourceField { get; set; }

    public string? InventorTarget { get; set; }

    public string? HiCadTarget { get; set; }

    public int SortOrder { get; set; }

    /// <summary>Feld einer Klasse (E11); null = gilt fuer alle Dokumente.</summary>
    public Guid? ClassId { get; set; }

    public FieldType Type { get; set; } = FieldType.Text;

    /// <summary>Erlaubte Werte bei Auswahl, durch ";" getrennt.</summary>
    public string? Options { get; set; }

    public bool Required { get; set; }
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

/// <summary>
/// Freie Verknuepfung (E10): Dokument oder Artikel -> Dokument, z. B. Datenblatt oder Pruefbericht. Die Beziehungen aus
/// den Daten (Referenz, Zeichnung, Ableitung, Bauteil-Konstruktion, Struktur) stehen in ihren eigenen Tabellen.
/// </summary>
public sealed class Relation
{
    public Guid Id { get; set; }

    public Guid? SourceDocumentId { get; set; }

    public Guid? SourceArticleId { get; set; }

    public Guid TargetDocumentId { get; set; }

    public Document? TargetDocument { get; set; }

    public RelationType Type { get; set; }

    public string? Note { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public string CreatedBy { get; set; } = "";
}

/// <summary>Ausgabe (Umlauf-Vermerk, E5): welcher Stand eines Dokuments an wen ging.</summary>
public sealed class Issue
{
    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public Document? Document { get; set; }

    public int Version { get; set; }

    /// <summary>Index zum Zeitpunkt der Ausgabe ("-" bei einem Entwurf).</summary>
    public string Revision { get; set; } = "-";

    public bool Released { get; set; }

    public Guid? DerivativeId { get; set; }

    public DerivativeFormat? Format { get; set; }

    public string? IssuedFile { get; set; }

    public string Recipient { get; set; } = "";

    public IssueChannel Channel { get; set; }

    public string? Note { get; set; }

    public DateTime IssuedAtUtc { get; set; }

    public string IssuedBy { get; set; } = "";
}

/// <summary>Dokument- bzw. Artikelklasse (E11) mit eigenen Feldern (FieldDefinition.ClassId).</summary>
public sealed class ItemClass
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    public ClassTarget Target { get; set; }

    public string? Description { get; set; }

    /// <summary>Automatische Einordnung beim Einchecken: "SubType=SheetMetal", "Kind=Drawing", "Ext=.pdf" (leer = nur von Hand).</summary>
    public string? AutoRule { get; set; }
}

/// <summary>Gespeicherte Ansicht (E11): Suche, Filter, ausgeblendete Spalten; persoenlich oder fuer alle.</summary>
public sealed class SavedView
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    public string Owner { get; set; } = "";

    public bool Shared { get; set; }

    public string? Query { get; set; }

    public LifecycleState? State { get; set; }

    public DocumentKind? Kind { get; set; }

    public Guid? ClassId { get; set; }

    public Guid? ProjectId { get; set; }

    public bool LockedOnly { get; set; }

    /// <summary>Ausgeblendete Spalten, durch ";" getrennt.</summary>
    public string? HiddenColumns { get; set; }

    /// <summary>Erweiterte Suchkriterien als JSON (<see cref="SearchCriteria"/>), null = keine.</summary>
    public string? Advanced { get; set; }
}

/// <summary>Mappe (E11): freie Sammlung von Dokumenten.</summary>
public sealed class Collection
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public string Owner { get; set; } = "";

    public bool Shared { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; }

    public List<CollectionItem> Items { get; set; } = new();
}

public sealed class CollectionItem
{
    public Guid CollectionId { get; set; }

    public Guid DocumentId { get; set; }

    public string AddedBy { get; set; } = "";

    public DateTime AddedAtUtc { get; set; }
}

/// <summary>Benutzer mit Rollen (E12). Schluessel ist die Windows-Anmeldung ("WAGNER\mwagn"), ohne Gross-/Kleinschreibung.</summary>
public sealed class PdmUser
{
    public Guid Id { get; set; }

    public string Login { get; set; } = "";

    /// <summary>Anmeldung in Grossbuchstaben fuer den eindeutigen Index.</summary>
    public string LoginKey { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public PdmRole Roles { get; set; }

    public bool Active { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? LastSeenUtc { get; set; }
}

/// <summary>Aufgabe (ToDo, E12): Pruefen oder Ueberarbeiten, fuer eine Person oder eine Rolle.</summary>
public sealed class WorkTask
{
    public Guid Id { get; set; }

    public WorkTaskKind Kind { get; set; }

    public WorkTaskStatus Status { get; set; } = WorkTaskStatus.Open;

    public string Title { get; set; } = "";

    public string? Comment { get; set; }

    public PdmRole? AssignedRole { get; set; }

    public string? AssignedTo { get; set; }

    public string CreatedBy { get; set; } = "";

    public DateTime CreatedAtUtc { get; set; }

    public string? DoneBy { get; set; }

    public DateTime? DoneAtUtc { get; set; }

    public string? Result { get; set; }

    public List<WorkTaskDocument> Documents { get; set; } = new();
}

public sealed class WorkTaskDocument
{
    public Guid TaskId { get; set; }

    public Guid DocumentId { get; set; }

    public Document? Document { get; set; }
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

// ------------------------------------------------------------------ ERP-Uebergabe

/// <summary>Stand einer vorgemerkten ERP-Uebergabe.</summary>
public enum ErpOutboxStatus
{
    /// <summary>Wartet auf den naechsten Sendeversuch.</summary>
    Queued,

    /// <summary>Erfolgreich uebergeben.</summary>
    Done,

    /// <summary>Nach mehreren Versuchen aufgegeben — braucht einen Blick.</summary>
    Failed,
}

/// <summary>
/// Ausgangskorb fuer die ERP-Uebergabe.
///
/// Die Freigabe schreibt hier nur einen Zettel und ist damit fertig. Das
/// Senden passiert danach im Hintergrund. So scheitert keine Freigabe daran,
/// dass das ERP gerade nicht erreichbar ist — und ein misslungener Versuch
/// geht nicht verloren, sondern wird wiederholt.
/// </summary>
public sealed class ErpOutboxEntry
{
    public Guid Id { get; set; }

    public Guid ArticleId { get; set; }

    public Article? Article { get; set; }

    /// <summary>Artikelnummer zum Zeitpunkt des Vormerkens — fuer Liste und Protokoll.</summary>
    public string ArticleNumber { get; set; } = "";

    public ErpOutboxStatus Status { get; set; } = ErpOutboxStatus.Queued;

    /// <summary>Was die Uebergabe ausgeloest hat: Release oder Manual.</summary>
    public string Trigger { get; set; } = "Release";

    public int Attempts { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Fruehester naechster Versuch. Waechst nach jedem Fehlschlag.</summary>
    public DateTime NextAttemptUtc { get; set; }

    public DateTime? SentAtUtc { get; set; }

    public string? LastError { get; set; }
}

/// <summary>
/// Freigabepaket: mehrere Dokumente, die zusammen geprueft und freigegeben werden (z. B. Baugruppe mit Teilen und Zeichnungen),
/// mit gemeinsamem Titel und Aenderungstext. Nummer P000001 ...
/// </summary>
public sealed class ReleasePackage
{
    public Guid Id { get; set; }

    public string Number { get; set; } = "";

    public string Title { get; set; } = "";

    public string? ChangeNote { get; set; }

    public PackageStatus Status { get; set; } = PackageStatus.InReview;

    public string CreatedBy { get; set; } = "";

    public DateTime CreatedAtUtc { get; set; }

    public string? AssignedTo { get; set; }

    public string? ClosedBy { get; set; }

    public DateTime? ClosedAtUtc { get; set; }

    /// <summary>Kommentar beim Absenden bzw. beim Abschluss (Freigabe, Zurueckweisen, Zurueckziehen).</summary>
    public string? Comment { get; set; }

    public List<ReleasePackageItem> Items { get; set; } = new();
}

public sealed class ReleasePackageItem
{
    public Guid PackageId { get; set; }

    public Guid DocumentId { get; set; }

    public Document? Document { get; set; }

    /// <summary>Version beim Absenden.</summary>
    public int Version { get; set; }
}
