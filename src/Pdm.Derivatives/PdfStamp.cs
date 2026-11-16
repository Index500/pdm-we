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
    /// <param name="footer">Fusszeile; null = keine (Projekteinstellung). Das ENTWURF-Wasserzeichen haengt nur an <paramref name="draft"/>.</param>
    public static int Apply(string pdfPath, string? footer, bool draft)
    {
        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Modify);
        var footerFont = new XFont("Arial", 7, XFontStyleEx.Regular);
        var draftFont = new XFont("Arial", 60, XFontStyleEx.Bold);
        var footerBrush = new XSolidBrush(XColor.FromArgb(255, 60, 60, 60));
        var draftBrush = new XSolidBrush(XColor.FromArgb(70, 200, 0, 0));

        foreach (var page in document.Pages)
        {
            using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            var (w, h) = Upright(gfx, page);

            // Fusszeile unten links, mit weissem Hintergrund (lesbar auch ueber Zeichnungslinien)
            if (footer is not null)
            {
                var size = gfx.MeasureString(footer, footerFont);
                var box = new XRect(14, h - 14 - size.Height, size.Width + 6, size.Height + 2);
                gfx.DrawRectangle(XBrushes.White, box);
                gfx.DrawString(footer, footerFont, footerBrush, new XRect(box.X + 3, box.Y + 1, size.Width, size.Height), XStringFormats.TopLeft);
            }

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

    /// <summary>
    /// Zeichnet ab hier in der Lage, in der die Seite angezeigt wird (/Rotate der Seite, HiCAD-Blaetter im Querformat
    /// sind hochkant angelegt und gedreht). Liefert Breite und Hoehe in dieser Lage; Ursprung oben links.
    /// </summary>
    public static (double Width, double Height) Upright(XGraphics gfx, PdfPage page)
    {
        var w = gfx.PageSize.Width;
        var h = gfx.PageSize.Height;
        switch (((page.Rotate % 360) + 360) % 360)
        {
            case 90:
                gfx.TranslateTransform(0, h);
                gfx.RotateTransform(-90);
                return (h, w);
            case 180:
                gfx.TranslateTransform(w, h);
                gfx.RotateTransform(180);
                return (w, h);
            case 270:
                gfx.TranslateTransform(w, 0);
                gfx.RotateTransform(90);
                return (h, w);
            default:
                return (w, h);
        }
    }

    /// <summary>
    /// Logo in den Plankopf einer einseitigen PDF aus der AutoCAD-Kernkonsole (Probelauf 14.11.2026: HiCAD laesst das
    /// Bitmap-Logo beim DWG-Export weg). Das Blatt (<paramref name="sheetWidthMm"/> x <paramref name="sheetHeightMm"/>)
    /// liegt eingepasst und zentriert auf der Seite ("_F" "_C" im Plotskript); das Logo sitzt relativ zur rechten unteren
    /// Blattecke (<see cref="PlotLogo"/>).
    /// </summary>
    public static void Logo(string pdfPath, PlotLogo logo, double sheetWidthMm, double sheetHeightMm)
    {
        using (var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Modify))
        {
            var image = XImage.FromFile(logo.File);
            foreach (var page in document.Pages)
            {
                using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
                var (w, h) = Upright(gfx, page);
                var r = LogoRect(w, h, sheetWidthMm, sheetHeightMm, logo, image.PixelWidth, image.PixelHeight);
                gfx.DrawImage(image, r);
            }
            document.Save(pdfPath);
        }
    }

    /// <summary>Lage des Logos auf der Seite (pt, Ursprung oben links, aufrechte Lage).</summary>
    public static XRect LogoRect(double pageWidth, double pageHeight, double sheetWidthMm, double sheetHeightMm, PlotLogo logo, int pixelWidth, int pixelHeight)
    {
        var s = Math.Min(pageWidth / sheetWidthMm, pageHeight / sheetHeightMm);      // pt je Blatt-mm
        var sheetRight = (pageWidth + sheetWidthMm * s) / 2;
        var sheetBottom = (pageHeight + sheetHeightMm * s) / 2;
        var width = logo.Width * s;
        var height = width * pixelHeight / pixelWidth;
        return new XRect(sheetRight - logo.Right * s, sheetBottom - logo.Bottom * s - height, width, height);
    }
}
