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

/// <summary>Farbe je Status (Ampel).</summary>
public sealed class StateBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        LifecycleState.InWork => new SolidColorBrush(Color.FromRgb(0x1E, 0x6F, 0xD9)),
        LifecycleState.InReview => new SolidColorBrush(Color.FromRgb(0xC7, 0x7C, 0x00)),
        LifecycleState.Released => new SolidColorBrush(Color.FromRgb(0x1B, 0x8A, 0x3C)),
        LifecycleState.Obsolete => new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A)),
        _ => Brushes.Black,
    };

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
