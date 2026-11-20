using System;
using System.Collections.Generic;
using System.Linq;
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
/// <summary>
/// Statuswechsel. <see cref="AssignTo"/> (nur bei "Zur Pruefung", E12): Pruefer, der die Aufgabe bekommt (Anmeldename);
/// ohne Angabe geht sie an alle mit der Rolle Pruefer. <see cref="ChangeNote"/> (nur bei "Zur Pruefung"): Aenderungstext
/// fuer den kommenden Index (Indextabelle im Schriftkopf); wird an der neuesten Version gespeichert.
/// </summary>
public sealed record LifecycleRequest(IReadOnlyList<Guid> DocumentIds, LifecycleAction Action, string? Comment = null, string? AssignTo = null,
    string? ChangeNote = null);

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
    IReadOnlyList<SheetInfo>? Sheets = null,
    IReadOnlyList<StructureEntry>? Structure = null);

/// <summary>Stuecklistenstruktur aus dem CAD (Inventor BOMStructureEnum).</summary>
public enum BomStructure { Normal, Phantom, Reference, Purchased, Inseparable }

/// <summary>
/// Bibliotheksteil, das nicht eingecheckt wird (Content Center, Kaufteil ausserhalb des Auftrags). Entscheidung 10:
/// Es wird EINMAL als Artikel gefuehrt und ueber alle Auftraege wiederverwendet; <see cref="Key"/> erkennt es wieder
/// (die Normbezeichnung bzw. Sachnummer, z. B. "DIN EN 14399-4 - M12 x 45").
/// </summary>
public sealed record LibraryPart(string Key, ArticleKind Kind, string Name, string? StandardDesignation = null, string? PartNumber = null, string? SourcePath = null);

/// <summary>
/// Position in der Struktur einer Baugruppe (Erweiterung E9), je Kind-Datei zusammengefasst. Kind ist entweder eine Datei
/// desselben Check-ins (<see cref="Child"/> = ClientId) oder ein Bibliotheksteil (<see cref="Library"/>).
/// <see cref="Occurrences"/> = Vorkommen direkt in der Baugruppe (0: steht nur in der Stueckliste, z. B. aus einer Phantom-Baugruppe hochgezogen).
/// <see cref="ItemNumber"/>, <see cref="Quantity"/> und <see cref="TotalQuantity"/> kommen aus der strukturierten CAD-Stueckliste,
/// sofern vorhanden (TotalQuantity mit Einheit, z. B. "234.000 mm" bei Profilen).
/// </summary>
public sealed record StructureEntry(
    string? Child,
    LibraryPart? Library,
    int Occurrences,
    BomStructure BomStructure = BomStructure.Normal,
    string? ItemNumber = null,
    decimal? Quantity = null,
    string? TotalQuantity = null,
    ScenePart? Part = null,
    string? Within = null);

/// <summary>
/// Teil INNERHALB einer HiCAD-Szene (Stufe 1: Szene = Dokument, interne Teile = Artikel; Entscheidung 15). Es hat keine
/// eigene Datei; das PDM fuehrt je Position der Szene einen Artikel, dessen Status und Index der Szene folgen.
/// <see cref="Position"/> = HiCAD-Positionsnummer (Schluessel innerhalb der Szene), <see cref="PartNumber"/> = Sachnummer
/// "Auftrag-Position" (z. B. 26001-1002, <see cref="SceneParts.PartNumber"/>).
/// </summary>
public sealed record ScenePart(string Position, ArticleKind Kind, string Name, string? Material = null, string? PartNumber = null);

public static class SceneParts
{
    /// <summary>Auftragsnummer aus dem Tresorpfad ("26001 - Günster/06_Zeichnungen" -> "26001"), sonst null.</summary>
    public static string? OrderNumber(string? folderPath)
    {
        if (string.IsNullOrEmpty(folderPath)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(folderPath, @"(?:^|/)(\d{5})(?=\D|$)");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>Sachnummer eines Szenenteils: Auftrag-Position (Entscheidung 15), ohne Auftrag nur die Position.</summary>
    public static string PartNumber(string? folderPath, string position) =>
        OrderNumber(folderPath) is { } order ? $"{order}-{position}" : position;

    /// <summary>
    /// Einzelne Vorkommen aus dem Teilebaum (je Knoten Count 1) je (Baugruppe, Position) zusammenfassen (E7g). Die Menge
    /// gilt je EINE Baugruppe: Vorkommen geteilt durch die Anzahl der Baugruppen mit dieser Position in der Szene (in HiCAD
    /// ist jede eingebaute Baugruppe ein eigener Knoten mit eigenen Unterteilen). Sortiert: oberste Ebene, dann je Baugruppe.
    /// </summary>
    public static List<ScenePosition> Group(IEnumerable<ScenePosition> occurrences)
    {
        var all = occurrences.ToList();
        var instances = all.Where(o => o.Kind == ArticleKind.Assembly && !o.Standard)
            .GroupBy(o => o.Position, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(o => o.Count), StringComparer.Ordinal);
        return all
            .GroupBy(o => (o.Within, o.Position, o.Standard))
            .Select(g =>
            {
                var first = g.First();
                var total = g.Sum(x => x.Count);
                var count = first.Within is { } w && instances.TryGetValue(w, out var n) && n > 1
                    ? Math.Max(1, (int)Math.Round(total / (double)n))
                    : total;
                return first with { Material = g.Select(x => x.Material).FirstOrDefault(m => !string.IsNullOrEmpty(m)), Count = count };
            })
            .OrderBy(p => p.Within is null ? 0 : 1)
            .ThenBy(p => Number(p.Within)).ThenBy(p => p.Within, StringComparer.Ordinal)
            .ThenBy(p => Number(p.Position)).ThenBy(p => p.Position, StringComparer.Ordinal)
            .ToList();
    }

    private static int Number(string? position) => int.TryParse(position, out var n) ? n : position is null ? -1 : int.MaxValue;
}

/// <summary>
/// Stuecklistenposition einer HiCAD-Szene innerhalb ihrer Baugruppe. <see cref="Within"/> = Position der naechsten
/// uebergeordneten Baugruppe mit Positionsnummer (null = oberste Ebene), <see cref="Count"/> = Menge je EINE solche
/// Baugruppe (E7g, mehrstufige Stueckliste).
/// </summary>
public sealed record ScenePosition(string Position, bool Standard, ArticleKind Kind, string Name, string? Material, int Count, string? Within = null);

/// <summary>
/// Blatt einer Zeichnung (Inventor-Blatt bzw. HiCAD-Blatt). <see cref="Index"/> ist die Reihenfolge ab 1,
/// <see cref="Name"/> der Name im CAD ("Blatt:1"), <see cref="Attributes"/> blattspezifische Werte (Format, Massstab ...).
/// </summary>
/// <param name="PreviewHash">Vorschaubild dieses Blatts (Version 0.50.0, HiCAD-Szenen mit mehreren Blaettern); null = keins.</param>
public sealed record SheetInfo(int Index, string Name, IReadOnlyDictionary<string, string>? Attributes = null, string? PreviewHash = null);

/// <summary>Ein Check-in: alle Dateien werden in EINER Transaktion uebernommen - alles oder nichts.</summary>
public sealed record CheckInRequest(IReadOnlyList<CheckInFile> Files, string? Comment = null, bool KeepLocked = false);

public sealed record CheckInResultFile(string ClientId, Guid DocumentId, string DocumentNumber, int Version, bool Created, bool NewVersion);

/// <param name="Notes">
/// Hinweise des Servers zum Check-in, z. B. eine Datei mit EN-Nummer, die es im PDM schon an anderer Stelle gibt
/// (0.69.0). Die Clients zeigen sie zusammen mit ihren eigenen Hinweisen.
/// </param>
public sealed record CheckInResult(Guid TransactionId, IReadOnlyList<CheckInResultFile> Files, IReadOnlyList<string>? Notes = null);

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
    string? PreviewHash = null,
    Guid? ArticleId = null,
    string? ArticleNumber = null,
    Guid? ClassId = null,
    string? ClassName = null,
    DocumentHint Hints = DocumentHint.None);

/// <summary>
/// Hinweise an einem Dokument (E13, ⚠ in den Listen): Zeichnung zeigt einen alten Modellstand, Ableitungen sind veraltet,
/// ein PDM-Feld weicht von der Datei ab.
/// </summary>
[Flags]
public enum DocumentHint { None = 0, DrawingOutdated = 1, DerivativeOutdated = 2, FieldMismatch = 4 }

/// <summary>
/// Stand eines Dokuments fuer den Abgleich mit dem Arbeitsbereich (E13): neueste Version mit Inhalt (Hash) und Zeitpunkt.
/// </summary>
public sealed record WorkspaceEntry(Guid DocumentId, string Number, string FolderPath, string FileName, int Version, string BlobHash, long Size,
    DateTime VersionCreatedAtUtc, LifecycleState State, string? LockedBy);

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
    string? PreviewHash = null,
    string? ChangeNote = null);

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
    string CreatedBy,
    IReadOnlyList<string>? Team = null);

