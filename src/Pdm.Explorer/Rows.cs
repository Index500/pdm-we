using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Pdm.Contracts;

namespace Pdm.Explorer;

public sealed record PropertyRow(string Name, string Value);

/// <summary>Zeile in den Reitern "Ziele" und "Quellen" (E10): Dokument, Artikel oder Ableitung.</summary>
public sealed record RelationRow(RelationInfo Info)
{
    /// <summary>Bei einer Zeichnung heisst das Gegenueber "Modell" (Ziel), bei einem Modell "Zeichnung" (Quelle).</summary>
    public string TypeText => Info.Type == RelationType.Drawing && Info.Document is { Kind: not DocumentKind.Drawing }
        ? "Modell"
        : RelationTypes.Text(Info.Type);

    public string Number => Info.Document?.Number ?? Info.Article?.Number ?? (Info.Derivative is { } d ? Texts.Format(d.Format) : "");

    public string Name => Info.Document?.FileName ?? Info.Article?.Name ?? Info.Derivative?.FileName ?? "";

    public string Folder => Info.Document?.FolderPath ?? (Info.Article is { } a ? Texts.Kind(a.Kind) : "");

    public LifecycleState? State => Info.Document?.State ?? Info.Article?.State;

    public string Detail => string.Join("  ·  ", new[] { Info.Hint, Info.Note, Info.Manual ? $"verknüpft von {Info.CreatedBy}" : null }
        .Where(s => !string.IsNullOrWhiteSpace(s)));

    /// <summary>Freie Verknuepfungen sind hervorgehoben (koennen geloest werden).</summary>
    public bool Manual => Info.Manual;
}

/// <summary>Zeile im Reiter "Ableitungen": erzeugte Datei mit Stand.</summary>
public sealed record DerivativeRow(DerivativeInfo Info)
{
    public string FormatText => Texts.Format(Info.Format);

    public string Stand => Info.Current
        ? (Info.Released ? "✓ aktuell" : "aktuell (Entwurf)")
        : "veraltet";

    public string Quelle => $"Version {Info.Version}" + (Info.Released ? $", Index {Info.Revision}" : ", nicht freigegeben");
}

/// <summary>Zeile fuer Auftraege (Ableitungen) im Reiter und im Fenster „Aufträge“.</summary>
public sealed record JobRow(JobInfo Info)
{
    public string FormatText => Texts.Format(Info.Format);

    public string StatusText => Info.Status switch
    {
        JobStatus.Queued => "wartet",
        JobStatus.Running => "läuft",
        JobStatus.Done => "✓ fertig",
        JobStatus.Failed => "✗ Fehler",
        _ => "abgebrochen",
    };

    public string TriggerText => Info.Trigger == JobTrigger.Release ? "bei Freigabe" : "manuell";

    public bool IsOpen => Info.Status is JobStatus.Queued or JobStatus.Running;

    public bool IsFailed => Info.Status == JobStatus.Failed;

    /// <summary>Laufzeit (vom Fenster beim Laden gesetzt).</summary>
    public string DurationText { get; init; } = "";
}

/// <summary>Zeile der Artikelliste.</summary>
public sealed record ArticleRow(ArticleSummary Summary)
{
    public Guid Id => Summary.Id;

    public string KindText => Texts.Kind(Summary.Kind);

    public string MainFile => Summary.MainDocument is { } d ? $"{d.Number} {d.FileName}" : "";
}

public static class Texts
{
    public static string Kind(ArticleKind k) => k switch
    {
        ArticleKind.Product => "Produkt",
        ArticleKind.Assembly => "Baugruppe",
        ArticleKind.Part => "Teil",
        ArticleKind.StandardPart => "Normteil",
        ArticleKind.Purchased => "Kaufteil",
        _ => "Sonstiges",
    };

    public static string Format(DerivativeFormat f) => f switch
    {
        DerivativeFormat.Pdf => "PDF",
        DerivativeFormat.Dwg => "DWG",
        DerivativeFormat.Step => "STEP",
        DerivativeFormat.Preview => "Vorschau",
        DerivativeFormat.PdfSheets => "PDF je Blatt",
        DerivativeFormat.Mesh => "3D-Ansicht",
        _ => "DXF-Abwicklung",
    };

