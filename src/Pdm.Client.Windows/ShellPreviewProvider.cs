using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Pdm.Client.Windows;

/// <summary>
/// Vorschaubild ueber die Windows-Shell (dasselbe Bild wie im Datei-Explorer). Fuer Inventor-Dateien
/// (.ipt/.iam/.idw/.dwg) ohne laufendes Inventor, gemessen 79–226 ms je Datei. Fuer Dateien ohne
/// Vorschau-Handler (z. B. HiCAD .SZA) liefert es null - kein Ersatzsymbol.
/// </summary>
public sealed class ShellPreviewProvider(int size = 256) : IPreviewProvider
{
    /// <summary>
    /// Dateitypen, deren Windows-Vorschau NICHT verwendet wird: Der HiCAD-Handler liefert fuer Szenen ohne
    /// eingebettetes Bild ein Produkt-Werbebild (geprueft 10.11.2026) - irrefuehrend als Bauteilvorschau.
    /// HiCAD-Vorschauen kommen per SnapShot aus dem Plugin.
    /// </summary>
    public static readonly IReadOnlySet<string> ExcludedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".sza", ".kra" };

    /// <summary>Inventor speichert in diese Dateitypen immer ein Vorschaubild ein.</summary>
    private static readonly HashSet<string> AlwaysHasThumbnail = new(StringComparer.OrdinalIgnoreCase) { ".ipt", ".iam", ".idw", ".ipn", ".dwg" };

    public byte[]? TryCreatePng(string filePath)
    {
        if (ExcludedExtensions.Contains(Path.GetExtension(filePath))) return null;
        var png = StaRunner.Run(() => Create(filePath));
        if (png is not null || !(IsCloudFile(filePath) || AlwaysHasThumbnail.Contains(Path.GetExtension(filePath)))) return png;

        // OneDrive-Dateien: Der Inventor-Vorschau-Handler scheitert daran (0x8004B205, geprueft 10.11.2026), dieselbe
        // Datei als normale Kopie liefert das Bild. Daher aus einer temporaeren Kopie erzeugen. .NET meldet das
        // Reparse-Point-Attribut von OneDrive-Platzhaltern nicht zuverlaessig - deshalb zusaetzlich nach Dateityp.
        var tempDir = Path.Combine(Path.GetTempPath(), "pdm-preview-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var copy = Path.Combine(tempDir, Path.GetFileName(filePath));
            File.Copy(filePath, copy);
            return StaRunner.Run(() => Create(copy));
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static bool IsCloudFile(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (IOException) { return false; }
    }

    private byte[]? Create(string filePath)
    {
        IShellItemImageFactory factory;
        try
        {
            SHCreateItemFromParsingName(Path.GetFullPath(filePath), IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out factory);
        }
        catch (COMException) { return null; }

        // 0x8 = SIIGBF_THUMBNAILONLY (kein Datei-Symbol), 0x1 = SIIGBF_BIGGERSIZEOK
        var hr = factory.GetImage(new Size(size, size), 0x8 | 0x1, out var hBitmap);
        Marshal.ReleaseComObject(factory);
        if (hr != 0 || hBitmap == IntPtr.Zero) return null;
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
        finally
        {
            DeleteObject(hBitmap);
        }
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(Size size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Size(int cx, int cy)
    {
        private readonly int _cx = cx;
        private readonly int _cy = cy;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