public sealed record ProjectSaveRequest(
    string Number,
    string Name,
    string? Customer = null,
    ProjectStatus Status = ProjectStatus.Open,
    IReadOnlyDictionary<string, string>? Attributes = null,
    IReadOnlyList<string>? Team = null);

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
    int SortOrder,
    Guid? ClassId = null,
    FieldType Type = FieldType.Text,
    string? Options = null,
    bool Required = false);

/// <summary>Datentyp eines Feldes (E11). Auswahl: erlaubte Werte in <c>Options</c>, durch ";" getrennt.</summary>
public enum FieldType { Text, Number, Choice }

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
    bool Editable,
    FieldType Type = FieldType.Text,
    string? Options = null,
    bool Required = false,
    string? ClassName = null,
    string? Sheet = null);

/// <summary>Manuelle Feldwerte eines Dokuments setzen (leerer Wert = loeschen).</summary>
public sealed record SetFieldsRequest(IReadOnlyDictionary<string, string?> Values);

// ------------------------------------------------------------------ Felder in die Dateien uebertragen (Erweiterung E6)

/// <summary>
/// Fuer welche Dokumente ein Uebertragungsplan gewuenscht ist. <see cref="ForSubmit"/>: vor "Zur Pruefung" - dann gehoert
/// der KOMMENDE Index dazu (Entscheidung 14: der Index steht ab der Pruefung im Schriftkopf).
/// <see cref="Writer"/>: wer schreibt - Inventor (Explorer ueber Apprentice) oder HiCAD (das PDM-Plugin in der offenen Szene, E7).
/// Fuer HiCAD enthaelt der Plan ALLE Werte mit HiCAD-Ziel (das Plugin vergleicht mit der offenen Szene), PropertySet ist
/// "Szene" bzw. "Blatt:&lt;Blatt&gt;", Name das Attribut. Dazu die Indextabelle (Schluessel <see cref="RevisionTable.KeyPrefix"/>):
/// die letzten freigegebenen Indizes, mit <see cref="ForSubmit"/> auch der kommende mit <see cref="ChangeNote"/>.
/// </summary>
public sealed record TransferRequest(IReadOnlyList<Guid> DocumentIds, bool ForSubmit = false, CadSystem Writer = CadSystem.Inventor,
    string? ChangeNote = null);

/// <summary>
/// Indextabelle im Schriftkopf (HiCAD, Plankopf W+E): Zeilen von unten nach oben (A = unterste), je Zeile Index, Datum,
/// Aenderung, Name. Es stehen die letzten <see cref="Rows"/> Indizes darin, der neueste oben. Schluessel der
/// Uebertragungswerte: "indextabelle.A.1" (Zeile A, Spalte 1).
/// </summary>
public static class RevisionTable
{
    public const string KeyPrefix = "indextabelle.";

    /// <summary>Szenenattribute je Zeile (Index, Datum, Aenderung, Name) laut Standard-Map SchrFe_ausAttr.dat.</summary>
    public static readonly IReadOnlyList<IReadOnlyList<string>> HiCadAttributes =
    [
        ["_SZNATTRS37", "_SZNATTRS38", "_SZNATTRS39", "_SZNATTRS40"],
        ["_SZNATTRS41", "_SZNATTRS42", "_SZNATTRS43", "_SZNATTRS44"],
        ["_SZNATTRS45", "_SZNATTRS46", "_SZNATTRS47", "_SZNATTRS48"],
    ];

    public static int Rows => HiCadAttributes.Count;

    public static readonly IReadOnlyList<string> Columns = ["Index", "Datum", "Änderung", "Name"];

    /// <summary>Aenderungstext des ersten Index, wenn keiner angegeben ist.</summary>
    public const string FirstIssue = "Erstausgabe";

    public static string RowName(int row) => ((char)('A' + row)).ToString();

    public static string Key(int row, int column) => $"{KeyPrefix}{RowName(row)}.{column + 1}";

    public static bool IsKey(string key, out string row)
    {
        row = "";
        if (!key.StartsWith(KeyPrefix, StringComparison.Ordinal) || key.Length < KeyPrefix.Length + 1) return false;
        row = key.Substring(KeyPrefix.Length, 1);
        return true;
    }
}

/// <summary>Ein Wert, der in die Datei muss: iProperty-Satz und Name aus dem Inventor-Ziel der Felddefinition.</summary>
public sealed record TransferValue(string Key, string Label, string PropertySet, string Name, string Value, string? FileValue);

/// <summary>
/// Uebertragungsplan je Dokument (E6). <see cref="BlobHash"/>/<see cref="Version"/>: der PDM-Stand, den die Datei im
/// Arbeitsbereich haben muss - sonst hat sie nicht eingecheckte Aenderungen und wird nicht angefasst.
/// <see cref="Allowed"/> false mit <see cref="Reason"/>: z. B. freigegeben oder von anderen ausgecheckt.
/// </summary>
public sealed record TransferPlan(
    Guid DocumentId,
    string Number,
    string FolderPath,
    string FileName,
    int Version,
    string BlobHash,
    bool Allowed,
    string? Reason,
    IReadOnlyList<TransferValue> Values);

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

// ------------------------------------------------------------------ Artikel (Erweiterung E8)

/// <summary>Teiletyp eines Artikels (wie in HELiOS: Product, Assembly, Part, Others).</summary>
public enum ArticleKind { Product, Assembly, Part, StandardPart, Purchased, Other }

