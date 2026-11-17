using System.Diagnostics;
using System.IO;

namespace Pdm.Explorer;

/// <summary>
/// E-Mail-Ausgabe (E5): oeffnet in Outlook (klassisch, per COM) einen ENTWURF mit der Datei im Anhang. Gesendet wird
/// nur, wenn der Anwender selbst in Outlook auf Senden klickt. Ohne Outlook: Datei im Explorer zeigen.
/// </summary>
internal static class MailDraft
{
    public static bool TryOpen(string attachment, string subject, string body) => TryOpen([attachment], subject, body);

    /// <summary>Entwurf mit mehreren Anhaengen (z. B. einzelne Blaetter, 0.53.0).</summary>
    public static bool TryOpen(IReadOnlyList<string> attachments, string subject, string body)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Outlook.Application");
            if (type is null) return false;
            dynamic outlook = Activator.CreateInstance(type)!;
            dynamic mail = outlook.CreateItem(0);      // olMailItem
            mail.Subject = subject;
            mail.Body = body;
            foreach (var attachment in attachments) mail.Attachments.Add(attachment);
            mail.Display(false);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static string ShowInFolder(string path)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Path.GetFullPath(path)}\"") { UseShellExecute = true });
        return "Outlook nicht verfügbar: Datei im Explorer geöffnet, bitte selbst anhängen";
    }
}