    public static string Bom(BomStructure b) => b switch
    {
        BomStructure.Phantom => "Phantom",
        BomStructure.Reference => "Referenz",
        BomStructure.Purchased => "Kaufteil",
        BomStructure.Inseparable => "Untrennbar",
        _ => "",
    };

    public static string Quantity(decimal q) => q.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Hinweise (E13) als Satz, z. B. "Zeichnung zeigt einen alten Modellstand".</summary>
    public static string Hints(DocumentHint h)
    {
        var parts = new List<string>();
        if ((h & DocumentHint.DrawingOutdated) != 0) parts.Add("Zeichnung zeigt einen alten Modellstand – Zeichnung in Inventor aktualisieren und einchecken");
        if ((h & DocumentHint.DerivativeOutdated) != 0) parts.Add("Ableitungen sind veraltet – neu ableiten");
        if ((h & DocumentHint.FieldMismatch) != 0) parts.Add("PDM-Feld weicht von der Datei ab – „Felder übertragen“");
        return string.Join(Environment.NewLine, parts);
    }

    public static string Channel(IssueChannel c) => c switch
    {
        IssueChannel.Download => "Download",
        IssueChannel.Email => "E-Mail",
        IssueChannel.Print => "Druck",
        _ => "manuell",
    };

    /// <summary>"WAGNER\mwagn" -> "mwagn".</summary>
    public static string ShortUser(string? user) => user is null ? "" : user[(user.LastIndexOf('\\') + 1)..];
}

/// <summary>Aufgabe in der ToDo-Liste (E12).</summary>
public sealed record TaskRow(WorkTaskInfo Info)
{
    public string KindText => Info.Kind == WorkTaskKind.Review ? "Prüfen" : "Überarbeiten";

    public string From => $"von {Texts.ShortUser(Info.CreatedBy)} · {DateTime.SpecifyKind(Info.CreatedAtUtc, DateTimeKind.Utc).ToLocalTime():dd.MM. HH:mm}"
                          + (Info.AssignedTo is null ? " · alle Prüfer" : "");

    public bool IsRework => Info.Kind == WorkTaskKind.Rework;
}

/// <summary>Zeile im Umlauf (E5): Ausgabe mit Stand aktuell / ueberholt / erledigt.</summary>
public sealed record IssueRow(IssueInfo Info)
{
    public string Stand => Info.Released ? $"Index {Info.Revision}" : $"Entwurf V{Info.Version}";

    public string What => Info.Format is { } f ? $"{Texts.Format(f)} · {Info.IssuedFile}" : Info.IssuedFile ?? "";

    public string ChannelText => Texts.Channel(Info.Channel);

    public string By => Texts.ShortUser(Info.IssuedBy);

    public string StatusText => Info.Outstanding ? $"überholt (aktuell {Info.CurrentRevision})" : Info.Replaced ? "erledigt" : "aktuell";

    /// <summary>Fuer die Farbe: Ueberholt = Stahl-Orange, erledigt = grau, aktuell = gruen.</summary>
    public LifecycleState StatusColor => Info.Outstanding ? LifecycleState.InReview : Info.Replaced ? LifecycleState.Obsolete : LifecycleState.Released;

    public string Document => $"{Info.DocumentNumber}  {Info.FileName}";
}

/// <summary>Knoten im Reiter "Struktur" (Baum).</summary>
public sealed class StructureRow(StructureNode node)
{
    public StructureNode Node => node;

    public IReadOnlyList<StructureRow> Children { get; } = node.Children.Select(c => new StructureRow(c)).ToList();

    public string Position => node.ItemNumber ?? "";

    public string QuantityText => Texts.Quantity(node.Quantity) + (node.TotalQuantity is null ? "" : $" ({node.TotalQuantity})");

    public string ArticleNumber => node.Article?.Number ?? "";

    public string Name => node.Article?.Name ?? Path.GetFileNameWithoutExtension(node.Document?.FileName ?? "");

    public string Source => node.Document is { } d ? $"{d.Number}  {d.FileName}" : node.Article?.StandardDesignation ?? "Bibliothek";

