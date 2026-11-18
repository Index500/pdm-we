using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Pdm.Explorer;

/// <summary>
/// 3D-Ansicht einer lokalen STEP-Datei (Version 0.47.0): Seite "Viewer3D\index.html" aus dem Programmordner in WebView2,
/// occt-import-js liest die Datei, three.js zeigt sie. Seite und Datei kommen ueber zwei lokale Hostnamen (WebView2-Zuordnung
/// auf Ordner), weil Module und WebAssembly ueber file: nicht laden. Andere Adressen werden nicht geoeffnet.
/// </summary>
public sealed class ModelView : ContentControl
{
    private const string ViewerHost = "pdm-3d.local";
    private const string FileHost = "pdm-dateien.local";

    /// <summary>Hier liegen die Dateien der Ansichten (PDF und 3D), siehe MainViewModel.</summary>
    public static string FileRoot => Path.Combine(Path.GetTempPath(), "PDM W+E", "Ansicht");

    public static readonly DependencyProperty FilePathProperty = DependencyProperty.Register(
        nameof(FilePath), typeof(string), typeof(ModelView), new PropertyMetadata(null, (d, _) => ((ModelView)d).Show()));

    public static readonly DependencyProperty ZUpProperty = DependencyProperty.Register(
        nameof(ZUp), typeof(bool), typeof(ModelView), new PropertyMetadata(false));

    private readonly WebView2 _web = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _error = new()
    {
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16), MaxWidth = 460,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private Task? _init;
    private string? _shown;

    public ModelView()
    {
        if (Application.Current?.TryFindResource("SubtleFg") is System.Windows.Media.Brush brush) _error.Foreground = brush;
        Content = new Grid { Children = { _web, _error } };
        // Ein Reiter nimmt seinen Inhalt beim Wechsel aus der Anzeige; beim Zurueckkommen das Modell wieder zeigen
        Loaded += (_, _) => { _shown = null; Show(); };
    }

    public string? FilePath
    {
        get => (string?)GetValue(FilePathProperty);
        set => SetValue(FilePathProperty, value);
    }

    public bool ZUp
    {
        get => (bool)GetValue(ZUpProperty);
        set => SetValue(ZUpProperty, value);
    }

    /// <summary>Adresse der Ansicht fuer eine Datei unter <see cref="FileRoot"/>; null, wenn sie woanders liegt.</summary>
    public static string? ViewerUrl(string path, bool zUp, string root)
    {
        var full = Path.GetFullPath(path);
        var rootFull = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) return null;
        var relative = string.Join("/", full[rootFull.Length..].Split('\\').Select(Uri.EscapeDataString));
        var file = $"https://{FileHost}/{relative}";
        return $"https://{ViewerHost}/index.html?file={Uri.EscapeDataString(file)}&up={(zUp ? "z" : "y")}";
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
            if (ViewerUrl(path, ZUp, FileRoot) is not { } url)
            {
                ShowError("Die Datei liegt nicht im Ansichtsordner.");
                return;
            }
            _error.Visibility = Visibility.Collapsed;
            _web.Visibility = Visibility.Visible;
            _shown = path;
            _web.CoreWebView2.Navigate(url);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowError("Für die 3D-Ansicht fehlt die „Microsoft Edge WebView2“-Laufzeit.");
        }
        catch (Exception ex)
        {
            _init = null;
            ShowError("3D-Ansicht nicht möglich: " + ex.Message);
        }
    }

    private void ShowError(string text)
    {
        _web.Visibility = Visibility.Collapsed;
        _error.Text = text;
        _error.Visibility = Visibility.Visible;
    }

    private static bool _cacheChecked;

    /// <summary>
    /// Nach einem Update einmal den Browser-Cache leeren (0.55.0): WebView2 behielt sonst die alte Seite (viewer.js) aus dem
    /// Programmordner - beim Test lief nach dem Neubau weiter die alte Fassung. Merker: Version in einer Datei neben den Browserdaten.
    /// </summary>
    private static async Task ClearCacheAfterUpdateAsync(CoreWebView2 core)
    {
        if (_cacheChecked) return;
        _cacheChecked = true;
        try
        {
            var version = typeof(ModelView).Assembly.GetName().Version?.ToString() ?? "";
            var marker = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "PdmWE", "WebView2", "ansicht-version.txt");
            if (File.Exists(marker) && File.ReadAllText(marker).Trim() == version) return;
            await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage);
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            File.WriteAllText(marker, version);
        }
        catch (Exception) { /* Cache leeren ist Komfort, die Ansicht geht auch ohne */ }
    }

    private async Task InitAsync()
    {
        await _web.EnsureCoreWebView2Async(await PdfView.Environment());
        var core = _web.CoreWebView2;
        await ClearCacheAfterUpdateAsync(core);
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        var viewer = Path.Combine(AppContext.BaseDirectory, "Viewer3D");
        Directory.CreateDirectory(FileRoot);
        core.SetVirtualHostNameToFolderMapping(ViewerHost, viewer, CoreWebView2HostResourceAccessKind.Deny);
        core.SetVirtualHostNameToFolderMapping(FileHost, FileRoot, CoreWebView2HostResourceAccessKind.Allow);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        // 0.54.1: Ein zu grosses Modell sprengt den Speicher der Seite (Praxistest BV TAXI NAGEL, 586 MB STEP: nach 7 min
        // abgebrochen, zurueck blieb eine dunkle Flaeche). Statt dessen eine klare Meldung; der naechste Aufruf laedt neu.
        core.ProcessFailed += (_, e) => Dispatcher.BeginInvoke(() =>
        {
            _shown = null;
            ShowError(e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
                ? "Die 3D-Ansicht ist abgebrochen. Vermutlich ist das Modell zu groß für die Ansicht im Explorer (Speichergrenze etwa 1,5 GB, " +
                  "das reicht für STEP-Dateien bis etwa 200–300 MB). Für dieses Modell bitte das CAD-Programm nehmen."
                : "Die 3D-Ansicht ist abgebrochen (" + e.ProcessFailedKind + "). Bitte den Explorer neu starten.");
        });
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith($"https://{ViewerHost}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
    }
}
