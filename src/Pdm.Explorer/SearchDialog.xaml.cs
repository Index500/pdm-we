using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Auswahl mit Beschriftung. ToString = Beschriftung: Die Vorlage der Auswahlfelder zeigt im geschlossenen Feld den Text des Objekts.</summary>
public sealed record Choice<T>(string Label, T Value)
{
    public override string ToString() => Label;
}

/// <summary>Zeile „Feld – Vergleich – Wert“ im Dialog.</summary>
public sealed partial class ConditionRow : ObservableObject
{
    public static readonly IReadOnlyList<Choice<FieldOp>> AllOps =
    [
        new("enthält", FieldOp.Contains), new("ist genau", FieldOp.Equals), new("beginnt mit", FieldOp.StartsWith),
        new("ist leer", FieldOp.Empty), new("ist nicht leer", FieldOp.NotEmpty),
    ];

    public ConditionRow(IReadOnlyList<Choice<string>> fields, FieldCondition? c = null)
    {
        Fields = fields;
        _field = fields.FirstOrDefault(f => f.Value == c?.Key) ?? fields.FirstOrDefault();
        _op = AllOps.First(o => o.Value == (c?.Op ?? FieldOp.Contains));
        _value = c?.Value ?? "";
    }

    public IReadOnlyList<Choice<string>> Fields { get; }

    public IReadOnlyList<Choice<FieldOp>> Ops => AllOps;

    [ObservableProperty] private Choice<string>? _field;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NeedsValue))] private Choice<FieldOp> _op;
    [ObservableProperty] private string _value;

    public bool NeedsValue => Op.Value is not (FieldOp.Empty or FieldOp.NotEmpty);

    public FieldCondition? ToCondition() =>
        Field is null || (NeedsValue && string.IsNullOrWhiteSpace(Value)) ? null : new FieldCondition(Field.Value, Op.Value, NeedsValue ? Value.Trim() : null);
}

/// <summary>Erweiterte Suche: Kunde, Index, Bearbeiter, CAD-System, Aenderungszeitraum und Feldbedingungen.</summary>
public partial class SearchDialog : Window
{
    private static readonly IReadOnlyList<Choice<CadSystem?>> CadChoices =
        [new("alle", null), new("Inventor", CadSystem.Inventor), new("HiCAD", CadSystem.HiCad), new("ohne CAD", CadSystem.None)];

    private const int Range = -1;

    private static readonly IReadOnlyList<Choice<int?>> ChangedChoices =
        [new("beliebig", null), new("heute", 1), new("letzte 7 Tage", 7), new("letzte 30 Tage", 30), new("letzte 90 Tage", 90), new("Zeitraum …", Range)];

    private readonly IReadOnlyList<Choice<string>> _fields;
    private readonly ObservableCollection<ConditionRow> _conditions = new();

    public SearchDialog(IReadOnlyList<FieldDefinitionInfo> fields, IEnumerable<ClassInfo> classes, SearchCriteria? current)
    {
        InitializeComponent();
        var classNames = classes.ToDictionary(c => c.Id, c => c.Name);
        _fields = fields.Where(f => f.Level != FieldLevel.Sheet)
            .OrderBy(f => f.ClassId is null ? 0 : 1).ThenBy(f => f.SortOrder)
            .Select(f => new Choice<string>(f.ClassId is { } id && classNames.TryGetValue(id, out var n) ? $"{f.Label} ({n})" : f.Label, f.Key)).ToList();
        CadBox.ItemsSource = CadChoices;
        ChangedBox.ItemsSource = ChangedChoices;
        ConditionsList.ItemsSource = _conditions;
        Show(current);
    }

    public SearchCriteria? Result { get; private set; }

    private void Show(SearchCriteria? c)
    {
        CustomerBox.Text = c?.Customer ?? "";
        RevisionBox.Text = c?.Revision ?? "";
        UserBox.Text = c?.User ?? "";
        CadBox.SelectedItem = CadChoices.First(x => x.Value == c?.CadSystem);
        var range = c?.ChangedFrom is not null || c?.ChangedTo is not null;
        ChangedBox.SelectedItem = range ? ChangedChoices[^1] : ChangedChoices.FirstOrDefault(x => x.Value == c?.ChangedWithinDays) ?? ChangedChoices[0];
        FromBox.SelectedDate = c?.ChangedFrom?.ToLocalTime().Date;
        ToBox.SelectedDate = c?.ChangedTo?.ToLocalTime().Date.AddDays(-1);
        _conditions.Clear();
        foreach (var x in c?.Conditions ?? []) _conditions.Add(new ConditionRow(_fields, x));
    }

    private void OnChangedMode(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        RangePanel.Visibility = (ChangedBox.SelectedItem as Choice<int?>)?.Value == Range ? Visibility.Visible : Visibility.Collapsed;

    private void OnAddCondition(object sender, RoutedEventArgs e) => _conditions.Add(new ConditionRow(_fields));

    private void OnRemoveCondition(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ConditionRow row) _conditions.Remove(row);
    }

    private void OnReset(object sender, RoutedEventArgs e) => Show(null);

    private static string? Text(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var mode = (ChangedBox.SelectedItem as Choice<int?>)?.Value;
        DateTime? from = null, to = null;
        if (mode == Range)
        {
            // Tage in Ortszeit, an den Server als UTC; "bis" schliesst den ganzen Tag ein
            from = FromBox.SelectedDate?.Date.ToUniversalTime();
            to = ToBox.SelectedDate?.Date.AddDays(1).ToUniversalTime();
        }
        var criteria = new SearchCriteria(Text(RevisionBox.Text), Text(CustomerBox.Text), Text(UserBox.Text), (CadBox.SelectedItem as Choice<CadSystem?>)?.Value,
            mode is > 0 ? mode : null, from, to, _conditions.Select(c => c.ToCondition()).OfType<FieldCondition>().ToList());
        Result = criteria.IsEmpty ? null : criteria;
        DialogResult = true;
    }

    /// <summary>Kurztext fuer die Anzeige ueber der Liste.</summary>
    public static string Describe(SearchCriteria? c, IReadOnlyList<FieldDefinitionInfo> fields)
    {
        if (c is null || c.IsEmpty) return "";
        var parts = new List<string>();
        if (c.Customer is { } cu) parts.Add($"Kunde „{cu}“");
        if (c.Revision is { } r) parts.Add($"Index {r}");
        if (c.User is { } u) parts.Add($"Bearbeiter „{u}“");
        if (c.CadSystem is { } cad) parts.Add(CadChoices.First(x => x.Value == cad).Label);
        if (c.ChangedWithinDays is { } d) parts.Add(d == 1 ? "heute geändert" : $"geändert in den letzten {d} Tagen");
        if (c.ChangedFrom is { } f) parts.Add($"geändert ab {f.ToLocalTime():dd.MM.yyyy}");
        if (c.ChangedTo is { } t) parts.Add($"geändert bis {t.ToLocalTime().AddDays(-1):dd.MM.yyyy}");
        foreach (var x in c.Conditions ?? [])
        {
            var label = fields.FirstOrDefault(f => f.Key == x.Key)?.Label ?? x.Key;
            var op = ConditionRow.AllOps.First(o => o.Value == x.Op).Label;
            parts.Add(x.Value is null ? $"{label} {op}" : $"{label} {op} „{x.Value}“");
        }
        return string.Join(" · ", parts);
    }
}
