namespace Pdm.Client.Windows;

/// <summary>
/// Fuehrt Code auf einem eigenen STA-Thread aus. Shell-Vorschaubilder und Apprentice sind COM-Komponenten,
/// die zuverlaessig nur im Single-Threaded-Apartment laufen - unabhaengig davon, von welchem Thread der Aufruf kommt.
/// </summary>
internal static class StaRunner
{
    public static T Run<T>(Func<T> work)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return work();

        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException(error.Message, error);
        return result;
    }
}