/// <summary>
/// Artikel = das, was gefertigt oder gekauft wird (Entscheidung 9: eigene Nummer A000001 …). Beschrieben wird er von
/// Dokumenten; das Hauptdokument ist das Modell ("Bauteil-Konstruktion"). Status und Index folgen dem Hauptdokument.
/// <see cref="PartNumber"/> ist die heutige Sachnummer bzw. Inventor-"Part Number".
/// </summary>
public sealed record ArticleSummary(
    Guid Id,
    string Number,
    ArticleKind Kind,
    string Name,
    string? PartNumber,
    string? StandardDesignation,
    LifecycleState State,
    string Revision,
    Guid? ProjectId,
    string? ProjectNumber,
    DocumentSummary? MainDocument);

/// <summary>
/// Artikel mit allen beschreibenden Dokumenten, den Zeichnungen seines Hauptdokuments und seiner Verwendung
/// (Baugruppen, deren neueste Version ihn enthaelt).
/// </summary>
public sealed record ArticleDetail(ArticleSummary Article, IReadOnlyList<DocumentSummary> Documents, IReadOnlyList<DocumentSummary> Drawings,
    IReadOnlyList<ArticleUsage>? Usage = null);

/// <summary>Verwendung eines Artikels: in welcher Baugruppe, mit welcher Menge und Position.</summary>
public sealed record ArticleUsage(DocumentSummary Assembly, string? AssemblyArticleNumber, string? ItemNumber, decimal Quantity);

// ------------------------------------------------------------------ Struktur und Stueckliste (Erweiterung E9)

/// <summary>
/// Knoten der Modellstruktur einer Baugruppenversion: Kind-Dokument (mit Artikel) oder Bibliotheksteil (nur Artikel).
/// <see cref="Children"/> ist die Struktur der neuesten Version des Kind-Dokuments.
/// </summary>
public sealed record StructureNode(
    string? ItemNumber,
    int Occurrences,
    decimal Quantity,
    string? TotalQuantity,
    BomStructure BomStructure,
    DocumentSummary? Document,
    ArticleSummary? Article,
    IReadOnlyList<StructureNode> Children)
{
    /// <summary>Gehoert in die Stueckliste (Referenz- und Phantomteile nicht).</summary>
    public bool BomRelevant => BomStructure is not (BomStructure.Reference or BomStructure.Phantom);
}

// ------------------------------------------------------------------ Beziehungen: Ziele und Quellen (Erweiterung E10)

/// <summary>
/// Art einer Beziehung. Die ersten fuenf ergeben sich aus den Daten (Referenz, Zeichnung zu Modell, Ableitung,
/// Artikel zu Dokument = "Bauteil-Konstruktion", Struktur); die uebrigen setzt der Anwender frei (Datenblatt ...).
/// </summary>
public enum RelationType { Reference, Drawing, Derivative, Construction, Structure, Datasheet, TestReport, Certificate, Calculation, Other }

/// <summary>
/// Eine Beziehung aus Sicht eines Objekts. Gegenueber ist ein Dokument, ein Artikel oder eine Ableitung.
/// <see cref="Id"/> nur bei freien Verknuepfungen (loeschbar). <see cref="Hint"/> z. B. "Version 3, neuere Version 4 vorhanden".
/// </summary>
public sealed record RelationInfo(
    RelationType Type,
    DocumentSummary? Document,
    ArticleSummary? Article,
    DerivativeInfo? Derivative,
    string? Hint = null,
    Guid? Id = null,
    string? Note = null,
    string? CreatedBy = null,
    DateTime? CreatedAtUtc = null)
{
    public bool Manual => Id is not null;
}

/// <summary>Ziele (worauf das Objekt verweist) und Quellen (was auf das Objekt verweist).</summary>
public sealed record RelationsInfo(IReadOnlyList<RelationInfo> Targets, IReadOnlyList<RelationInfo> Sources);

/// <summary>Freie Verknuepfung anlegen: Quelle ist ein Dokument ODER ein Artikel, Ziel ist ein Dokument (z. B. Datenblatt-PDF).</summary>
public sealed record RelationCreateRequest(Guid? SourceDocumentId, Guid? SourceArticleId, Guid TargetDocumentId, RelationType Type, string? Note = null);

// ------------------------------------------------------------------ Umlauf-Vermerk (Erweiterung E5)

/// <summary>Wie eine Ausgabe herausging.</summary>
public enum IssueChannel { Download, Email, Print, Manual }

/// <summary>
/// Ausgabe erfassen: Dokument (bzw. eine seiner Ableitungen) an einen Empfaenger. Ohne Version gilt die Version der
/// Ableitung, sonst der neueste freigegebene Stand, sonst die neueste Version. Empfaenger frei, Vorschlaege ueber
/// <c>GET /api/issues/recipients</c> (Entscheidung 7).
/// </summary>
public sealed record IssueCreateRequest(
    Guid DocumentId,
    string Recipient,
    IssueChannel Channel,
    Guid? DerivativeId = null,
    int? Version = null,
    string? Note = null,
    DateTime? IssuedAtUtc = null);

/// <summary>
/// Ausgabe ("Umlauf-Vermerk"). <see cref="Superseded"/>: inzwischen ist ein neuerer Index freigegeben (bzw. bei einem
/// ausgegebenen Entwurf: eine neuere Version da) - der Empfaenger hat einen alten Stand. <see cref="Replaced"/>: derselbe
/// Empfaenger hat danach einen neueren Stand bekommen, die Ausgabe ist erledigt.
/// </summary>
public sealed record IssueInfo(
    Guid Id,
    Guid DocumentId,
    string DocumentNumber,
    string FileName,
    int Version,
    string Revision,
    bool Released,
    DerivativeFormat? Format,
    string? IssuedFile,
    string Recipient,
    IssueChannel Channel,
    string? Note,
    DateTime IssuedAtUtc,
    string IssuedBy,
    bool Superseded,
    bool Replaced,
    string CurrentRevision,
    Guid? ProjectId = null,
    string? ProjectNumber = null)
{
    /// <summary>Empfaenger hat einen alten Stand und muss informiert werden.</summary>
    public bool Outstanding => Superseded && !Replaced;
}

/// <summary>Umlauf eines Dokuments: alle Ausgaben und ein Satz fuer die Anzeige ("Im Umlauf: Index 001 bei Fertigung, Kunde").</summary>
public sealed record CirculationInfo(IReadOnlyList<IssueInfo> Issues, string Summary);

/// <summary>Zeile der Zeichnungsliste eines Projekts (Spalten wie in der Vorlage von W+E).</summary>
public sealed record DrawingListRow(
    Guid DocumentId,
    string DrawingNumber,
    string DocumentNumber,
    string Title,
    LifecycleState State,
    string Revision,
    DateTime? ReleasedAtUtc,
    string? ReleasedBy,
    DateTime? LastIssuedAtUtc,
    string? PreviousRevision,
    DateTime? PreviousReleasedAtUtc,
    string? Remarks);

public sealed record DrawingListInfo(ProjectInfo Project, IReadOnlyList<DrawingListRow> Rows);

