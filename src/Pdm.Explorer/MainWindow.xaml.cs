using System.Windows;
using System.Windows.Controls;

namespace Pdm.Explorer;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => SearchBox.Focus();
    }

    /// <summary>DataGrid.SelectedItems laesst sich nicht binden - Mehrfachauswahl hier an das ViewModel weitergeben.</summary>
    private void DocumentsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.SetSelection(DocumentsGrid.SelectedItems.OfType<DocumentRow>().ToList());
        }
    }
}
