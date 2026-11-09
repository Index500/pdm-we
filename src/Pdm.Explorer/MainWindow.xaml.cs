using System.Windows;
using System.Windows.Controls;
using Pdm.Contracts;

namespace Pdm.Explorer;

public partial class MainWindow : Window
{
    private bool _restoring;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => SearchBox.Focus();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old) old.SelectionRestoreRequested -= RestoreSelection;
            if (e.NewValue is MainViewModel vm) vm.SelectionRestoreRequested += RestoreSelection;
        };
    }

    private void RestoreSelection(IReadOnlyList<DocumentSummary> items)
    {
        _restoring = true;
        try
        {
            DocumentsGrid.SelectedItems.Clear();
            foreach (var item in items) DocumentsGrid.SelectedItems.Add(item);
        }
        finally
        {
            _restoring = false;
        }
        if (DataContext is MainViewModel vm) vm.SetSelection(items);
    }

    /// <summary>DataGrid.SelectedItems laesst sich nicht binden - Mehrfachauswahl hier an das ViewModel weitergeben.</summary>
    private void DocumentsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_restoring && DataContext is MainViewModel vm)
        {
            vm.SetSelection(DocumentsGrid.SelectedItems.OfType<DocumentSummary>().ToList());
        }
    }
}
