#nullable disable
using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Serene.Mascot
{
    // A rectangle in physical screen pixels (Win32 coordinates: y grows downward).
    public readonly struct MascotRect
    {
        public readonly int X;
        public readonly int Y;
        public readonly int Width;
        public readonly int Height;

        public MascotRect(int x, int y, int width, int height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public int Right => X + Width;
        public int Bottom => Y + Height;
        public int CenterX => X + Width / 2;

        public override string ToString() => $"({X},{Y} {Width}x{Height})";
    }

    // Geometry of mascot mode, without Unity or Win32, so the regression tests can run it.
    // A transparent window covers the whole monitor; the character is drawn inside a portrait
    // "character box" in it. Dragging and the wheel move and resize the box, not the window.
    public static class MascotWindowLayout
    {
        public const float WidthRatio = 0.65f;
        public const int MinHeight = 160;
        public const float DefaultHeightRatio = 0.45f;
        public const float WheelStep = 1.1f;
        public const int EdgeMargin = 24;

        public static int WidthFor(int height) => Math.Max(1, (int)Math.Round(height * WidthRatio));

        public static int ClampHeight(int height, MascotRect workArea) =>
            Math.Max(MinHeight, Math.Min(height, Math.Max(MinHeight, workArea.Height)));

        // Bottom-right of the work area, like a desktop mascot standing on the taskbar.
        public static MascotRect Default(MascotRect workArea)
        {
            int height = ClampHeight((int)Math.Round(workArea.Height * DefaultHeightRatio), workArea);
            int width = WidthFor(height);
            return new MascotRect(workArea.Right - width - EdgeMargin, workArea.Bottom - height, width, height);
        }

        // Resizes around the bottom center, so the feet stay where they were.
        public static MascotRect Resize(MascotRect current, int height, MascotRect workArea)
        {
            height = ClampHeight(height, workArea);
            int width = WidthFor(height);
            var resized = new MascotRect(current.CenterX - width / 2, current.Bottom - height, width, height);
            return KeepInside(resized, workArea);
        }

        // Wheel notches: positive enlarges. 120 is one notch (WHEEL_DELTA).
        public static MascotRect ResizeByWheel(MascotRect current, int wheelDelta, MascotRect workArea)
        {
            if (wheelDelta == 0) return current;
            double notches = wheelDelta / 120.0;
            int height = (int)Math.Round(current.Height * Math.Pow(WheelStep, notches));
            if (height == current.Height) height += Math.Sign(wheelDelta);
            return Resize(current, height, workArea);
        }

        // The box stays fully on the monitor (the window cannot draw outside itself).
        public static MascotRect KeepInside(MascotRect rect, MascotRect area)
        {
            int width = Math.Min(rect.Width, area.Width);
            int height = Math.Min(rect.Height, area.Height);
            int x = Math.Max(area.X, Math.Min(rect.X, area.Right - width));
            int y = Math.Max(area.Y, Math.Min(rect.Y, area.Bottom - height));
            return new MascotRect(x, y, width, height);
        }

        // The window covers the monitor, one pixel short: an exact monitor-sized topmost window is treated by
        // Windows as a full-screen app (the taskbar and notifications would change their behavior).
        public static MascotRect WindowFor(MascotRect monitor) =>
            new MascotRect(monitor.X, monitor.Y, monitor.Width, Math.Max(1, monitor.Height - 1));

        // The box as a camera viewport inside the window: 0..1, origin at the bottom left (Unity's Camera.rect).
        public static void Viewport(MascotRect box, MascotRect window, out float x, out float y, out float width, out float height)
        {
            float w = Math.Max(1, window.Width), h = Math.Max(1, window.Height);
            x = (box.X - window.X) / w;
            width = box.Width / w;
            height = box.Height / h;
            y = 1f - (box.Bottom - window.Y) / h;
        }

        public static string Serialize(MascotRect rect) =>
            string.Format(CultureInfo.InvariantCulture, "{{\"version\":1,\"x\":{0},\"y\":{1},\"height\":{2}}}", rect.X, rect.Y, rect.Height);

        static readonly Regex Field = new Regex("\"(x|y|height)\"\\s*:\\s*(-?\\d{1,7})", RegexOptions.CultureInvariant);

        // Returns false for missing or broken files; the caller then uses Default.
        public static bool TryParse(string json, out MascotRect rect)
        {
            rect = default;
            if (string.IsNullOrWhiteSpace(json)) return false;
            int? x = null, y = null, height = null;
            foreach (Match match in Field.Matches(json))
            {
                int value = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                switch (match.Groups[1].Value)
                {
                    case "x": x = value; break;
                    case "y": y = value; break;
                    case "height": height = value; break;
                }
            }
            if (x is null || y is null || height is null || height.Value < 1) return false;
            rect = new MascotRect(x.Value, y.Value, WidthFor(height.Value), height.Value);
            return true;
        }

        // A saved box on a monitor that is gone, or larger than the screen now, is fitted to the monitor.
        public static MascotRect Restore(MascotRect saved, MascotRect area)
        {
            int height = ClampHeight(saved.Height, area);
            var rect = new MascotRect(saved.X, saved.Y + saved.Height - height, WidthFor(height), height);
            return KeepInside(rect, area);
        }

        // A press becomes a drag once the cursor moves this far (physical pixels).
        public const int DragThreshold = 4;
        public const float ClickMaxSeconds = 0.5f;

        public static bool IsDrag(int dx, int dy) => dx * dx + dy * dy >= DragThreshold * DragThreshold;
    }
}
