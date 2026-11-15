using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace Pdm.Inventor;

/// <summary>Symbole fuer die Registerkarte: Zeichen aus "Segoe MDL2 Assets" (wie im Explorer), als IPictureDisp fuer Inventor.</summary>
internal static class Icons
{
    public static object? Create(string glyph, int size)
    {
        try
        {
            using var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using var font = new Font("Segoe MDL2 Assets", size * 0.62f, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(Color.FromArgb(0x1F, 0x4E, 0x79));
                var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(glyph, font, brush, new RectangleF(0, 0, size, size), format);
            }
            return PictureConverter.ToPicture(bmp);
        }
        catch (Exception ex)
        {
            AddinLog.Error("Symbol", ex);
            return null;
        }
    }

    private sealed class PictureConverter : AxHost
    {
        private PictureConverter() : base("") { }

        public static object ToPicture(Image image) => GetIPictureDispFromPicture(image);
    }
}
