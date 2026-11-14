using System.Windows;
using System.Windows.Controls;

namespace Pdm.Explorer;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => SearchBox.Focus();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.HiddenColumns)) ApplyHiddenColumns(vm.HiddenColumns); };
            }
        };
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

    /// <summary>"Zur Mappe": Menue mit allen Mappen und "Neue Mappe ..." (E11).</summary>
    private void CollectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var menu = new ContextMenu { PlacementTarget = CollectionButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var c in vm.Collections)
        {
            var item = new MenuItem { Header = $"{c.Name}  ({c.Count})" };
            item.Click += (_, _) => _ = vm.AddToCollectionAsync(c);
            menu.Items.Add(item);
        }
        if (vm.Collections.Count > 0) menu.Items.Add(new Separator());
        var create = new MenuItem { Header = "Neue Mappe …" };
        create.Click += (_, _) => vm.NewCollectionCommand.Execute(null);
        menu.Items.Add(create);
        menu.IsOpen = true;
    }

    /// <summary>"Spalten": ein- und ausblenden; die Auswahl gehoert zur Ansicht (E11).</summary>
    private void ColumnsButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var menu = new ContextMenu { PlacementTarget = ColumnsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var column in DocumentsGrid.Columns.Where(c => c.Header is string { Length: > 0 }))
        {
            var header = (string)column.Header;
            var item = new MenuItem { Header = (vm.HiddenColumns.Contains(header) ? "   " : "✓ ") + header };
            item.Click += (_, _) => vm.ToggleColumn(header);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ApplyHiddenColumns(IReadOnlyList<string> hidden)
    {
        foreach (var column in DocumentsGrid.Columns)
        {
            column.Visibility = column.Header is string h && hidden.Contains(h) ? Visibility.Collapsed : Visibility.Visible;
        }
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
