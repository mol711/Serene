#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace Serene.Desktop;

// Turns a picture the user picked (PNG, JPEG, BMP, GIF or ICO) into a multi-size .ico for an added VRM.
// A picture that is not square is fitted inside the square with transparent margins (nothing is cut off).
internal static class CharacterIconImporter
{
    public const long MaxSourceBytes = 20L * 1024 * 1024;

    public static byte[]? TryConvert(string sourcePath, Action<string>? log = null)
    {
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists || info.Length == 0 || info.Length > MaxSourceBytes) return null;
            using var source = Image.FromFile(sourcePath);
            var images = new List<(int Size, byte[] Png)>();
            foreach (int size in IcoFileWriter.StandardSizes)
                images.Add((size, RenderPng(source, size)));
            return IcoFileWriter.Write(images);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            log?.Invoke($"Could not read the icon picture ({ex.GetType().Name}).");
            return null;
        }
    }

    // A persona's face or background picture as PNG, shrunk (never enlarged) so its longer side is at most maxSide.
    public static byte[]? TryConvertPng(string sourcePath, int maxSide, Action<string>? log = null)
    {
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists || info.Length == 0 || info.Length > MaxSourceBytes) return null;
            using var source = Image.FromFile(sourcePath);
            double scale = Math.Min(1.0, (double)maxSide / Math.Max(source.Width, source.Height));
            int w = Math.Max(1, (int)Math.Round(source.Width * scale));
            int h = Math.Max(1, (int)Math.Round(source.Height * scale));
            using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(source, 0, 0, w, h);
            }
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            log?.Invoke($"Could not read the picture ({ex.GetType().Name}).");
            return null;
        }
    }

    private static byte[] RenderPng(Image source, int size)
    {
        double scale = Math.Min((double)size / source.Width, (double)size / source.Height);
        int w = Math.Max(1, (int)Math.Round(source.Width * scale));
        int h = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.DrawImage(source, (size - w) / 2, (size - h) / 2, w, h);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
