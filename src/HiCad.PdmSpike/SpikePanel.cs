using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ISD.Plugin;

namespace WE.Pdm.HiCad.Spike
{
    /// <summary>
    /// Andockbares Fenster des Spike-Plugins (ohne XAML, damit es mit dem
    /// .NET-Framework-Compiler ohne SDK gebaut werden kann).
    /// </summary>
    internal sealed class SpikePanel : UserControl
    {
        private readonly TextBox _log;

        public SpikePanel(PdmSpikePlugin plugin)
        {
            var dock = new DockPanel { LastChildFill = true, Margin = new Thickness(6) };

            var title = new TextBlock
            {
                Text = "PDM W+E - HiCAD-Spike",
                FontWeight = FontWeights.Bold,
                FontSize = 14,
                Margin = new Thickness(0, 0, 0, 6)
            };
            DockPanel.SetDock(title, Dock.Top);
            dock.Children.Add(title);

            var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            buttons.Children.Add(CreateButton(plugin, "Szene analysieren", delegate { plugin.RunExport("manuell"); }));
            buttons.Children.Add(CreateButton(plugin, "Attribut-Schreibtest", delegate { plugin.RunAttributeWriteTest(); }));
            buttons.Children.Add(CreateButton(plugin, "Testattribut entfernen", delegate { plugin.RemoveTestAttribute(); }));
            buttons.Children.Add(CreateButton(plugin, "E7: Blaetter lesen", delegate { SheetProbe.List(plugin.Context); }));
            buttons.Children.Add(CreateButton(plugin, "E7: Blaetter schreiben + Schriftkopf", delegate { SheetProbe.WriteAndFill(plugin.Context); }));
            buttons.Children.Add(CreateButton(plugin, "E7: Plankopf-Test", delegate { SheetProbe.PlanHeadTest(plugin.Context); }));
            buttons.Children.Add(CreateButton(plugin, "E7: Feldnamen-Probe", delegate { SheetProbe.ProbeFieldNames(plugin.Context); }));
            buttons.Children.Add(CreateButton(plugin, "E7: Export DWG/DXF/STEP", delegate { SheetProbe.Export(plugin.Context); }));
            buttons.Children.Add(CreateButton(plugin, "Kontextinfo", delegate { plugin.LogContextInfo(); }));
            buttons.Children.Add(CreateButton(plugin, "Ausgabeordner", delegate { PdmSpikePlugin.OpenOutputFolder(); }));
            DockPanel.SetDock(buttons, Dock.Top);
            dock.Children.Add(buttons);

            var autoExport = new CheckBox
            {
                Content = "Nach jedem Speichern automatisch exportieren (simulierter Check-in)",
                IsChecked = plugin.AutoExportOnSave,
                Margin = new Thickness(0, 0, 0, 6)
            };
            autoExport.Checked += delegate { plugin.AutoExportOnSave = true; };
            autoExport.Unchecked += delegate { plugin.AutoExportOnSave = false; };
            DockPanel.SetDock(autoExport, Dock.Top);
            dock.Children.Add(autoExport);

            var footer = new TextBlock
            {
                Text = "Protokoll: " + SpikeLog.LogFile,
                Foreground = Brushes.Gray,
                FontSize = 10,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            };
            DockPanel.SetDock(footer, Dock.Bottom);
            dock.Children.Add(footer);

            _log = new TextBox
            {
                IsReadOnly = true,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11
            };
            dock.Children.Add(_log);

            Content = dock;

            try
            {
                PluginPane.SetInitialWidth(this, 460);
                PluginPane.SetInitialHeight(this, 500);
            }
            catch (Exception ex)
            {
                SpikeLog.Error("PluginPane-Groesse setzen", ex);
            }

            SpikeLog.Written += OnLogWritten;
            Append("Bereit. Ereignisse und Ergebnisse erscheinen hier und in der Protokolldatei.");
            SpikeLog.Info("Plugin-Fenster erzeugt auf Thread " + System.Threading.Thread.CurrentThread.ManagedThreadId);
        }

        private static Button CreateButton(PdmSpikePlugin plugin, string text, Action action)
        {
            var button = new Button
            {
                Content = text,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(8, 3, 8, 3)
            };
            // PreviewMouseDown zusaetzlich protokollieren: zeigt, ob die Maus den Knopf
            // ueberhaupt erreicht, auch wenn HiCAD den eigentlichen Click verschluckt.
            button.PreviewMouseLeftButtonDown += delegate { SpikeLog.Info("Maus gedrueckt auf Knopf '" + text + "'"); };
            button.Click += delegate { plugin.RunFromUi(text, action); };
            return button;
        }

        private void OnLogWritten(string line)
        {
            if (Dispatcher.CheckAccess())
            {
                Append(line);
            }
            else
            {
                Dispatcher.BeginInvoke(new Action<string>(Append), line);
            }
        }

        private void Append(string line)
        {
            _log.AppendText(line + Environment.NewLine);
            _log.ScrollToEnd();
        }
    }
}
