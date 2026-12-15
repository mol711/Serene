#nullable disable
using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Serene.Mascot
{
    // A rectangle in physical screen pixels (Win32 coordinates: y grows downward).
    public enum FullScreenPlace
    {
        None,
        MascotMonitor,
        OtherMonitor,
    }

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
            return KeepMostlyInside(resized, workArea);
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

        // The box may hang off the screen: down to a quarter of it still on the screen at the bottom (legs below the
        // taskbar, or only the upper body peeking up), half of it at the sides; never above the top.
        public const double MinVisibleBelow = 0.25;
        public const double MinVisibleSide = 0.5;

        public static MascotRect KeepMostlyInside(MascotRect rect, MascotRect area)
        {
            int minX = area.X - (int)Math.Round(rect.Width * (1 - MinVisibleSide));
            int maxX = area.Right - (int)Math.Round(rect.Width * MinVisibleSide);
            int maxY = area.Bottom - (int)Math.Round(rect.Height * MinVisibleBelow);
            int x = Math.Max(minX, Math.Min(rect.X, maxX));
            int y = Math.Max(area.Y, Math.Min(rect.Y, maxY));
            return new MascotRect(x, y, rect.Width, rect.Height);
        }

        // The box's width follows what is drawn (full body is narrow, a face close-up is wider, a wave needs room);
        // it changes around the center.
        public const double MinAspect = 0.3;
        public const double MaxAspect = 1.4;

        public static int WidthForAspect(int height, double aspect) =>
            Math.Max(1, (int)Math.Round(height * Math.Max(MinAspect, Math.Min(MaxAspect, aspect))));

        public static MascotRect WithWidth(MascotRect rect, int width) =>
            new MascotRect(rect.CenterX - width / 2, rect.Y, width, rect.Height);

        // Grows at once so nothing is cut, shrinks slowly so it does not flicker.
        public static double FollowWidth(double current, double target, double deltaSeconds)
        {
            if (target >= current) return target;
            double t = 1 - Math.Exp(-3.0 * Math.Max(0, deltaSeconds));
            return current + (target - current) * t;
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

        public static string Serialize(MascotRect rect) => Serialize(rect, 0);

        public static string Serialize(MascotRect rect, int zoom) => Serialize(rect, zoom, 0, 0);

        // panX/panY: Ctrl + drag offset of the framing, in millimeters (right / up).
        public static string Serialize(MascotRect rect, int zoom, int panX, int panY) =>
            string.Format(CultureInfo.InvariantCulture,
                "{{\"version\":1,\"x\":{0},\"y\":{1},\"height\":{2},\"zoom\":{3},\"panX\":{4},\"panY\":{5}}}",
                rect.X, rect.Y, rect.Height, ClampZoom(zoom), panX, panY);

        static readonly Regex PanField = new Regex("\"(panX|panY)\"\\s*:\\s*(-?\\d{1,7})", RegexOptions.CultureInvariant);

        public static void ParsePan(string json, out int panX, out int panY)
        {
            panX = panY = 0;
            if (string.IsNullOrWhiteSpace(json)) return;
            foreach (Match match in PanField.Matches(json))
            {
                int value = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                if (match.Groups[1].Value == "panX") panX = value; else panY = value;
            }
        }

        static readonly Regex Field = new Regex("\"(x|y|height)\"\\s*:\\s*(-?\\d{1,7})", RegexOptions.CultureInvariant);
        static readonly Regex ZoomField = new Regex("\"zoom\"\\s*:\\s*(-?\\d{1,7})", RegexOptions.CultureInvariant);

        // Framing: 0 = full body, 100 = face. Ctrl + wheel changes it by ZoomStep per notch.
        public const int MaxZoom = 100;
        public const int ZoomStep = 10;
        public static int ClampZoom(int zoom) => Math.Max(0, Math.Min(MaxZoom, zoom));

        // Wheel up (positive) moves closer.
        public static int ZoomByWheel(int zoom, int wheelDelta) => ClampZoom(zoom + wheelDelta * ZoomStep / 120);

        // Files from before framing existed have no zoom: full body.
        public static int ParseZoom(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return 0;
            Match match = ZoomField.Match(json);
            return match.Success ? ClampZoom(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)) : 0;
        }

        // Height of the framed part of the body. Interpolated on a log scale, so each wheel notch feels like the same
        // step closer (a straight line would crawl at first and jump at the face).
        public static double FramedHeight(double fullHeight, double faceHeight, int zoom)
        {
            if (fullHeight <= 0) return fullHeight;
            if (faceHeight <= 0 || faceHeight >= fullHeight) return fullHeight;
            double t = ClampZoom(zoom) / (double)MaxZoom;
            return fullHeight * Math.Pow(faceHeight / fullHeight, t);
        }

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
            // Still on this monitor: it may hang off the edge as it was saved. From a monitor that is gone: fully on.
            bool onThisMonitor = rect.CenterX >= area.X && rect.CenterX < area.Right && rect.Y >= area.Y && rect.Y < area.Bottom;
            return onThisMonitor ? KeepMostlyInside(rect, area) : KeepInside(rect, area);
        }

        // A full-screen app (video, game, slides) on the mascot's monitor: its window covers the whole monitor.
        // A maximized window leaves the taskbar uncovered, so it does not count.
        public static bool CoversMonitor(MascotRect other, MascotRect monitor) =>
            other.Width > 0 && other.Height > 0 &&
            other.X <= monitor.X && other.Y <= monitor.Y && other.Right >= monitor.Right && other.Bottom >= monitor.Bottom;

        // Where a full-screen app is, for the mascot (2026-12-11 decision, 2026-12-15): on the mascot's monitor the
        // mascot hides as before; on another monitor (a game there) it stays and plays along. foreground is the
        // foreground window's rectangle, or null when it is the desktop, the taskbar or the mascot itself.
        // systemFullScreen is Windows' own "full-screen D3D app / presentation" state: it does not say which
        // monitor, so without a window covering another monitor it hides the mascot as before.
        public static FullScreenPlace ClassifyFullScreen(MascotRect? foreground, bool systemFullScreen, MascotRect mascotMonitor,
            System.Collections.Generic.IList<MascotRect> monitors, out int otherMonitor)
        {
            otherMonitor = -1;
            if (foreground is MascotRect window)
            {
                if (CoversMonitor(window, mascotMonitor)) return FullScreenPlace.MascotMonitor;
                if (monitors != null)
                {
                    for (int i = 0; i < monitors.Count; i++)
                    {
                        MascotRect m = monitors[i];
                        bool same = m.X == mascotMonitor.X && m.Y == mascotMonitor.Y && m.Width == mascotMonitor.Width && m.Height == mascotMonitor.Height;
                        if (!same && CoversMonitor(window, m))
                        {
                            otherMonitor = i;
                            return FullScreenPlace.OtherMonitor;
                        }
                    }
                }
            }
            return systemFullScreen ? FullScreenPlace.MascotMonitor : FullScreenPlace.None;
        }

        // Which way the character looks to watch the game, as screen directions: x = -1 left / +1 right, y = +1 up /
        // -1 down. A monitor stacked above or below (sharing at least half of the narrower width) is looked up or down
        // at; otherwise the character turns left or right.
        public static void DirectionOf(MascotRect gameMonitor, MascotRect mascotMonitor, out int x, out int y)
        {
            x = y = 0;
            int overlap = System.Math.Min(gameMonitor.Right, mascotMonitor.Right) - System.Math.Max(gameMonitor.X, mascotMonitor.X);
            int narrower = System.Math.Min(gameMonitor.Width, mascotMonitor.Width);
            long gameCentreY = (long)gameMonitor.Y * 2 + gameMonitor.Height;
            long mascotCentreY = (long)mascotMonitor.Y * 2 + mascotMonitor.Height;
            if (overlap * 2 >= narrower && gameCentreY != mascotCentreY)
            {
                y = gameCentreY < mascotCentreY ? 1 : -1;
                return;
            }
            long gameCentreX = (long)gameMonitor.X * 2 + gameMonitor.Width;
            long mascotCentreX = (long)mascotMonitor.X * 2 + mascotMonitor.Width;
            x = gameCentreX < mascotCentreX ? -1 : 1;
        }

        // Monitors in reading order (left to right, then top to bottom). Returns the index after the one containing
        // the point, wrapping around; -1 when there is no other monitor.
        public static int NextMonitor(System.Collections.Generic.IList<MascotRect> monitors, int x, int y)
        {
            if (monitors == null || monitors.Count < 2) return -1;
            var order = new System.Collections.Generic.List<int>();
            for (int i = 0; i < monitors.Count; i++) order.Add(i);
            order.Sort((a, b) => monitors[a].X != monitors[b].X ? monitors[a].X.CompareTo(monitors[b].X) : monitors[a].Y.CompareTo(monitors[b].Y));
            int current = 0;
            for (int i = 0; i < order.Count; i++)
            {
                MascotRect m = monitors[order[i]];
                if (x >= m.X && x < m.Right && y >= m.Y && y < m.Bottom) { current = i; break; }
            }
            return order[(current + 1) % order.Count];
        }

        // Moving to another monitor keeps the box at the same relative place in the work area and the same size
        // (fitted if that monitor is smaller).
        public static MascotRect MoveToArea(MascotRect box, MascotRect fromArea, MascotRect toArea)
        {
            int height = ClampHeight(box.Height, toArea);
            int width = WidthFor(height);
            double fx = fromArea.Width > box.Width ? (box.X - fromArea.X) / (double)(fromArea.Width - box.Width) : 1.0;
            double fy = fromArea.Height > box.Height ? (box.Y - fromArea.Y) / (double)(fromArea.Height - box.Height) : 1.0;
            fx = Math.Max(0, Math.Min(1, fx));
            fy = Math.Max(0, Math.Min(1, fy));
            int x = toArea.X + (int)Math.Round(fx * Math.Max(0, toArea.Width - width));
            int y = toArea.Y + (int)Math.Round(fy * Math.Max(0, toArea.Height - height));
            return KeepInside(new MascotRect(x, y, width, height), toArea);
        }

        // Sitting on an edge: dropping the character with its hips this close to the top edge of a window or the
        // taskbar makes it sit there.
        public const int SeatSnapDistance = 48;

        // Sit only when the hips are drawn inside the box (0 = top, 1 = bottom). Zoomed toward the face the hips are
        // below the box, and sitting there moved the box up and down (the "shaking" seen on 2026-12-11).
        public static bool HipsVisible(float hipsFromTop) => hipsFromTop >= 0f && hipsFromTop <= 1f;

        // While the sitting pose settles the hips are kept on the edge; after that the box moves only when the edge moves.
        public const float SeatSettleSeconds = 1.2f;

        // Swaying parts (hair, ribbons: spring bone chains) may swing their whole length to the side from the root.
        // Upward they rarely go that far, so only part of the length is added above (the box changes less up there).
        public const float SwingUpShare = 0.35f;

        public static float SwingSide(float rootSide, float chainLength) => Math.Abs(rootSide) + chainLength;

        public static float SwingTop(float rootY, float chainLength) => rootY + chainLength * SwingUpShare;

        // The chain can reach into the framed height (bottom..top) at all.
        public static bool SwingInFrame(float rootY, float chainLength, float frameBottom, float frameTop) =>
            rootY + chainLength >= frameBottom && rootY - chainLength <= frameTop;

        // Finds the edge to sit on for hips at (x, y). windowsTopDown: visible windows from the top of the z-order
        // down; a window's top edge counts only where no window above it covers it, and not at the top of the
        // monitor (a maximized window). The taskbar counts when it is at the bottom of the monitor.
        // Returns the window index, TaskbarSeat for the taskbar, or NoSeat.
        public const int NoSeat = -1;
        public const int TaskbarSeat = -2;

        public static int FindSeatEdge(int x, int y, System.Collections.Generic.IList<MascotRect> windowsTopDown,
            MascotRect monitor, MascotRect workArea, out int edgeY)
        {
            edgeY = 0;
            int best = NoSeat;
            int bestDistance = SeatSnapDistance + 1;
            if (workArea.Bottom < monitor.Bottom)
            {
                int d = Math.Abs(workArea.Bottom - y);
                if (d < bestDistance && x >= monitor.X && x < monitor.Right) { best = TaskbarSeat; bestDistance = d; edgeY = workArea.Bottom; }
            }
            if (windowsTopDown == null) return best;
            for (int i = 0; i < windowsTopDown.Count; i++)
            {
                MascotRect w = windowsTopDown[i];
                if (x < w.X || x >= w.Right || w.Y <= monitor.Y + 4 || w.Y >= workArea.Bottom) continue;
                int d = Math.Abs(w.Y - y);
                if (d >= bestDistance) continue;
                bool covered = false;
                for (int j = 0; j < i && !covered; j++)
                {
                    MascotRect above = windowsTopDown[j];
                    covered = x >= above.X && x < above.Right && w.Y + 4 >= above.Y && w.Y + 4 < above.Bottom;
                }
                if (covered) continue;
                best = i;
                bestDistance = d;
                edgeY = w.Y;
            }
            return best;
        }

        // Falling asleep: no keyboard or mouse input for this long.
        public const double DefaultSleepAfterSeconds = 300;

        public static bool ShouldSleep(double idleSeconds, double sleepAfterSeconds, bool busy) =>
            !busy && sleepAfterSeconds > 0 && idleSeconds >= sleepAfterSeconds;

        // A press becomes a drag once the cursor moves this far (physical pixels).
        public const int DragThreshold = 4;
        public const float ClickMaxSeconds = 0.5f;

        public static bool IsDrag(int dx, int dy) => dx * dx + dy * dy >= DragThreshold * DragThreshold;
    }
}