/// <summary>Stuecklistenart: Strukturiert (erste Ebene wie im CAD, Phantome aufgeloest) oder Teileliste (alle Ebenen, Mengen multipliziert).</summary>
public enum BomMode { Structured, PartsOnly }

/// <summary>Zeile einer Stueckliste.</summary>
public sealed record BomRow(
    string Position,
    decimal Quantity,
    string? TotalQuantity,
    string? ArticleNumber,
    ArticleKind? Kind,
    string Name,
    string? PartNumber,
    string? StandardDesignation,
    string? DocumentNumber,
    string? FileName,
    LifecycleState? State,
    string? Revision,
    BomStructure BomStructure,
    string? Material = null,
    int Level = 0);

/// <summary>Stueckliste einer Baugruppe (neueste Version).</summary>
public sealed record BomInfo(DocumentSummary Assembly, int Version, BomMode Mode, IReadOnlyList<BomRow> Rows);

/// <summary>Stammdaten eines Artikels aendern (nur solange er in Arbeit ist).</summary>
public sealed record ArticleSaveRequest(string Name, ArticleKind Kind, string? StandardDesignation = null);

// ------------------------------------------------------------------ Ableitungen und Auftraege (Erweiterung E4)

/// <summary>Ausgabeformate. Dxf = Blech-Abwicklung. Preview = Vorschaubild (PNG) einer HiCAD-Szene nachholen (Version 0.48.0): kein Ableitungsdokument, das Bild haengt danach an der Version.
/// PdfSheets (Version 0.51.0) = PDF je Blatt als ZIP; entsteht zusammen mit der PDF einer Zeichnung mit mehreren Blaettern, wird nie einzeln beauftragt.
/// Mesh (Version 0.55.0) = leichtes 3D-Netz fuer die Ansicht (HiCAD: STL, Inventor: glTF/GLB); entsteht zusammen mit dem STEP.</summary>
public enum DerivativeFormat { Pdf, Dwg, Step, Dxf, Preview, PdfSheets, Mesh }

public enum JobStatus { Queued, Running, Done, Failed, Canceled }

/// <summary>Wie ein Auftrag entstand: im Explorer angestossen oder automatisch bei Freigabe.</summary>
public enum JobTrigger { Manual, Release }

/// <summary>Ableitungen fuer Dokumente anfordern. Ohne Formate: Standard je Art (Zeichnung PDF+DWG, Modell STEP, Blech zusaetzlich DXF).</summary>
public sealed record DeriveRequest(IReadOnlyList<Guid> DocumentIds, IReadOnlyList<DerivativeFormat>? Formats = null);

public sealed record JobInfo(
    Guid Id,
    Guid DocumentId,
    string DocumentNumber,
    string FileName,
    int Version,
    DerivativeFormat Format,
    JobTrigger Trigger,
    JobStatus Status,
    string CreatedBy,
    DateTime CreatedAtUtc,
    DateTime? StartedAtUtc,
    DateTime? FinishedAtUtc,
    string? Worker,
    int Attempts,
    string? Message,
    Guid? DerivativeId);

/// <summary>
/// Erzeugte Datei zu einer exakten Dokumentversion. <see cref="Current"/>: Quelle ist noch der aktuelle Stand
/// (gleiche Version und gleicher Index) - sonst ist die Ableitung veraltet.
/// </summary>
public sealed record DerivativeInfo(
    Guid Id,
    Guid DocumentId,
    int Version,
    string Revision,
    bool Released,
    DerivativeFormat Format,
    string FileName,
    string BlobHash,
    long Size,
    DateTime CreatedAtUtc,
    string CreatedBy,
    string? Generator,
    bool Current);

// ---- Schnittstelle fuer den Worker (Job-Server)

/// <see cref="CadSystems"/>: welche Quelldateien der Worker verarbeiten kann (null = nur Inventor, wie Worker vor E7).
public sealed record ClaimRequest(string Worker, IReadOnlyList<DerivativeFormat> Formats, IReadOnlyList<CadSystem>? CadSystems = null);

/// <summary>Eine Datei des Auftrags (Wurzel und alle referenzierten Dateien "wie gespeichert").</summary>
public sealed record WorkFile(int Index, string FolderPath, string FileName, string BlobHash, int Version, bool IsRoot);

/// <summary>Referenz innerhalb des Auftrags (Index der Eltern- und Kinddatei in <see cref="JobWork.Files"/>).</summary>
public sealed record WorkReference(int Parent, int Child);

/// <summary>Alles, was der Worker fuer einen Auftrag braucht, inklusive der Angaben fuer den PDF-Stempel.</summary>
public sealed record JobWork(
    Guid JobId,
    DerivativeFormat Format,
    Guid DocumentId,
    string DocumentNumber,
    string FolderPath,
    string FileName,
    int Version,
    string Revision,
    bool Released,
    DateTime? ReleasedAtUtc,
    string? ReleasedBy,
    string TargetFileName,
    IReadOnlyList<WorkFile> Files,
    IReadOnlyList<WorkReference> References,
    bool Color = false,
    bool CopyToOrderFolder = true,
    string? OrderSubfolder = null,
    bool PdfFooter = true,
    bool CentralDrawings = false);

/// <param name="Sheets">Nur bei Vorschau-Auftraegen: ein Bild je Blatt (Version 0.50.0).</param>
public sealed record JobResult(string BlobHash, long Size, string FileName, string? Generator = null, string? Message = null,
    IReadOnlyList<SheetPreview>? Sheets = null,
    IReadOnlyList<JobExtra>? Extras = null);

/// <summary>Weitere Ableitung aus demselben Auftrag (0.51.0: "PDF je Blatt" als ZIP neben der Gesamt-PDF).</summary>
public sealed record JobExtra(DerivativeFormat Format, string BlobHash, long Size, string FileName);

/// <summary>Vorschaubild eines Zeichnungsblatts (Blattnummer ab 1, wie <see cref="SheetInfo.Index"/>).</summary>
public sealed record SheetPreview(int Index, string BlobHash);

public sealed record JobFailure(string Message, bool Retry = false);

/// <summary>Fehlgeschlagene oder abgebrochene Auftraege erneut einreihen (Jobuebersicht).</summary>
public sealed record JobRetryRequest(IReadOnlyList<Guid> JobIds);

/// <summary>
/// Ein Worker (Inventor-Worker oder HiCAD-Plugin), wie er sich zuletzt beim Server gemeldet hat.
/// Der Server merkt sich das nur im Speicher: Nach einem Neustart erscheinen Worker wieder mit ihrer naechsten Abfrage.
/// </summary>
public sealed record WorkerInfo(
    string Name,
    string User,
    IReadOnlyList<DerivativeFormat> Formats,
    IReadOnlyList<CadSystem> CadSystems,
    DateTime LastSeenUtc,
    string? CurrentJob);

/// <summary>
/// Oeffentliche Serverinfo (ohne Anmeldung, GET /api/info): fuer Setup (Verbindungstest) und Versionspruefung der Arbeitsplaetze.
/// </summary>
public sealed record ServerInfo(string Product, string Version, int ApiLevel, string Machine, string Database);

