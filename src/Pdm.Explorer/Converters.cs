using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Status auf Deutsch.</summary>
public sealed class StateTextConverter : IValueConverter
{
    public static string Text(LifecycleState state) => state switch
    {
        LifecycleState.InWork => "In Arbeit",
        LifecycleState.InReview => "In Prüfung",
        LifecycleState.Released => "Freigegeben",
        LifecycleState.Obsolete => "Ungültig",
        _ => state.ToString(),
    };

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is LifecycleState s ? Text(s) : value?.ToString() ?? "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Protokoll-Aktionen auf Deutsch (der Server speichert technische Namen).</summary>
public sealed class AuditActionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => (value as string) switch
    {
        "CheckIn" => "Eingecheckt",
        "Lock" => "Ausgecheckt",
        "Unlock" => "Sperre aufgehoben",
        "Submit" => "Zur Prüfung",
        "Reject" => "Zurückgewiesen",
        "Release" => "Freigegeben",
        "Revise" => "Neuer Index",
        "Obsolete" => "Ungültig",
        "DeriveRequested" => "Ableitung angefordert",
        "Derived" => "Ableitung erzeugt",
        "ArticleCreated" => "Artikel angelegt",
        "ArticleChanged" => "Artikel geändert",
        "FieldsSet" => "Felder geändert",
        var other => other ?? "",
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Teiletyp deutsch (Auswahlliste im Reiter „Artikel“).</summary>
public sealed class ArticleKindConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Pdm.Contracts.ArticleKind k ? Texts.Kind(k) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Schriftfarbe je Status (Farben wie im Theme: Tiefblau, Stahl-Orange, Gruen, Grau).</summary>
public sealed class StateBrushConverter : IValueConverter
{
    private static readonly Brush InWork = Freeze(0x0F, 0x4C, 0x81), InReview = Freeze(0xB4, 0x53, 0x09),
        Released = Freeze(0x2D, 0x6A, 0x4F), Obsolete = Freeze(0x8A, 0x84, 0x7B);

    internal static Brush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        LifecycleState.InWork => InWork,
        LifecycleState.InReview => InReview,
        LifecycleState.Released => Released,
        LifecycleState.Obsolete => Obsolete,
        _ => Brushes.Transparent,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Heller Hintergrund des Status-Etiketts.</summary>
public sealed class StateSoftBrushConverter : IValueConverter
{
    private static readonly Brush InWork = StateBrushConverter.Freeze(0xE8, 0xF0, 0xF8), InReview = StateBrushConverter.Freeze(0xFD, 0xEE, 0xDC),
        Released = StateBrushConverter.Freeze(0xDE, 0xF0, 0xE4), Obsolete = StateBrushConverter.Freeze(0xF2, 0xEF, 0xE8);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        LifecycleState.InWork => InWork,
        LifecycleState.InReview => InReview,
        LifecycleState.Released => Released,
        LifecycleState.Obsolete => Obsolete,
        _ => Brushes.Transparent,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Dokumentart auf Deutsch.</summary>
public sealed class DocumentKindConverter : IValueConverter
{
    public static string Text(DocumentKind kind) => kind switch
    {
        DocumentKind.Part => "Bauteil",
        DocumentKind.Assembly => "Baugruppe",
        DocumentKind.Drawing => "Zeichnung",
        DocumentKind.Scene => "HiCAD-Szene",
        DocumentKind.Derived => "Ableitung",
        _ => "Sonstiges",
    };

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DocumentKind k ? Text(k) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>null -> ausgeblendet, sonst sichtbar; Parameter "invert" kehrt das um.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var visible = value is not null && (value is not string s || s.Length > 0);
        if (parameter as string == "invert") visible = !visible;
        return visible ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>UTC-Zeitstempel in Ortszeit.</summary>
public sealed class LocalTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DateTime utc ? DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy HH:mm", culture) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Bytes lesbar.</summary>
public sealed class SizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is long b
        ? b >= 1 << 20 ? $"{b / 1048576.0:N1} MB" : $"{b / 1024.0:N0} KB"
        : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Ebene einer Stuecklistenzeile (E7g) als Einrueckung links.</summary>
public sealed class LevelIndentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new System.Windows.Thickness(value is int level ? level * 14 : 0, 0, 0, 0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
