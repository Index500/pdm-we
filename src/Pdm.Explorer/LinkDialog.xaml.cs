using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Freie Verknuepfung anlegen (E10): Zieldokument suchen, Art waehlen (Datenblatt, Pruefbericht ...), Notiz.</summary>
public partial class LinkDialog : Window
{
    private static readonly RelationType[] ManualTypes =
        [RelationType.Datasheet, RelationType.TestReport, RelationType.Certificate, RelationType.Calculation, RelationType.Other];

    private readonly PdmClient _client;

    public LinkDialog(PdmClient client, string sourceText)
    {
        InitializeComponent();
        _client = client;
        SourceText.Text = "Von: " + sourceText;
        foreach (var t in ManualTypes) TypeBox.Items.Add(new ComboBoxItem { Content = RelationTypes.Text(t), Tag = t });
        TypeBox.SelectedIndex = 0;
        Loaded += (_, _) => QueryBox.Focus();
    }

    public DocumentSummary? Target => ResultGrid.SelectedItem as DocumentSummary;

    public RelationType RelationType => (TypeBox.SelectedItem as ComboBoxItem)?.Tag is RelationType t ? t : RelationType.Other;

    public string? Note => string.IsNullOrWhiteSpace(NoteBox.Text) ? null : NoteBox.Text.Trim();

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ResultGrid.ItemsSource = await _client.SearchAsync(QueryBox.Text.Trim());
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Suche fehlgeschlagen: " + ex.Message, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void QueryBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Search_Click(sender, e);
    }

    private void ResultGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => OkButton.IsEnabled = Target is not null;

    private void ResultGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Target is not null) DialogResult = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = Target is not null;
}