/// <summary>Stand der Schnittstelle. Wird erhoeht, wenn aeltere Arbeitsplaetze nicht mehr mit dem Server zusammenpassen.</summary>
public static class PdmApiInfo
{
    public const int ApiLevel = 22;   // 2: Ableitungen (E4), 3: Artikel (E8), 4: Struktur (E9), 5: Beziehungen (E10), 6: Umlauf (E5), 7: Felder uebertragen (E6), 8: Index bei Zur Pruefung, 9: Rollen und Aufgaben (E12), 10: Klassen, Ansichten, Mappen (E11), 11: Arbeitsbereich, Hinweise (E13), 12: HiCAD-Plugin, Blattfelder (E7), 13: Indextabelle (Aenderungstext je Index), 14: HiCAD-Szenenteile als Artikel, 15: mehrstufige HiCAD-Stueckliste, 16: Papierkorb, 17: Umbenennen/Verschieben, 18: Kopieren, 19: erweiterte Suche, 20: Freigabepakete, 21: Projektteams, 22: Export, 19: erweiterte Suche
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
    public const string NotSupported = "not-supported";
    public const string Forbidden = "forbidden";
    public const string InUse = "in-use";
}

// ------------------------------------------------------------------ Klassen, Ansichten, Mappen (Erweiterung E11)

public enum ClassTarget { Document, Article }

/// <summary>Feld einer Klasse (Eingabe ueber die Maske der Klasse; Wert am Dokument wie die uebrigen PDM-Felder).</summary>
public sealed record ClassFieldInfo(string Key, string Label, FieldType Type = FieldType.Text, string? Options = null, bool Required = false,
    string? InventorTarget = null);

/// <summary>
/// Dokument- bzw. Artikelklasse (z. B. "Blechteil") mit eigenen Feldern. <see cref="AutoRule"/>: Dokumente werden beim
/// Einchecken automatisch eingeordnet, z. B. "SubType=SheetMetal" oder "Kind=Drawing" (leer = nur von Hand).
/// </summary>
public sealed record ClassInfo(Guid Id, string Name, ClassTarget Target, string? Description, string? AutoRule, IReadOnlyList<ClassFieldInfo> Fields);

/// <summary>Klasse anlegen bzw. aendern (Admin). Ohne Id: neu.</summary>
public sealed record ClassSaveRequest(Guid? Id, string Name, ClassTarget Target, string? Description, string? AutoRule, IReadOnlyList<ClassFieldInfo> Fields);

/// <summary>Klasse eines Dokuments setzen (null = keine).</summary>
public sealed record SetClassRequest(Guid? ClassId);

/// <summary>
/// Gespeicherte Ansicht (E11): Suche mit Filtern und sichtbaren Spalten. <see cref="Shared"/>: fuer alle sichtbar (nur Admin),
/// sonst persoenlich. Mit <see cref="ProjectId"/> ist es die "gespeicherte Suche am Projekt".
/// </summary>
public sealed record ViewInfo(
    Guid Id,
    string Name,
    bool Shared,
    string Owner,
    string? Query,
    LifecycleState? State,
    DocumentKind? Kind,
    Guid? ClassId,
    Guid? ProjectId,
    bool LockedOnly,
    IReadOnlyList<string> HiddenColumns,
    SearchCriteria? Advanced = null);

public sealed record ViewSaveRequest(Guid? Id, string Name, bool Shared, string? Query, LifecycleState? State, DocumentKind? Kind, Guid? ClassId,
    Guid? ProjectId, bool LockedOnly, IReadOnlyList<string>? HiddenColumns, SearchCriteria? Advanced = null);

/// <summary>Mappe (E11): freie Sammlung von Dokumenten quer zu den Projekten, z. B. "Wiederholteile".</summary>
public sealed record CollectionInfo(Guid Id, string Name, string? Description, bool Shared, string Owner, int Count);

public sealed record CollectionSaveRequest(Guid? Id, string Name, string? Description, bool Shared = true);

public sealed record CollectionItemsRequest(IReadOnlyList<Guid> DocumentIds);

/// <summary>Suchfilter einer Ansicht bzw. Mappe (Client-Seite).</summary>
public sealed record DocumentFilter(string? Query = null, Guid? ProjectId = null, LifecycleState? State = null, DocumentKind? Kind = null,
    Guid? ClassId = null, Guid? CollectionId = null, bool LockedOnly = false, int Take = 500, SearchCriteria? Advanced = null, string? Folder = null);

// ------------------------------------------------------------------ Rollen und Aufgaben (Erweiterung E12)

/// <summary>
/// Rollen (Konzept §5.5). Konstrukteur: einchecken, auschecken, Felder, zur Pruefung, neuer Index. Pruefer: freigeben,
/// zurueckweisen, ungueltig setzen. Admin: alles, dazu Benutzer und Rollen verwalten.
/// </summary>
[Flags]
public enum PdmRole { None = 0, Designer = 1, Reviewer = 2, Admin = 4 }

/// <summary>Benutzer (Windows-Anmeldung) mit Rollen. Neue Benutzer entstehen bei der ersten Anmeldung.</summary>
public sealed record UserInfo(string Login, string DisplayName, PdmRole Roles, bool Active, DateTime CreatedAtUtc, DateTime? LastSeenUtc)
{
    public bool Has(PdmRole role) => Active && ((Roles & PdmRole.Admin) != 0 || (Roles & role) != 0);
}

/// <summary>Benutzer anlegen oder Rollen aendern (nur Admin).</summary>
public sealed record UserSaveRequest(string Login, string? DisplayName, PdmRole Roles, bool Active = true);

public enum WorkTaskKind { Review, Rework }

public enum WorkTaskStatus { Open, Done, Canceled }

/// <summary>
/// Aufgabe (ToDo): Pruefen (aus "Zur Pruefung") oder Ueberarbeiten (aus "Zurueckweisen"). Zugewiesen an eine Person
/// (<see cref="AssignedTo"/>) oder an alle mit einer Rolle (<see cref="AssignedRole"/>).
/// </summary>
public sealed record WorkTaskInfo(
    Guid Id,
    WorkTaskKind Kind,
    WorkTaskStatus Status,
    string Title,
    string? Comment,
    PdmRole? AssignedRole,
    string? AssignedTo,
    string CreatedBy,
    DateTime CreatedAtUtc,
    string? DoneBy,
    DateTime? DoneAtUtc,
    string? Result,
    IReadOnlyList<DocumentSummary> Documents);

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

/// <summary>
/// Fortlaufende Zeichnungsnummern (0.57.0): projektuebergreifend ZNG-10001, ZNG-10002 ... Die Nummer ist der Dateiname der
/// Zeichnung; daran erkennen Felder und Ablage die Zeichnung. Bestehende Zeichnungen behalten ihren Namen.
/// </summary>
public static class DrawingNumbers
{
    /// <summary>Nummernkreis auf dem Server.</summary>
    public const string Key = "ZNG";

    public const string Prefix = "ZNG-";

    /// <summary>Erste vergebene Nummer.</summary>
    public const long First = 10001;

    /// <summary>Unterordner der Arbeitsbereiche fuer freigegebene PDF und DWG.</summary>
    public const string CentralFolderName = "Zeichnungen";

