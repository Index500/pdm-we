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

    /// <summary>„Ableiten“ oeffnet sein Menue beim Linksklick (Kontextmenue erbt den DataContext nicht von selbst).</summary>
    private void DeriveButton_Click(object sender, RoutedEventArgs e)
    {
        if (DeriveButton.ContextMenu is not { } menu) return;
        menu.DataContext = DataContext;
        menu.PlacementTarget = DeriveButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void RelationGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: RelationRow row } && DataContext is MainViewModel vm) vm.OpenRelation(row);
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
