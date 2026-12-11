#nullable enable
namespace Serene.Desktop;

// Screen rectangle in physical pixels (Win32 coordinates).
internal readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

// Where the speech bubble goes next to the mascot window, and how long it stays. No WPF, so it is unit-tested.
internal static class MascotBubblePlacement
{
    // The top of the mascot window is empty margin above the head; the bubble's tail points into it.
    public const double HeadOverlapRatio = 0.06;
    public const int Gap = 4;

    public static readonly TimeSpan MinDuration = TimeSpan.FromSeconds(4);
    public static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan PerCharacter = TimeSpan.FromMilliseconds(120);

    // Above the character, centered; below it when there is no room above. Always inside the work area.
    public static PixelRect Place(PixelRect mascot, int bubbleWidth, int bubbleHeight, PixelRect workArea)
    {
        int overlap = (int)Math.Round(mascot.Height * HeadOverlapRatio);
        int x = mascot.X + (mascot.Width - bubbleWidth) / 2;
        int y = mascot.Y + overlap - bubbleHeight - Gap;
        if (y < workArea.Y) y = mascot.Bottom - Math.Min(mascot.Height / 3, bubbleHeight) + Gap;
        x = Clamp(x, workArea.X, workArea.Right - bubbleWidth);
        y = Clamp(y, workArea.Y, workArea.Bottom - bubbleHeight);
        return new PixelRect(x, y, bubbleWidth, bubbleHeight);
    }

    public static TimeSpan DisplayDuration(string text)
    {
        int length = string.IsNullOrEmpty(text) ? 0 : text.Length;
        TimeSpan duration = MinDuration + PerCharacter * length;
        return duration > MaxDuration ? MaxDuration : duration;
    }

    private static int Clamp(int value, int min, int max) => max < min ? min : Math.Max(min, Math.Min(value, max));
}