    public string KindText => node.Article is { } a ? Texts.Kind(a.Kind) : "";

    public string StateText => node.Document is { } d
        ? $"{StateTextConverter.Text(d.State)} {d.Revision}"
        : node.Article is { } a ? StateTextConverter.Text(a.State) : "";

    public string BomText => Texts.Bom(node.BomStructure);

    /// <summary>Nicht stuecklistenrelevant (Referenz, Phantom): grau anzeigen.</summary>
    public bool Muted => !node.BomRelevant;
}

/// <summary>Stueckliste als CSV fuer Excel (Semikolon, UTF-8 mit BOM, deutsche Zahlen).</summary>
public static class BomCsv
{
    public static string Create(BomInfo bom)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Stückliste;{Cell(bom.Assembly.Number)};{Cell(bom.Assembly.FileName)};Version {bom.Version};"
                      + (bom.Mode == BomMode.Structured ? "strukturiert" : "Teileliste"));
        sb.AppendLine("Ebene;Pos.;Menge;Gesamtmenge;Artikel;Teiletyp;Benennung;Sachnummer;Normbezeichnung;Werkstoff;Dokument;Datei;Status;Index;Stücklistenstruktur");
        foreach (var r in bom.Rows)
        {
            sb.AppendLine(string.Join(";",
                Cell((r.Level + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)), Cell(r.Position), Cell(Texts.Quantity(r.Quantity)), Cell(r.TotalQuantity), Cell(r.ArticleNumber),
                Cell(r.Kind is { } k ? Texts.Kind(k) : null), Cell(r.Name), Cell(r.PartNumber), Cell(r.StandardDesignation), Cell(r.Material),
                Cell(r.DocumentNumber), Cell(r.FileName), Cell(r.State is { } s ? StateTextConverter.Text(s) : null), Cell(r.Revision),
                Cell(Texts.Bom(r.BomStructure))));
        }
        return sb.ToString();
    }

    /// <summary>Zelle maskieren: Semikolon, Anfuehrungszeichen, Zeilenumbruch; fuehrendes =,+,-,@ entschaerfen (keine Formeln in Excel).</summary>
    public static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value[0] is '=' or '+' or '@' || (value[0] == '-' && !decimal.TryParse(value, out _))) value = "'" + value;
        return value.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}

/// <summary>Zeile im Reiter "Blätter".</summary>
public sealed record SheetRow(SheetInfo Sheet)
{
    private static readonly string[] Known = ["Format", "Ausrichtung", "Massstab", "Ansichten", "Breite", "Hoehe"];

    public string? Format => Get("Format") ?? (Get("Breite") is { } w && Get("Hoehe") is { } h ? $"{w} × {h} mm" : null);

    public string? Orientation => Get("Ausrichtung");

    public string? Scale => Get("Massstab");

    public string? Views => Get("Ansichten");

    /// <summary>HiCAD-Blattattribute des Plankopfs (SchrFe_ausAttr.dat) mit lesbarem Namen (E7).</summary>
    private static readonly Dictionary<string, string> HiCadNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["_SZNATTRS04"] = "Planinhalt", ["_SZNATTRS02"] = "Bauabschnitt", ["_SZNATTRS05"] = "Projektnr.", ["_SZNATTRS35"] = "Index",
        ["_SZNATTRS34"] = "Datum", ["_SZNATTRS33"] = "Planersteller", ["_SZNATTRS36"] = "Planformat",
    };

    public string Other => Sheet.Attributes is null
        ? ""
        : string.Join(", ", Sheet.Attributes.Where(a => !Known.Contains(a.Key))
            .Select(a => $"{(HiCadNames.TryGetValue(a.Key, out var n) ? n : a.Key)}: {a.Value}"));

    private string? Get(string key) => Sheet.Attributes is not null && Sheet.Attributes.TryGetValue(key, out var v) ? v : null;
}

/// <summary>Zeile der Trefferliste. Der Inhalt (<see cref="Summary"/>) wird nach Aktionen ersetzt, die Zeile bleibt - so bleibt die Auswahl erhalten.</summary>
public sealed partial class DocumentRow(DocumentSummary summary) : ObservableObject
{
    [ObservableProperty] private DocumentSummary _summary = summary;
    [ObservableProperty] private ImageSource? _thumbnail;

