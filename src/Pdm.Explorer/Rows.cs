using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Pdm.Contracts;

namespace Pdm.Explorer;

public sealed record PropertyRow(string Name, string Value);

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
