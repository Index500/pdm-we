using Pdm.Contracts;

namespace Pdm.Client.Windows;

/// <summary>
/// Welches PDF die Ansicht im Explorer zeigt. <see cref="Key"/> bestimmt den Ablageordner im Temp-Verzeichnis
/// und ob die Ansicht neu laden muss. <see cref="Banner"/>: Warnung ueber dem PDF (veraltet, Entwurf), sonst null.
/// </summary>
public sealed record PdfChoice(string Key, string BlobHash, string FileName, string Info, string? Banner)
{
    /// <summary>
    /// Ein PDF-Dokument zeigt sich selbst (neueste Version). Sonst die beste PDF-Ableitung:
    /// aktuelle vor veralteten, dann die neueste Version. Ohne PDF: null.
    /// </summary>
    public static PdfChoice? Pick(DocumentSummary doc, IEnumerable<DerivativeInfo> derivatives, string? latestBlobHash)
    {
        if (doc.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && latestBlobHash is not null)
            return new PdfChoice("v-" + latestBlobHash, latestBlobHash, doc.FileName, $"PDF-Dokument · Version {doc.LatestVersion}", null);

        var best = derivatives.Where(d => d.Format == DerivativeFormat.Pdf)
            .OrderByDescending(d => d.Current).ThenByDescending(d => d.Version).ThenByDescending(d => d.CreatedAtUtc)
            .FirstOrDefault();
        if (best is null) return null;

        var source = $"Version {best.Version}" + (best.Released ? $", Index {best.Revision}" : "");
        var info = $"{best.FileName} · aus {source} · erzeugt {best.CreatedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}";
        string? banner = null;
        if (!best.Current)
            banner = $"Veraltet: Das PDF zeigt {source}, aktuell ist Version {doc.LatestVersion}" +
                     (doc.Revision is { Length: > 0 } r && r != best.Revision ? $", Index {r}" : "") + ". Ein neues PDF erzeugt „PDF erzeugen“.";
        else if (!best.Released)
            banner = "Entwurf: Dieser Stand ist nicht freigegeben, das PDF trägt den Stempel ENTWURF.";
        return new PdfChoice("d-" + best.Id.ToString("N"), best.BlobHash, best.FileName, info, banner);
    }
}
