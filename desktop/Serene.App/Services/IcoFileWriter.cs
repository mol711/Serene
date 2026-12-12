#nullable enable
using System.IO;

namespace Serene.Desktop;

// Writes a Windows .ico whose images are PNG data (allowed since Windows Vista), one per size.
internal static class IcoFileWriter
{
    // Sizes Windows asks for: tray and title bar at 100-250 % scaling, taskbar, Explorer.
    public static readonly int[] StandardSizes = { 16, 20, 24, 32, 40, 48, 64, 256 };

    public static byte[] Write(IReadOnlyList<(int Size, byte[] Png)> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        if (images.Count == 0 || images.Count > ushort.MaxValue) throw new ArgumentException("1 to 65535 images are needed.", nameof(images));
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)1);               // type: icon
        writer.Write((ushort)images.Count);
        int offset = 6 + 16 * images.Count;
        foreach ((int size, byte[] png) in images)
        {
            if (size < 1 || size > 256) throw new ArgumentOutOfRangeException(nameof(images), "Icon sizes are 1 to 256 px.");
            byte b = size >= 256 ? (byte)0 : (byte)size;   // 0 means 256
            writer.Write(b);
            writer.Write(b);
            writer.Write((byte)0);             // no palette
            writer.Write((byte)0);
            writer.Write((ushort)1);           // planes
            writer.Write((ushort)32);          // bits per pixel
            writer.Write((uint)png.Length);
            writer.Write((uint)offset);
            offset += png.Length;
        }
        foreach ((_, byte[] png) in images) writer.Write(png);
        writer.Flush();
        return stream.ToArray();
    }

    // Image sizes listed in an .ico header (0 is read as 256); empty when the data is not an .ico.
    public static IReadOnlyList<int> ReadSizes(byte[] data)
    {
        if (data is null || data.Length < 6 || data[0] != 0 || data[1] != 0 || data[2] != 1 || data[3] != 0) return Array.Empty<int>();
        int count = data[4] | (data[5] << 8);
        if (data.Length < 6 + 16 * count) return Array.Empty<int>();
        var sizes = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            int w = data[6 + 16 * i];
            sizes.Add(w == 0 ? 256 : w);
        }
        return sizes;
    }
}
