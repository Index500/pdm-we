using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Pdm.Explorer;

/// <summary>
/// Zeigt eine lokale PDF-Datei mit dem PDF-Betrachter von Edge (WebView2, auf Windows 11 vorhanden).
/// Die Browser-Daten liegen unter %LOCALAPPDATA%\PdmWE\WebView2, weil der Programmordner schreibgeschuetzt ist.
/// Andere Seiten als die Datei selbst werden nicht geladen.
/// </summary>
public sealed class PdfView : ContentControl
{
    public static readonly DependencyProperty FilePathProperty = DependencyProperty.Register(
        nameof(FilePath), typeof(string), typeof(PdfView), new PropertyMetadata(null, (d, _) => ((PdfView)d).Show()));

    private static Task<CoreWebView2Environment>? _environment;

    /// <summary>Gemeinsame Browser-Umgebung fuer PDF- und 3D-Ansicht (Daten unter %LOCALAPPDATA%\PdmWE\WebView2).</summary>
    internal static Task<CoreWebView2Environment> Environment() => _environment ??= CoreWebView2Environment.CreateAsync(null,
        Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "PdmWE", "WebView2"));

    private readonly WebView2 _web = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _error = new()
    {
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16), MaxWidth = 460,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private Task? _init;
    private string? _shown;

    public PdfView()
    {
        if (Application.Current?.TryFindResource("SubtleFg") is System.Windows.Media.Brush brush) _error.Foreground = brush;
        Content = new Grid { Children = { _web, _error } };
        // Ein Reiter nimmt seinen Inhalt beim Wechsel aus der Anzeige; beim Zurueckkommen die Datei wieder zeigen
        Loaded += (_, _) => { _shown = null; Show(); };
    }

    public string? FilePath
    {
        get => (string?)GetValue(FilePathProperty);
        set => SetValue(FilePathProperty, value);
    }

    private async void Show()
    {
        var path = FilePath;
        if (!IsLoaded) return;
        if (string.IsNullOrEmpty(path))
        {
            _web.Visibility = Visibility.Collapsed;
            _shown = null;
            return;
        }
        if (_shown == path && _web.Visibility == Visibility.Visible) return;
        try
        {
            await (_init ??= InitAsync());
            if (FilePath != path || !IsLoaded) return;
            _error.Visibility = Visibility.Collapsed;
            _web.Visibility = Visibility.Visible;
            _shown = path;
            _web.CoreWebView2.Navigate(new Uri(path).AbsoluteUri);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowError("Für die PDF-Ansicht fehlt die „Microsoft Edge WebView2“-Laufzeit. „In eigenem Fenster“ bzw. „Öffnen“ bei den Ableitungen zeigt das PDF im Standardprogramm.");
        }
        catch (Exception ex)
        {
            _init = null;
            ShowError("PDF-Ansicht nicht möglich: " + ex.Message);
        }
    }

    private void ShowError(string text)
    {
        _web.Visibility = Visibility.Collapsed;
        _error.Text = text;
        _error.Visibility = Visibility.Visible;
    }

    private async Task InitAsync()
    {
        await _web.EnsureCoreWebView2Async(await Environment());
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = true;     // Strg+F, Strg+P, Zoom
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
    }
}
