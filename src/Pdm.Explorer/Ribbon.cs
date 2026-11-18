using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Pdm.Explorer;

/// <summary>
/// Befehl im Menueband: Symbol (<see cref="Glyph"/>) und Beschriftung (<see cref="Label"/>). Die Darstellung
/// (gross, klein, hervorgehoben) kommt aus den Stilen "Ribbon..." in Theme.xaml.
/// </summary>
public sealed class RibbonButton : Button
{
    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(RibbonButton));

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(RibbonButton));

    public static readonly DependencyProperty HasDropDownProperty =
        DependencyProperty.Register(nameof(HasDropDown), typeof(bool), typeof(RibbonButton));

    public static readonly DependencyProperty GlyphBrushProperty =
        DependencyProperty.Register(nameof(GlyphBrush), typeof(Brush), typeof(RibbonButton));

    public static readonly DependencyProperty HoverBackgroundProperty =
        DependencyProperty.Register(nameof(HoverBackground), typeof(Brush), typeof(RibbonButton));

    public static readonly DependencyProperty IsCompactProperty =
        RibbonGroup.IsCompactProperty.AddOwner(typeof(RibbonButton));

    public string? Glyph { get => (string?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    /// <summary>Zeigt den kleinen Pfeil: der Befehl oeffnet ein Menue.</summary>
    public bool HasDropDown { get => (bool)GetValue(HasDropDownProperty); set => SetValue(HasDropDownProperty, value); }

    public Brush? GlyphBrush { get => (Brush?)GetValue(GlyphBrushProperty); set => SetValue(GlyphBrushProperty, value); }
    public Brush? HoverBackground { get => (Brush?)GetValue(HoverBackgroundProperty); set => SetValue(HoverBackgroundProperty, value); }

    /// <summary>Platzsparend: kleine Befehle zeigen nur das Symbol, der Name steht im Hinweis.</summary>
    public bool IsCompact => (bool)GetValue(IsCompactProperty);

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        AutomationProperties.SetName(this, Label ?? "");

        // Der Hinweis nennt immer den Befehl: nur so bleibt er auch als reines Symbol erkennbar.
        var tip = new StackPanel();
        tip.Children.Add(new TextBlock { Text = Label, FontWeight = FontWeights.SemiBold });
        if (ToolTip is string description)
            tip.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        ToolTip = tip;
        ToolTipService.SetShowOnDisabled(this, true);
    }
}

/// <summary>Beschriftete Gruppe im Menueband (Header = Name unter den Befehlen).</summary>
public sealed class RibbonGroup : HeaderedContentControl
{
    public static readonly DependencyProperty IsCompactProperty =
        DependencyProperty.RegisterAttached("IsCompact", typeof(bool), typeof(RibbonGroup),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public bool IsCompact { get => (bool)GetValue(IsCompactProperty); set => SetValue(IsCompactProperty, value); }
}

/// <summary>
/// Ordnet die Gruppen des Menuebands an. Reicht die Breite nicht, werden die Gruppen von rechts nach links
/// platzsparend dargestellt; reicht auch das nicht, brechen sie in die naechste Zeile um. So bleibt jeder
/// Befehl bei jeder Fensterbreite sichtbar und erreichbar.
/// </summary>
public sealed class RibbonPanel : Panel
{
    private double[]? _fullWidths;
    private double[]? _compactWidths;

    protected override Size MeasureOverride(Size availableSize)
    {
        var groups = InternalChildren.OfType<RibbonGroup>().ToArray();
        MeasureWidthsOnce(groups);

        var compactFrom = FirstCompactIndex(_fullWidths!, _compactWidths!, availableSize.Width);
        for (var i = 0; i < groups.Length; i++)
        {
            groups[i].IsCompact = i >= compactFrom;
            groups[i].Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }

        double width = 0, height = 0;
        foreach (var row in Rows(groups, availableSize.Width))
        {
            width = Math.Max(width, row.Sum(g => g.DesiredSize.Width));
            height += row.Max(g => g.DesiredSize.Height);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        foreach (var row in Rows(InternalChildren.OfType<RibbonGroup>().ToArray(), finalSize.Width))
        {
            var rowHeight = row.Max(g => g.DesiredSize.Height);
            double x = 0;
            foreach (var group in row)
            {
                group.Arrange(new Rect(x, y, group.DesiredSize.Width, rowHeight));
                x += group.DesiredSize.Width;
            }
            y += rowHeight;
        }
        return finalSize;
    }

    /// <summary>Breiten beider Darstellungen; die Befehle stehen fest, einmal messen reicht.</summary>
    private void MeasureWidthsOnce(RibbonGroup[] groups)
    {
        if (_fullWidths?.Length == groups.Length) return;
        var unlimited = new Size(double.PositiveInfinity, double.PositiveInfinity);
        _fullWidths = new double[groups.Length];
        _compactWidths = new double[groups.Length];
        for (var i = 0; i < groups.Length; i++)
        {
            groups[i].IsCompact = false;
            groups[i].Measure(unlimited);
            _fullWidths[i] = groups[i].DesiredSize.Width;
            groups[i].IsCompact = true;
            groups[i].Measure(unlimited);
            _compactWidths[i] = groups[i].DesiredSize.Width;
        }
    }

    /// <summary>Ab welcher Gruppe platzsparend dargestellt wird (Anzahl der Gruppen = keine).</summary>
    private static int FirstCompactIndex(double[] full, double[] compact, double available)
    {
        var total = full.Sum();
        var index = full.Length;
        while (index > 0 && total > available)
        {
            index--;
            total += compact[index] - full[index];
        }
        return index;
    }

    private static List<List<RibbonGroup>> Rows(RibbonGroup[] groups, double available)
    {
        var rows = new List<List<RibbonGroup>>();
        double used = 0;
        foreach (var group in groups)
        {
            if (rows.Count == 0 || used + group.DesiredSize.Width > available)
            {
                rows.Add([]);
                used = 0;
            }
            rows[^1].Add(group);
            used += group.DesiredSize.Width;
        }
        return rows;
    }
}