    public Guid Id => Summary.Id;

    /// <summary>Hinweis (E13) als Text fuer Tooltip und Detailkopf; leer = kein Hinweis.</summary>
    public string HintText => Texts.Hints(Summary.Hints);
}

/// <summary>Eintrag der Projektliste ("Alle Dokumente" hat kein Projekt).</summary>
public sealed record ProjectItem(ProjectInfo? Project, bool Repeat = false)
{
    public string Title => Repeat ? Pdm.Contracts.RepeatParts.FolderName : Project is null ? "Alle Dokumente" : $"{Project.Number}  {Project.Name}";

    /// <summary>Auswahlfelder (z. B. Ziel-Projekt beim Kopieren) zeigen im geschlossenen Feld diesen Text.</summary>
    public override string ToString() => Title;

    public string Subtitle => Repeat ? "Teile für alle Aufträge · ohne Auftrag geführt" : Project is null ? "" : $"{Project.Customer}{(Project.Customer is null ? "" : " · ")}{Project.DocumentCount} Dok.{(Project.Status == ProjectStatus.Closed ? " · abgeschlossen" : "")}{(Project.Team is { Count: > 0 } t ? " · Team: " + string.Join(", ", t.Select(Texts.ShortUser)) : "")}";
}

/// <summary>Feldzeile im Reiter "PDM-Felder": Vorgabe, Herkunft, Wert in der Datei, Uebereinstimmung.</summary>
/// <summary>Eintrag einer Auswahlliste mit "(alle)" bzw. "(keine)" (E11).</summary>
public sealed record FilterOption(string Text, object? Value)
{
    public override string ToString() => Text;
}

public sealed partial class FieldRow : ObservableObject
{
    private readonly string? _original;

    public FieldRow(DocumentFieldInfo info)
    {
        Info = info;
        _original = info.Value;
        _value = info.Value;
    }

    public DocumentFieldInfo Info { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private string? _value;

    public bool IsDirty => Info.Editable && (Value ?? "") != (_original ?? "");

    public bool IsReadOnly => !Info.Editable;

    /// <summary>Vorgabe der Klasse (E11): Typ, Auswahl, Pflicht.</summary>
    public string Rule => string.Join(" · ", new[]
    {
        Info.ClassName,
        Info.Type switch { FieldType.Number => "Zahl", FieldType.Choice => "Auswahl: " + Info.Options?.Replace(";", ", "), _ => null },
        Info.Required ? "Pflicht" : null,
    }.Where(s => !string.IsNullOrEmpty(s)));

    public string Status => Info.InSync switch
    {
        true => "✓ stimmt",
        false => Info.FileValue is null ? "fehlt in Datei" : "≠ abweichend",
        null => "–",
    };

    public string Targets
    {
        get
        {
            var inv = Info.InventorTarget?.Split('|').Last();
            var hc = Info.HiCadTarget;
            return string.Join(" · ", new[] { inv is null ? null : "Inventor: " + inv, hc is null ? "HiCAD: offen (S1)" : "HiCAD: " + hc }.Where(s => s is not null));
        }
    }
}

internal static class Images
{
    public static ImageSource? FromPng(byte[]? png)
    {
        if (png is null || png.Length == 0) return null;
        var image = new BitmapImage();
        using var ms = new MemoryStream(png);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = ms;
        image.EndInit();
        image.Freeze();
        return image;
    }
}

/// <summary>Eine Zeile im Ausgangskorb der ERP-Uebergabe.</summary>
public sealed record ErpOutboxRow(ErpOutboxInfo Info)
{
    public string StatusText => Info.Status switch
    {
        "Queued" => "wartet",
        "Done" => "✓ übergeben",
        "Failed" => "✗ aufgegeben",
        _ => Info.Status,
    };

    public string TriggerText => Info.Trigger == "Release" ? "Freigabe" : "von Hand";

    /// <summary>Bei erledigten Eintraegen sagt der naechste Versuch nichts mehr.</summary>
    public string NextAttemptText => Info.Status == "Queued"
        ? Info.NextAttemptUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
        : "";
}
