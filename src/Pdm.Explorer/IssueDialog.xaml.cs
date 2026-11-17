using System.Windows;
using System.Windows.Controls;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>
/// Ausgabe vermerken (E5). "Ausgeben": Datei wird per E-Mail-Entwurf, Speichern oder Druck herausgegeben und dabei vermerkt.
/// "Nachtragen": Ausgabe, die ausserhalb des PDM passiert ist (mit Datum).
/// </summary>
public partial class IssueDialog : Window
{
    private readonly bool _record;

    public IssueDialog(string what, IReadOnlyList<string> recipients, bool recordOnly)
    {
        InitializeComponent();
        _record = recordOnly;
        Heading.Text = recordOnly ? "Ausgabe nachtragen" : "Ausgeben";
        OkButton.Content = recordOnly ? "Vermerken" : "Ausgeben";
        WhatText.Text = what;
        foreach (var r in recipients) RecipientBox.Items.Add(r);
        var channels = recordOnly
            ? new[] { IssueChannel.Email, IssueChannel.Print, IssueChannel.Download, IssueChannel.Manual }
            : new[] { IssueChannel.Email, IssueChannel.Download, IssueChannel.Print };
        foreach (var c in channels) ChannelBox.Items.Add(new ComboBoxItem { Content = Texts.Channel(c), Tag = c });
        ChannelBox.SelectionChanged += (_, _) => ChannelHint.Text = Hint();
        ChannelBox.SelectedIndex = 0;
        DateBox.SelectedDate = DateTime.Today;
        DateLabel.Visibility = DateBox.Visibility = recordOnly ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => RecipientBox.Focus();
    }

    /// <summary>Ausgabe je Blatt (0.53.0): Auswahl "Gesamt-PDF / einzelne Blaetter" einblenden.</summary>
    public void OfferSheets(IReadOnlyList<(int Number, string Label)> sheets)
    {
        if (sheets.Count < 2) return;
        foreach (var (number, label) in sheets) SheetList.Items.Add(new CheckBox { Content = label, Tag = number, Margin = new Thickness(0, 2, 14, 2) });
        SheetsLabel.Visibility = SheetsPanel.Visibility = Visibility.Visible;
    }

    /// <summary>Gewaehlte Blaetter; null = Gesamt-PDF.</summary>
    public IReadOnlyList<int>? SelectedSheets => SingleSheets.IsChecked == true
        ? SheetList.Items.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (int)c.Tag).ToList()
        : null;

    public string Recipient => RecipientBox.Text.Trim();

    public IssueChannel Channel => (ChannelBox.SelectedItem as ComboBoxItem)?.Tag is IssueChannel c ? c : IssueChannel.Manual;

    public string? Note => string.IsNullOrWhiteSpace(NoteBox.Text) ? null : NoteBox.Text.Trim();

    /// <summary>Nachtragen: gewaehltes Datum (12 Uhr Ortszeit, damit es in UTC nicht auf den Vortag rutscht); sonst jetzt.</summary>
    public DateTime? IssuedAtUtc => _record && DateBox.SelectedDate is { } d && d.Date != DateTime.Today ? d.Date.AddHours(12).ToUniversalTime() : null;

    private string Hint() => (_record, Channel) switch
    {
        (true, _) => "Vermerkt nur, dass dieser Stand an den Empfänger ging (z. B. vorab per Telefon oder Ausdruck).",
        (_, IssueChannel.Email) => "Öffnet einen Outlook-Entwurf mit der Datei im Anhang. Gesendet wird erst, wenn du in Outlook auf Senden klickst.",
        (_, IssueChannel.Download) => "Speichert die Datei an einem Ort deiner Wahl.",
        _ => "Schickt die Datei an den Standarddrucker.",
    };

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (Recipient.Length == 0)
        {
            MessageBox.Show(this, "Bitte einen Empfänger wählen oder eintippen.", "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (SelectedSheets is { Count: 0 })
        {
            MessageBox.Show(this, "Bitte mindestens ein Blatt ankreuzen oder „Gesamt-PDF“ wählen.", "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }
}
