using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Pdm.Contracts;

namespace Pdm.Explorer;

public sealed record PropertyRow(string Name, string Value);

/// <summary>Zeile im Reiter "Zeichnungen": bei Modellen die Zeichnungen, bei Zeichnungen die gezeigten Modelle.</summary>
public sealed record DrawingRow(DrawingRelation Relation)
{
    public string Hint => (Relation.UpToDate
        ? "✓ aktuell"
        : $"⚠ zeigt Modellversion {Relation.ModelVersion}, aktuell {Relation.ModelLatestVersion}")
        + (Relation.Primary ? "" : "  · über Baugruppe enthalten");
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
        _ => "DXF-Abwicklung",
    };
}

/// <summary>Zeile im Reiter "Blätter".</summary>
public sealed record SheetRow(SheetInfo Sheet)
{
    private static readonly string[] Known = ["Format", "Ausrichtung", "Massstab", "Ansichten", "Breite", "Hoehe"];

    public string? Format => Get("Format") ?? (Get("Breite") is { } w && Get("Hoehe") is { } h ? $"{w} × {h} mm" : null);

    public string? Orientation => Get("Ausrichtung");

    public string? Scale => Get("Massstab");

    public string? Views => Get("Ansichten");

    public string Other => Sheet.Attributes is null
        ? ""
        : string.Join(", ", Sheet.Attributes.Where(a => !Known.Contains(a.Key)).Select(a => $"{a.Key}={a.Value}"));

    private string? Get(string key) => Sheet.Attributes is not null && Sheet.Attributes.TryGetValue(key, out var v) ? v : null;
}

/// <summary>Zeile der Trefferliste. Der Inhalt (<see cref="Summary"/>) wird nach Aktionen ersetzt, die Zeile bleibt - so bleibt die Auswahl erhalten.</summary>
public sealed partial class DocumentRow(DocumentSummary summary) : ObservableObject
{
    [ObservableProperty] private DocumentSummary _summary = summary;
    [ObservableProperty] private ImageSource? _thumbnail;

    public Guid Id => Summary.Id;
}

/// <summary>Eintrag der Projektliste ("Alle Dokumente" hat kein Projekt).</summary>
public sealed record ProjectItem(ProjectInfo? Project)
{
    public string Title => Project is null ? "Alle Dokumente" : $"{Project.Number}  {Project.Name}";

    public string Subtitle => Project is null ? "" : $"{Project.Customer}{(Project.Customer is null ? "" : " · ")}{Project.DocumentCount} Dok.{(Project.Status == ProjectStatus.Closed ? " · abgeschlossen" : "")}";
}

/// <summary>Feldzeile im Reiter "PDM-Felder": Vorgabe, Herkunft, Wert in der Datei, Uebereinstimmung.</summary>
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