    public static string Format(long sequenceValue) =>
        Prefix + (First - 1 + sequenceValue).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Nummer aus dem Dateinamen ("ZNG-10001.idw" -> "ZNG-10001"), sonst null.</summary>
    public static string? FromFileName(string? fileName)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(fileName ?? "");
        if (!stem.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var digits = stem.Substring(Prefix.Length);
        return digits.Length >= 5 && digits.All(c => c is >= '0' and <= '9') ? Prefix + digits : null;
    }

    /// <summary>Dateien, die eine Zeichnungsnummer als Namen bekommen: Inventor-Zeichnungen und HiCAD-Szenen.</summary>
    public static bool IsDrawingFile(string? fileName) =>
        System.IO.Path.GetExtension(fileName ?? "").ToLowerInvariant() is ".idw" or ".dwg" or ".sza";

    /// <summary>
    /// Freigegebene PDF und DWG einer nummerierten Zeichnung gehoeren in den zentralen Zeichnungsordner - mit der alten
    /// ZNG-Nummer wie mit der Nummer des Modells (EN-10001.idw, EN-10001_2.idw; 0.62.0).
    /// </summary>
    public static bool IsCentral(string? fileName, DerivativeFormat format) =>
        format is DerivativeFormat.Pdf or DerivativeFormat.Dwg
        && IsDrawingFile(fileName)
        && (FromFileName(fileName) is not null || PartNumbers.FromDrawingFileName(fileName) is not null);
}

/// <summary>
/// Fortlaufende Bauteilnummern (0.60.0): projektuebergreifend EN-10001, EN-10002 … fuer Inventor-Bauteile und
/// Baugruppen. Die Nummer ist zugleich Dateiname und Bauteilnummer (iProperty "Part Number") - wie ZNG bei den
/// Zeichnungen. Sie wird nur einmal vergeben (Nummernkreis auf dem Server) und nie neu benutzt; bestehende Dateien
/// behalten ihren Namen.
/// </summary>
public static class PartNumbers
{
    /// <summary>Nummernkreis auf dem Server.</summary>
    public const string Key = "EN";

    public const string Prefix = "EN-";

    /// <summary>Erste vergebene Nummer.</summary>
    public const long First = 10001;

    public static string Format(long sequenceValue) =>
        Prefix + (First - 1 + sequenceValue).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Nummer aus Dateiname oder Bauteilnummer ("EN-10001.ipt" oder "EN-10001" -> "EN-10001"), sonst null.</summary>
    public static string? FromFileName(string? fileName)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(fileName ?? "");
        if (!stem.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var digits = stem.Substring(Prefix.Length);
        return digits.Length >= 5 && digits.All(c => c is >= '0' and <= '9') ? Prefix + digits : null;
    }

    /// <summary>Dateien, die eine Bauteilnummer als Namen bekommen: Inventor-Bauteile und -Baugruppen.</summary>
    public static bool IsPartFile(string? fileName) =>
        System.IO.Path.GetExtension(fileName ?? "").ToLowerInvariant() is ".ipt" or ".iam";

    /// <summary>
    /// Dateien aus dem EN-Kreis: Bauteile, Baugruppen und Inventor-Zeichnungen (0.62.0). HiCAD-Szenen bleiben aussen vor -
    /// der Plankopf hat kein Feld fuer die Nummer.
    /// </summary>
    public static bool IsNumbered(string? fileName) =>
        System.IO.Path.GetExtension(fileName ?? "").ToLowerInvariant() is ".ipt" or ".iam" or ".idw" or ".dwg";

    /// <summary>
    /// Zeichnungen heissen wie ihr Modell (0.62.0): die Zeichnung zu EN-10001 heisst EN-10001.idw, eine zweite Zeichnung
    /// zum selben Modell EN-10001_2, eine dritte EN-10001_3 …
    /// </summary>
    public static string ForDrawing(string modelNumber, int index) =>
        index <= 1 ? modelNumber : modelNumber + "_" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Zeichnungsnummer aus dem Dateinamen ("EN-10001.idw" -> "EN-10001", "EN-10001_2.idw" -> "EN-10001_2"), sonst null.
    /// </summary>
    public static string? FromDrawingFileName(string? fileName)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(fileName ?? "");
        var cut = stem.IndexOf('_');
        if (FromFileName(cut < 0 ? stem : stem.Substring(0, cut)) is not { } number) return null;
        if (cut < 0) return number;
        var index = stem.Substring(cut + 1);
        return index.Length > 0 && index.All(c => c is >= '0' and <= '9') ? number + "_" + index : null;
    }

    /// <summary>Modell zu einer Zeichnungsnummer ("EN-10001_2" -> "EN-10001"), sonst null.</summary>
    public static string? ModelOf(string? drawingNumber) =>
        FromDrawingFileName(drawingNumber) is { } number ? (number.IndexOf('_') is var i && i < 0 ? number : number.Substring(0, i)) : null;
}

/// <summary>Projekteinstellungen im Attribut-Woerterbuch des Projekts (ohne eigene Datenbankspalte).</summary>
public static class ProjectSettings
{
    /// <summary>"ja" = neue Zeichnungen erhalten eine Nummer ZNG-… als Dateinamen. Neue Projekte: ja, bestehende bleiben wie sie sind.</summary>
    public const string DrawingNumbersKey = "PDM:Zeichnungsnummern";

