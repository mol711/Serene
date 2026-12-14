#nullable disable
using System;
using Serene.Mascot;

namespace Serene.Display
{
    // Rules of the hybrid display (no Unity types, so the desktop tests check them):
    // the wallpaper draws the room above the desktop icons; when another window comes over it, the character leaves
    // the wallpaper and becomes the mascot (when the user allows the automatic switch). When the desktop is clear
    // again, the wallpaper comes back. A mode the user chose by hand (room, mascot) is never changed automatically.
    public static class DisplayModePolicy
    {
        // Smallest part of a window on the wallpaper monitor that counts as "a window over the wallpaper"
        // (a strip of a window on the next monitor does not).
        public const int MinCoverWidth = 120;
        public const int MinCoverHeight = 60;

        public static DisplayMode Effective(DisplayMode requested, bool autoMascot, bool covered) =>
            requested == DisplayMode.Wallpaper && autoMascot && covered ? DisplayMode.Mascot : requested;

        // Only the wallpaper with the automatic switch needs to watch the other windows.
        public static bool WatchesWindows(DisplayMode requested, bool autoMascot) =>
            requested == DisplayMode.Wallpaper && autoMascot;

        public static bool CoversPart(MascotRect window, MascotRect monitor)
        {
            int width = Math.Min(window.Right, monitor.Right) - Math.Max(window.X, monitor.X);
            int height = Math.Min(window.Bottom, monitor.Bottom) - Math.Max(window.Y, monitor.Y);
            return width >= MinCoverWidth && height >= MinCoverHeight;
        }
    }

    // Debounce of "a window is over the wallpaper": a window that flashes up for a moment (a dialog that closes at
    // once, the window switcher) does not switch the mode. Leaving the wallpaper is quick, coming back waits longer
    // so that closing one window and opening the next does not bounce the character in and out.
    public sealed class CoverDebounce
    {
        public const double CoverSeconds = 0.6;
        public const double ClearSeconds = 1.5;

        private bool stable;
        private bool pending;
        private double pendingSince;

        public bool Covered => stable;

        // raw: what the window check sees now. Returns the debounced value.
        public bool Update(bool raw, double now)
        {
            if (raw == stable)
            {
                pending = false;
                return stable;
            }
            if (!pending)
            {
                pending = true;
                pendingSince = now;
            }
            double hold = raw ? CoverSeconds : ClearSeconds;
            if (now - pendingSince >= hold)
            {
                stable = raw;
                pending = false;
            }
            return stable;
        }

        // A new request (the user chose a mode) starts from the current window state without waiting.
        public void Reset(bool covered)
        {
            stable = covered;
            pending = false;
        }
    }
}
