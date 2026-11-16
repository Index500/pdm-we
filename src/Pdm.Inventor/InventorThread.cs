using System.Windows.Forms;
using Pdm.Client.Windows;
using Inv = Inventor;

namespace Pdm.Inventor;

/// <summary>
/// Laengere Ablaeufe (Umbenennen, Kopieren) aus dem Add-in: Die Bibliotheksablaeufe sind asynchron und laufen im Threadpool,
/// jeder Inventor-Zugriff wird aber auf den Inventor-Thread zurueckgeholt (Inventor ist ein STA-Objektmodell). Der Inventor-Thread
/// wartet dabei mit laufender Nachrichtenschleife, damit diese Rueckrufe ankommen; die Bedienung von Inventor ist so lange gesperrt.
/// </summary>
internal sealed class InventorThread
{
    private readonly Inv.Application _app;
    private readonly Control _control;

    /// <summary>Auf dem Inventor-Thread erzeugen (Activate).</summary>
    public InventorThread(Inv.Application app)
    {
        _app = app;
        _control = new Control();
        _ = _control.Handle;            // Fenster jetzt anlegen: Invoke braucht es, und es gehoert dann diesem Thread
    }

    public T Invoke<T>(Func<T> work) => _control.InvokeRequired ? (T)_control.Invoke(work)! : work();

    public void Invoke(Action work) => Invoke(() => { work(); return 0; });

    /// <summary>Ablauf im Threadpool starten und auf dem Inventor-Thread warten (Nachrichten laufen weiter).</summary>
    public T Run<T>(Func<Task<T>> work)
    {
        var task = Task.Run(work);
        var disabled = false;
        try
        {
            _app.UserInterfaceManager.UserInteractionDisabled = true;
            disabled = true;
        }
        catch (Exception) { }
        try
        {
            while (!task.IsCompleted)
            {
                Application.DoEvents();
                task.Wait(15);
            }
        }
        finally
        {
            if (disabled)
            {
                try { _app.UserInterfaceManager.UserInteractionDisabled = false; } catch (Exception) { }
            }
        }
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Fortschritt aus dem Threadpool auf dem Inventor-Thread melden.</summary>
    public IProgress<string> Progress(Action<string> report) => new Marshaled(this, report);

    public IInventorFileSource Source(IInventorFileSource inner) => new MarshaledSource(this, inner);

    public RunningEditing Editing(RunningInventorEditing inner) => new(this, inner);

    private sealed class Marshaled(InventorThread thread, Action<string> report) : IProgress<string>
    {
        public void Report(string value)
        {
            try { thread.Invoke(() => report(value)); } catch (Exception) { }
        }
    }

    private sealed class MarshaledSource(InventorThread thread, IInventorFileSource inner) : IInventorFileSource
    {
        public InventorFileInfo Read(string path) => thread.Invoke(() => inner.Read(path));
    }

    internal sealed class RunningEditing(InventorThread thread, RunningInventorEditing inner) : IReferenceReplacer, IPropertyFileWriter
    {
        public int Replace(string file, IReadOnlyList<(string Old, string New)> map) => thread.Invoke(() => inner.Replace(file, map));

        public int Write(string path, IEnumerable<(string Set, string Name, string Value)> values)
        {
            var list = values.ToList();
            return thread.Invoke(() => inner.Write(path, list));
        }
    }
}
