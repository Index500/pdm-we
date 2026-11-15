using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Zeile im Paketdialog.</summary>
public sealed partial class PackageRow(PackageCandidate candidate) : ObservableObject
{
    public PackageCandidate Candidate { get; } = candidate;

    /// <summary>Schon Freigegebenes kommt nie ins Paket; alles andere entscheidet der Anwender.</summary>
    public bool CanInclude => Candidate.Document.State != LifecycleState.Released;

    public string Why => Candidate.Requested ? "gewählt" : Candidate.Reason ?? "";

    [ObservableProperty] private bool _include = candidate.Document.State != LifecycleState.Released;
}

/// <summary>Freigabepaket: Titel, Aenderungstext, Pruefer, Dokumente (gewaehlt + vorgeschlagen), Hindernisse.</summary>
public partial class PackageDialog : Window
{
    private readonly List<PackageRow> _rows;
    private readonly PackagePlan _plan;

    public PackageDialog(PackagePlan plan, IReadOnlyList<UserInfo> reviewers, string me)
    {
        InitializeComponent();
        _plan = plan;
        _rows = plan.Candidates.Select(c => new PackageRow(c)).ToList();
        Grid.ItemsSource = _rows;
        var first = plan.Candidates.FirstOrDefault(c => c.Requested && c.Document.Kind == DocumentKind.Assembly) ?? plan.Candidates.First();
        TitleBox.Text = Path.GetFileNameWithoutExtension(first.Document.FileName) + (first.Document.ProjectNumber is { } p && !first.Document.FileName.StartsWith(p) ? $" ({p})" : "");
        var choices = new List<Choice<string?>> { new("alle Prüfer", null) };
        choices.AddRange(reviewers.Where(r => !string.Equals(r.Login, me, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.DisplayName).Select(r => new Choice<string?>($"{r.DisplayName} ({Texts.ShortUser(r.Login)})", r.Login)));
        ReviewerBox.ItemsSource = choices;
        ReviewerBox.SelectedIndex = 0;
        if (plan.Problems.Count > 0)
        {
            ProblemsText.Text = "Vor dem Absenden beheben:\n• " + string.Join("\n• ", plan.Problems.Take(8)) + (plan.Problems.Count > 8 ? $"\n… und {plan.Problems.Count - 8} weitere" : "");
            OkButton.IsEnabled = false;
        }
        Loaded += (_, _) => { TitleBox.Focus(); TitleBox.SelectAll(); };
    }

    public string PackageTitle => TitleBox.Text.Trim();

    public string? ChangeNote => string.IsNullOrWhiteSpace(ChangeNoteBox.Text) ? null : ChangeNoteBox.Text.Trim();

    public string? Comment => string.IsNullOrWhiteSpace(CommentBox.Text) ? null : CommentBox.Text.Trim();

    public string? AssignTo => (ReviewerBox.SelectedItem as Choice<string?>)?.Value;

    public IReadOnlyList<DocumentSummary> Documents => _rows.Where(r => r.Include && r.CanInclude).Select(r => r.Candidate.Document).ToList();

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (PackageTitle.Length == 0) { TitleBox.Focus(); return; }
        if (Documents.Count == 0) { MessageBox.Show("Das Paket ist leer.", "PDM W+E"); return; }
        var left = _rows.Where(r => !r.Include && r.CanInclude && !r.Candidate.Requested).ToList();
        if (left.Count > 0 && MessageBox.Show(
                $"{left.Count} vorgeschlagene Dokument(e) sind abgewählt – ohne sie lehnt der Server das Paket ab (die Freigabe verlangt sie):\n\n"
                + string.Join("\n", left.Take(10).Select(r => $"{r.Candidate.Document.Number} {r.Candidate.Document.FileName} ({r.Candidate.Reason})"))
                + "\n\nTrotzdem absenden?", "PDM W+E – Freigabepaket", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }
        DialogResult = true;
    }
}
