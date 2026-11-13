using System.Windows;
using System.Windows.Controls;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>
/// Statuswechsel mit Kommentar (E12): "Zur Pruefung" mit Pruefer-Auswahl (alle Pruefer oder eine Person),
/// "Zurueckweisen" mit Begruendung (Pflicht - sie geht in die Aufgabe "Ueberarbeiten").
/// </summary>
public partial class StateDialog : Window
{
    private readonly bool _commentRequired;

    public StateDialog(LifecycleAction action, string what, IReadOnlyList<UserInfo> reviewers, string me)
    {
        InitializeComponent();
        WhatText.Text = what;
        switch (action)
        {
            case LifecycleAction.Submit:
                Heading.Text = "Zur Prüfung geben";
                OkButton.Content = "Zur Prüfung";
                ReviewerBox.Items.Add(new ComboBoxItem { Content = "alle Prüfer", Tag = null });
                foreach (var r in reviewers.Where(r => !string.Equals(r.Login, me, StringComparison.OrdinalIgnoreCase)))
                {
                    ReviewerBox.Items.Add(new ComboBoxItem { Content = $"{r.DisplayName}  ({r.Login})", Tag = r.Login });
                }
                ReviewerBox.SelectedIndex = 0;
                HintText.Text = "Die Prüfaufgabe erscheint in der ToDo-Liste der gewählten Person bzw. aller Prüfer.";
                break;
            case LifecycleAction.Reject:
                Heading.Text = "Zurückweisen";
                OkButton.Content = "Zurückweisen";
                CommentLabel.Text = "Begründung *";
                _commentRequired = true;
                HideReviewer();
                HintText.Text = "Der Einreicher bekommt eine Aufgabe „Überarbeiten“ mit dieser Begründung.";
                break;
            default:
                Heading.Text = Texts2.Action(action);
                OkButton.Content = Texts2.Action(action);
                HideReviewer();
                break;
        }
        Loaded += (_, _) => CommentBox.Focus();
    }

    private void HideReviewer() => ReviewerLabel.Visibility = ReviewerBox.Visibility = Visibility.Collapsed;

    /// <summary>Gewaehlter Pruefer (null = alle Pruefer).</summary>
    public string? AssignTo => (ReviewerBox.SelectedItem as ComboBoxItem)?.Tag as string;

    public string? Comment => string.IsNullOrWhiteSpace(CommentBox.Text) ? null : CommentBox.Text.Trim();

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_commentRequired && Comment is null)
        {
            MessageBox.Show(this, "Bitte kurz begründen, damit der Konstrukteur weiß, was zu tun ist.", "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }
}

internal static class Texts2
{
    public static string Action(LifecycleAction a) => a switch
    {
        LifecycleAction.Submit => "Zur Prüfung",
        LifecycleAction.Reject => "Zurückweisen",
        LifecycleAction.Release => "Freigeben",
        LifecycleAction.Revise => "Neuer Index",
        _ => "Ungültig",
    };
}
