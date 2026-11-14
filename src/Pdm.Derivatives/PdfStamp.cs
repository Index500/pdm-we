using System;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Pdm.Derivatives;

/// <summary>
/// PDF-Stempel (Entscheidung 6 vom 10.11.2026): Fusszeile auf jeder Seite, bei nicht freigegebenen Staenden zusaetzlich
/// das Wasserzeichen „ENTWURF – nicht für die Fertigung“. Wird beim Erzeugen eingebrannt, nicht nachtraeglich.
/// </summary>
public static class PdfStamp
{
    public const string DraftText = "ENTWURF – nicht für die Fertigung";

    static PdfStamp()
    {
        GlobalFontSettings.UseWindowsFontsUnderWindows = true;
    }

    public static string Footer(string number, string fileName, bool released, string revision, int version, DateTime? releasedAt, string? releasedBy, DateTime now) =>
        released
            ? $"PDM W+E · {number} · {fileName} · Index {revision} · freigegeben {releasedAt?.ToLocalTime():dd.MM.yyyy} von {WithoutDomain(releasedBy)}"
            : $"PDM W+E · {number} · {fileName} · Version {version} · ENTWURF · erzeugt {now:dd.MM.yyyy HH:mm}";

    /// <summary>"WAGNER\mwagn" -> "mwagn" (wie Konstrukteur/Freigegeben von in den PDM-Feldern).</summary>
    public static string? WithoutDomain(string? user) => user?.Substring(user.LastIndexOf('\\') + 1);

    /// <summary>Stempelt die PDF-Datei an Ort und Stelle; liefert die Anzahl der Seiten.</summary>
    public static int Apply(string pdfPath, string footer, bool draft)
    {
        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Modify);
        var footerFont = new XFont("Arial", 7, XFontStyleEx.Regular);
        var draftFont = new XFont("Arial", 60, XFontStyleEx.Bold);
        var footerBrush = new XSolidBrush(XColor.FromArgb(255, 60, 60, 60));
        var draftBrush = new XSolidBrush(XColor.FromArgb(70, 200, 0, 0));

        foreach (var page in document.Pages)
        {
            using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            var w = gfx.PageSize.Width;
            var h = gfx.PageSize.Height;

            // Fusszeile unten links, mit weissem Hintergrund (lesbar auch ueber Zeichnungslinien)
            var size = gfx.MeasureString(footer, footerFont);
            var box = new XRect(14, h - 14 - size.Height, size.Width + 6, size.Height + 2);
            gfx.DrawRectangle(XBrushes.White, box);
            gfx.DrawString(footer, footerFont, footerBrush, new XRect(box.X + 3, box.Y + 1, size.Width, size.Height), XStringFormats.TopLeft);

            if (draft)
            {
                // Diagonal ueber die ganze Seite, auf ca. 70 % der Diagonale skaliert
                var angle = -Math.Atan2(h, w) * 180 / Math.PI;
                var text = gfx.MeasureString(DraftText, draftFont);
                var scale = Math.Sqrt(w * w + h * h) * 0.7 / text.Width;
                var state = gfx.Save();
                gfx.TranslateTransform(w / 2, h / 2);
                gfx.RotateTransform(angle);
                gfx.ScaleTransform(scale);
                gfx.DrawString(DraftText, draftFont, draftBrush, new XPoint(-text.Width / 2, text.Height / 3));
                gfx.Restore(state);
            }
        }
        var pages = document.PageCount;   // nach Save ist das Dokument gesperrt
        document.Save(pdfPath);
        return pages;
    }
}
