using System;
using System.Windows.Controls;
using ISD.CAD.Contexts;
using ISD.Plugin;
using ISD.Scripting;
using ISD.Utilities;

namespace Pdm.HiCad;

/// <summary>
/// PDM-Plugin fuer HiCAD (Erweiterung E7). Registriert in exe\Plugins\Plugins.config (Ordner PdmWE).
/// Kontext wie im Spike: GenericFactory&lt;ScriptContext&gt;.Create("UnconstrainedContext").
/// </summary>
public sealed class PdmHiCadPlugin : IPlugin, IDisposable
{
    static PdmHiCadPlugin() => DependencyResolver.Register();

    private PdmPanel? _panel;
    private IPluginHost? _host;
    private bool _hooked;

    internal static string ConnectionText { get; private set; } = "";

    internal PdmSession? Session { get; private set; }

    internal HiCadJobRunner? Jobs { get; private set; }

    internal Pdm.Client.PdmClient? Client { get; private set; }

    /// <summary>HiCAD-Hauptfenster (Besitzer fuer eigene Dialoge).</summary>
    internal IntPtr? HostWindow
    {
        get
        {
            try { return _host?.MainWindowHandle; } catch (Exception) { return null; }
        }
    }

    public string Name => "PDM W+E";

    public string Description => "Anbindung an PDM W+E: Stand im PDM, Felder im Schriftkopf, Einchecken, Zur Prüfung, Ableitungen";

    public string Author => "W+E";

    public Version Version => typeof(PdmHiCadPlugin).Assembly.GetName().Version ?? new Version(0, 0);

    public Control UserInterface => _panel ??= new PdmPanel(this);

    public Menu? UserMenu => null;

    public void Initialize(IPluginHost host)
    {
        _host = host;
        PluginLog.Info("==== PDM-Plugin " + Version + " geladen aus " + DependencyResolver.PluginDirectory);
        try
        {
            if (host.Ready) OnReady(host, EventArgs.Empty); else host.ReadyEvent += OnReady;
        }
        catch (Exception ex) { PluginLog.Error("Initialize", ex); }
    }

    private void OnReady(object? sender, EventArgs e)
    {
        try
        {
            var context = GenericFactory<ScriptContext>.Create("UnconstrainedContext") as UnconstrainedContext
                          ?? throw new InvalidOperationException("Kein UnconstrainedContext.");
            var server = ClientSettings.ServerUri();
            ConnectionText = "Server " + server;
            var client = Pdm.Client.PdmClient.CreateWithWindowsLogin(server);
            Session = new PdmSession(context, client);
            Jobs = new HiCadJobRunner(context, client);
            Client = client;
            if (!_hooked)
            {
                UnconstrainedContext.SceneSaved += OnSceneChanged;
                UnconstrainedContext.SceneSlotChanged += OnSceneChanged;
                _hooked = true;
            }
            PluginLog.Info("Bereit, " + ConnectionText);
            // Panel sicher anlegen: es traegt auch die Automatik fuer Ableitungen (E7c), selbst wenn das Fenster zu ist
            _ = UserInterface;
            _panel?.RequestRefresh();
        }
        catch (Exception ex)
        {
            ConnectionText = "Fehler: " + ex.Message;
            PluginLog.Error("Start", ex);
        }
    }

    private void OnSceneChanged(object? sender, EventArgs e) => _panel?.RequestRefresh();

    public void Dispose()
    {
        try
        {
            if (_host is not null) _host.ReadyEvent -= OnReady;
            if (_hooked)
            {
                UnconstrainedContext.SceneSaved -= OnSceneChanged;
                UnconstrainedContext.SceneSlotChanged -= OnSceneChanged;
            }
        }
        catch (Exception ex) { PluginLog.Error("Dispose", ex); }
    }
}