    public static bool UsesDrawingNumbers(IReadOnlyDictionary<string, string>? attributes) =>
        attributes is not null && attributes.TryGetValue(DrawingNumbersKey, out var v) && string.Equals(v, "ja", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Vorbelegung eines Feldes von Hand aus dem Projekt (Entscheidung 19): Attributschluessel zum Feldschluessel.
    /// So traegt das Projekt „Schallschutzwand“ die laufende Auftragsnummer, ohne dass sie im Projektschluessel steckt.
    /// </summary>
    public static string FieldPresetKey(string fieldKey) => "PDM:" + fieldKey;

    /// <summary>Auftragsnummer des Projekts - Vorbelegung des gleichnamigen Feldes, das in den Schriftkopf geht.</summary>
    public static readonly string OrderNumberKey = FieldPresetKey(FieldKeys.Auftragsnummer);

    /// <summary>
    /// Auftragsnummer des Projekts fuer Schriftkopf, Listen und ERP (0.70.1, Entscheidung 19): sein Attribut, sonst
    /// die Projektnummer. Dieselbe Regel wie beim Feld „Auftragsnummer“ - so steht in Altprojekten weiter die
    /// Projektnummer, waehrend ein benanntes Projekt („Schallschutzwand“) seine laufende Auftragsnummer zeigt.
    /// </summary>
    public static string OrderNumber(IReadOnlyDictionary<string, string>? attributes, string projectNumber) =>
        attributes is not null && attributes.TryGetValue(OrderNumberKey, out var v) && !string.IsNullOrWhiteSpace(v)
            ? v.Trim()
            : projectNumber;

    /// <summary>
    /// Kurzzeichen fuer Dateinamen aus dem Projektkreis (0.70.0, Entscheidung 19): Seit ein Projekt nach der Sache
    /// heissen darf („Schallschutzwand“), waere die naechste Datei ohne EN-Nummer sonst „SCHALLSCHUTZWAND_01.sza“.
    /// Mit Kurzzeichen „SSW“ heisst sie „SSW_01.sza“. Leer = die Projektnummer wie bisher.
    /// </summary>
    public const string ShortKeyKey = "PDM:Kurzzeichen";

    /// <summary>Kurzzeichen des Projekts, sonst null.</summary>
    public static string? ShortKey(IReadOnlyDictionary<string, string>? attributes) =>
        attributes is not null && attributes.TryGetValue(ShortKeyKey, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    /// <summary>PDFs farbig statt schwarz-weiss (HiCAD: Plotstil "Farben wie gezeichnet", Inventor: All_Color_AS_Black = 0).</summary>
    public const string ColorPdf = "PDM:PdfFarbig";

    public static bool IsColorPdf(IReadOnlyDictionary<string, string>? attributes) =>
        attributes is not null && attributes.TryGetValue(ColorPdf, out var v)
        && (string.Equals(v, "ja", StringComparison.OrdinalIgnoreCase) || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase));

    // ---- Konvertierungsoptionen je Projekt (Version 0.46.0, wie im HELiOS-Projektbaum). Fehlt ein Wert, gilt der Standard.

    /// <summary>Formate, die bei Freigabe (und "Ableiten ▾ Standard") entstehen, z. B. "Pdf,Step". Fehlt = alle passenden.</summary>
    public const string ReleaseFormatsKey = "PDM:AbleitungFormate";

    /// <summary>"nein" = freigegebene Ableitungen nicht in den Auftragsordner kopieren (Standard: kopieren).</summary>
    public const string OrderFolderCopyKey = "PDM:AblageAuftragsordner";

    /// <summary>Unterordner im Auftragsordner fuer die Kopien, z. B. "08_Fertigung/{Format}". Fehlt = neben der Quelldatei.</summary>
    public const string OrderSubfolderKey = "PDM:AblageUnterordner";

    /// <summary>"nein" = keine PDM-Fusszeile auf PDFs (das ENTWURF-Wasserzeichen bleibt immer).</summary>
    public const string PdfFooterKey = "PDM:PdfFusszeile";

    private static bool IsNo(IReadOnlyDictionary<string, string>? a, string key) =>
        a is not null && a.TryGetValue(key, out var v) && (string.Equals(v, "nein", StringComparison.OrdinalIgnoreCase) || string.Equals(v, "false", StringComparison.OrdinalIgnoreCase));

    /// <summary>Im Projekt eingeschaltete Formate; null = keine Einschraenkung.</summary>
    public static ISet<DerivativeFormat>? ReleaseFormats(IReadOnlyDictionary<string, string>? attributes)
    {
        if (attributes is null || !attributes.TryGetValue(ReleaseFormatsKey, out var v)) return null;
        var set = new HashSet<DerivativeFormat>();
        foreach (var part in v.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (Enum.TryParse<DerivativeFormat>(part, true, out var f)) set.Add(f);
        }
        return set;
    }

    public static string FormatList(IEnumerable<DerivativeFormat> formats) => string.Join(",", formats.Distinct().OrderBy(f => f));

    public static bool IsOrderFolderCopy(IReadOnlyDictionary<string, string>? attributes) => !IsNo(attributes, OrderFolderCopyKey);

    public static bool IsPdfFooter(IReadOnlyDictionary<string, string>? attributes) => !IsNo(attributes, PdfFooterKey);

    public static string? OrderSubfolder(IReadOnlyDictionary<string, string>? attributes) =>
        attributes is not null && attributes.TryGetValue(OrderSubfolderKey, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    private static string ReplaceFormat(string s, string with) =>
        System.Text.RegularExpressions.Regex.Replace(s, @"\{Format\}", with.Replace("$", "$$"), System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Fehler im Unterordner (absolut, "..", ungueltige Zeichen) oder null, wenn er passt.</summary>
    public static string? CheckSubfolder(string? subfolder)
    {
        if (subfolder is null || string.IsNullOrWhiteSpace(subfolder)) return null;
        var s = subfolder.Trim().Replace('\\', '/');
        if (s.StartsWith("/", StringComparison.Ordinal) || s.IndexOf(':') >= 0)
        {
            return "Der Unterordner muss relativ zum Auftragsordner sein, z. B. 08_Fertigung oder Ableitungen/{Format}.";
        }
        var parts = s.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p.Trim() == "." || p.Trim() == "..")) return "Der Unterordner darf nicht aus dem Auftragsordner hinausführen („..“).";
        var bad = parts.SelectMany(p => ReplaceFormat(p, "")).Where(c => "<>\"|?*{}".IndexOf(c) >= 0 || c < ' ').ToList();
        return bad.Count > 0 ? $"Ungültiges Zeichen im Unterordner: {bad[0]}" : null;
    }

    /// <summary>Unterordner fuer ein Format ("{Format}" -> "PDF"), mit "/" getrennt; null = neben der Quelldatei.</summary>
    public static string? ResolveSubfolder(string? subfolder, DerivativeFormat format) =>
        subfolder is null || string.IsNullOrWhiteSpace(subfolder) ? null
            : string.Join("/", ReplaceFormat(subfolder.Trim().Replace('\\', '/'), format.ToString().ToUpperInvariant())
                .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()));
}

// ------------------------------------------------------------------ ERP-Uebergabe

/// <summary>Ein Eintrag im Ausgangskorb der ERP-Uebergabe.</summary>
/// <param name="Status">Queued, Done oder Failed.</param>
/// <param name="Trigger">Release (aus der Freigabe) oder Manual.</param>
/// <param name="NextAttemptUtc">Fruehester naechster Sendeversuch.</param>
public sealed record ErpOutboxInfo(
    Guid Id,
    Guid ArticleId,
    string ArticleNumber,
    string Status,
    string Trigger,
    int Attempts,
    DateTime CreatedAtUtc,
    DateTime NextAttemptUtc,
    DateTime? SentAtUtc,
    string? LastError);

// ------------------------------------------------------------------ Papierkorb (Loeschen nie freigegebener Dokumente)

/// <summary>Dokumente loeschen, wiederherstellen oder endgueltig entfernen.</summary>
public sealed record TrashRequest(IReadOnlyList<Guid> DocumentIds);

/// <summary>Dokument im Papierkorb.</summary>
public sealed record TrashEntry(
    Guid Id,
    string Number,
    string FolderPath,
    string FileName,
    DocumentKind Kind,
    string? ProjectNumber,
    int Versions,
    DateTime DeletedAtUtc,
    string DeletedBy);

// ------------------------------------------------------------------ Umbenennen / Verschieben (mit Historie)

/// <summary>
/// Dokument umbenennen und/oder in einen anderen Ordner desselben Auftrags verschieben. <see cref="DryRun"/> prueft nur
/// und liefert den Plan (welche Baugruppen/Zeichnungen ihre Referenz nachziehen muessen).
/// </summary>
public sealed record RenameRequest(Guid DocumentId, string FolderPath, string FileName, bool DryRun = false);

/// <summary>Baugruppe/Zeichnung, deren neueste Version das Dokument referenziert - sie bekommt die Referenz nachgezogen.</summary>
public sealed record RenameParent(Guid DocumentId, string Number, string FolderPath, string FileName, CadSystem CadSystem, int Version, string BlobHash);

