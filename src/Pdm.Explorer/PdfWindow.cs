using System.Windows;
using System.Windows.Controls;

namespace Pdm.Explorer;

/// <summary>PDF in einem eigenen, frei vergroesserbaren Fenster (z. B. auf dem zweiten Bildschirm).</summary>
public sealed class PdfWindow : Window
{
    public PdfWindow(string path, string title, string? banner)
    {
        Title = title;
        Width = 1100;
        Height = 800;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (Application.Current?.TryFindResource("Bg") is System.Windows.Media.Brush bg) Background = bg;
        var panel = new DockPanel();
        if (banner is not null)
        {
            var text = new TextBlock { Text = banner, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            var border = new Border { Child = text, Padding = new Thickness(12, 7, 12, 7) };
            if (Application.Current?.TryFindResource("AccentSoft") is System.Windows.Media.Brush soft) border.Background = soft;
            DockPanel.SetDock(border, Dock.Top);
            panel.Children.Add(border);
        }
        panel.Children.Add(new PdfView { FilePath = path });
        Content = panel;
    }
}
