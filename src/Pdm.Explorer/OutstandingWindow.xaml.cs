using System.Windows;
using System.Windows.Controls;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>"Ueberholte Ausgaben" (E5): wer noch einen alten Stand hat und informiert werden muss.</summary>
public partial class OutstandingWindow : Window
{
    private readonly Action<Guid> _show;

    public OutstandingWindow(IReadOnlyList<IssueInfo> issues, string? projectNumber, Action<Guid> show)
    {
        InitializeComponent();
        _show = show;
        Heading.Text = $"Überholte Ausgaben{(projectNumber is null ? "" : " · Projekt " + projectNumber)} ({issues.Count})";
        Grid.ItemsSource = issues.Select(i => new IssueRow(i)).ToList();
    }

    private void Grid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is IssueRow row) _show(row.Info.DocumentId);
    }
}