/// <summary>
/// Plan bzw. Ergebnis: alter und neuer Pfad, die Version vor dem Umbenennen (<see cref="Version"/>, <see cref="BlobHash"/>
/// fuer den Abgleich mit der lokalen Datei) und - wenn ausgefuehrt - die neue Version mit dem neuen Namen.
/// </summary>
public sealed record RenamePlan(
    Guid DocumentId,
    string Number,
    string OldFolderPath,
    string OldFileName,
    string FolderPath,
    string FileName,
    CadSystem CadSystem,
    int Version,
    string BlobHash,
    IReadOnlyList<RenameParent> Parents,
    int? NewVersion);

// ------------------------------------------------------------------ Kopieren mit neuer Nummer

/// <summary>Was zu einem Dokument mitkopiert werden kann: alle referenzierten Dateien (rekursiv) und auf Wunsch die Zeichnungen.</summary>
public sealed record CopyPlanRequest(Guid DocumentId, bool IncludeDrawings = true);

/// <summary>
/// Eine Datei des Kopiersatzes (neueste Version). <see cref="Children"/>: Dokumente, die diese Version referenziert.
/// <see cref="IsDrawing"/>: Zeichnung eines Modells aus dem Satz (nicht selbst referenziert).
/// </summary>
public sealed record CopySource(
    Guid DocumentId,
    string Number,
    string FolderPath,
    string FileName,
    CadSystem CadSystem,
    DocumentKind Kind,
    int Version,
    string BlobHash,
    long Size,
    IReadOnlyList<Guid> Children,
    bool IsRoot,
    bool IsDrawing,
    IReadOnlyDictionary<string, string> Properties);

public sealed record CopyPlan(IReadOnlyList<CopySource> Files);

/// <summary>Welche Pfade ("Ordner/Datei") gibt es im PDM schon (auch im Papierkorb)?</summary>
public sealed record PathsRequest(IReadOnlyList<string> Paths);

public sealed record PathsResponse(IReadOnlyList<string> Existing);

// ------------------------------------------------------------------ Erweiterte Suche

public enum FieldOp { Contains, Equals, StartsWith, Empty, NotEmpty }

/// <summary>Bedingung auf ein PDM-Feld (Schluessel wie in der Feldliste, z. B. "kunde", "werkstoff"); Wert = PDM-Wert, sonst Wert aus der Datei.</summary>
public sealed record FieldCondition(string Key, FieldOp Op, string? Value = null);

/// <summary>
/// Erweiterte Suchkriterien (zusaetzlich zu Suchtext, Status, Art, Klasse). Texte: enthaelt, Gross-/Kleinschreibung egal.
/// <see cref="User"/>: angelegt, zuletzt eingecheckt, freigegeben oder ausgecheckt von. Geaendert = neueste Version.
/// <see cref="ChangedWithinDays"/> ist fuer gespeicherte Ansichten gedacht ("letzte 7 Tage"), sonst Von/Bis.
/// </summary>
public sealed record SearchCriteria(
    string? Revision = null,
    string? Customer = null,
    string? User = null,
    CadSystem? CadSystem = null,
    int? ChangedWithinDays = null,
    DateTime? ChangedFrom = null,
    DateTime? ChangedTo = null,
    IReadOnlyList<FieldCondition>? Conditions = null)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Revision) && string.IsNullOrWhiteSpace(Customer) && string.IsNullOrWhiteSpace(User)
                           && CadSystem is null && ChangedWithinDays is null && ChangedFrom is null && ChangedTo is null && (Conditions is null || Conditions.Count == 0);
}

/// <summary>Feldwerte (Dokumentebene) fuer die Liste bzw. den Export.</summary>
public sealed record FieldValuesRequest(IReadOnlyList<Guid> DocumentIds);

public sealed record DocumentFieldValues(Guid DocumentId, IReadOnlyDictionary<string, string> Values);

// ------------------------------------------------------------------ Freigabepakete

public enum PackageStatus { InReview, Released, Rejected, Withdrawn }

/// <summary>Was ein Paket aus diesen Dokumenten braucht: die Dokumente selbst, fehlende Teile und Zeichnungen, Hindernisse.</summary>
public sealed record PackagePlanRequest(IReadOnlyList<Guid> DocumentIds);

/// <summary>
/// Ein Dokument des Paketvorschlags. <see cref="Requested"/>: vom Anwender gewaehlt; sonst vorgeschlagen mit <see cref="Reason"/>
/// (z. B. "Teil von 25031.iam", "Zeichnung zu Blech.ipt"). <see cref="Problem"/>: so nicht freigebbar (bleibt trotzdem sichtbar).
/// </summary>
public sealed record PackageCandidate(DocumentSummary Document, bool Requested, string? Reason, string? Problem);

/// <summary>Vorschlag; <see cref="Problems"/> muessen vor dem Absenden behoben werden (z. B. neu einchecken, Sperre aufheben).</summary>
public sealed record PackagePlan(IReadOnlyList<PackageCandidate> Candidates, IReadOnlyList<string> Problems);

/// <summary>Paket anlegen und zur Pruefung geben. <see cref="AssignTo"/> wie bei „Zur Prüfung“ (leer = alle Pruefer).</summary>
public sealed record PackageCreateRequest(string Title, IReadOnlyList<Guid> DocumentIds, string? ChangeNote = null, string? AssignTo = null, string? Comment = null);

/// <summary>Freigeben, zurueckweisen oder zurueckziehen - mit Kommentar.</summary>
public sealed record PackageActionRequest(string? Comment = null);

public sealed record PackageInfo(
    Guid Id,
    string Number,
    string Title,
    string? ChangeNote,
    PackageStatus Status,
    string CreatedBy,
    DateTime CreatedAtUtc,
    string? AssignedTo,
    string? ClosedBy,
    DateTime? ClosedAtUtc,
    string? Comment,
    IReadOnlyList<DocumentSummary> Documents);

// ------------------------------------------------------------------ Vollstaendiger Export eines Projekts

/// <summary>Welcher Stand: je Dokument der zuletzt freigegebene (Archiv, Kunde) oder der neueste (Arbeitsstand).</summary>
public enum ExportScope { Released, Latest }

public sealed record ExportPlanRequest(Guid ProjectId, ExportScope Scope = ExportScope.Released, bool IncludeObsolete = false);

/// <summary>
/// Eine Datei des Exports: Dokument, exportierte Version (mit Ordner und Namen dieser Version), Freigabe und die Ableitungen
/// genau dieser Version. <see cref="IsTop"/>: Baugruppe/Szene, die keine andere exportierte Datei verwendet (bekommt eine Stueckliste).
/// </summary>
public sealed record ExportFile(
    DocumentSummary Document,
    int Version,
    string FolderPath,
    string FileName,
    string BlobHash,
    long Size,
    string? Revision,
    DateTime? ReleasedAtUtc,
    string? ReleasedBy,
    DateTime CheckedInAtUtc,
    IReadOnlyList<DerivativeInfo> Derivatives,
    bool IsTop);

/// <summary>Export-Satz; <see cref="Notes"/>: nicht exportierte Dokumente und Staende, die nicht zusammenpassen.</summary>
public sealed record ExportPlan(ProjectInfo Project, ExportScope Scope, IReadOnlyList<ExportFile> Files, IReadOnlyList<string> Notes);
