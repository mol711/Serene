#nullable enable
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Serene.Desktop;

// A small borderless transparent window with Serene's round icons (ticket F2-4): power and settings at the top
// left, chat at the bottom right, on the wallpaper or next to the mascot. It never takes the focus and is not in
// the taskbar or Alt+Tab (tool window). Serene's own windows do not count as "a window over the wallpaper" in the
// renderer, and tool windows are not seats for the mascot, so the icons change neither.
internal sealed class DesktopIconWindow : DesktopOverlayWindow
{
    private readonly StackPanel panel;

    public DesktopIconWindow(string title, Orientation orientation, params Button[] buttons)
    {
        Title = title;
        panel = new StackPanel { Orientation = orientation, Margin = new Thickness(4) };
        foreach (Button button in buttons)
        {
            button.Margin = new Thickness(4);
            button.Focusable = false;
            panel.Children.Add(button);
        }
        Content = panel;
    }

    // Windows keeps a window at least about 136 px wide: keep the icons at the anchored side of it.
    protected override void OnAnchoring(Anchor anchor) =>
        panel.HorizontalAlignment = anchor == Anchor.TopLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
}

// The base of Serene's small borderless windows on the 3D (desktop icons, the pomodoro panel): transparent, never
// takes the focus, not in the taskbar or Alt+Tab, placed by a corner in screen pixels either just above the desktop
// (wallpaper) or above every window (mascot).
internal abstract class DesktopOverlayWindow : Window
{
    public enum Anchor
    {
        TopLeft,
        TopRight,
        BottomRight
    }

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint GW_HWNDPREV = 3;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_BOTTOM = new(1);

    private IntPtr hwnd;

    protected DesktopOverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            if (TryGetWindowLong(hwnd, GWL_EXSTYLE, out long ex))
            {
                ex = (ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW;
                SetWindowLongValue(hwnd, GWL_EXSTYLE, new IntPtr(ex));
            }
        };
    }

    // Before the window is placed by this corner.
    protected virtual void OnAnchoring(Anchor anchor)
    {
    }

    // x, y: the corner in screen pixels (physical) that the window's own corner of the same name goes to; the
    // window stays inside the work area of the monitor there. topmost: above every window (mascot); otherwise just
    // above the desktop (wallpaper), so ordinary windows cover it.
    public void ShowAt(int x, int y, Anchor anchor, bool topmost)
    {
        OnAnchoring(anchor);
        if (!IsVisible)
        {
            Topmost = topmost;
            Show();
        }
        else if (Topmost != topmost)
        {
            Topmost = topmost;
        }
        if (hwnd == IntPtr.Zero) return;
        // Twice: moving to a monitor with another scale resizes the window, which moves a bottom-right anchor.
        for (int i = 0; i < 2; i++)
        {
            if (!GetWindowRect(hwnd, out RECT r)) return;
            int width = r.Right - r.Left, height = r.Bottom - r.Top;
            int left = anchor == Anchor.TopLeft ? x : x - width;
            int top = anchor == Anchor.BottomRight ? y - height : y;
            RECT area = WorkAreaAt(x, y);
            left = Math.Max(area.Left, Math.Min(left, area.Right - width));
            top = Math.Max(area.Top, Math.Min(top, area.Bottom - height));
            IntPtr insertAfter = topmost ? HWND_TOPMOST : JustAboveDesktop();
            uint flags = SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW | (insertAfter == IntPtr.Zero ? SWP_NOZORDER : 0);
            SetWindowPos(hwnd, insertAfter, left, top, 0, 0, flags);
            if (!GetWindowRect(hwnd, out RECT after) || after.Right - after.Left == width && after.Bottom - after.Top == height) return;
        }
    }

    // The work area (without the taskbar) of the primary monitor, in screen pixels.
    public static void PrimaryWorkArea(out int left, out int top, out int right, out int bottom)
    {
        RECT area = WorkAreaAt(0, 0);
        left = area.Left;
        top = area.Top;
        right = area.Right;
        bottom = area.Bottom;
    }

    // The work area of the monitor the wallpaper is on (room.wallpaperMonitor, contract 1.10).
    public static void WorkAreaOf(int monitorX, int monitorY, int monitorWidth, int monitorHeight,
        out int left, out int top, out int right, out int bottom)
    {
        RECT area = WorkAreaAt(monitorX + monitorWidth / 2, monitorY + monitorHeight / 2);
        left = area.Left;
        top = area.Top;
        right = area.Right;
        bottom = area.Bottom;
    }

    // The work area of the monitor nearest to a point in screen pixels.
    public static void WorkAreaAround(int x, int y, out int left, out int top, out int right, out int bottom)
    {
        RECT area = WorkAreaAt(x, y);
        left = area.Left;
        top = area.Top;
        right = area.Right;
        bottom = area.Bottom;
    }

    private static RECT WorkAreaAt(int x, int y)
    {
        IntPtr monitor = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfo(monitor, ref info) ? info.Work : new RECT { Left = x, Top = y, Right = x + 1, Bottom = y + 1 };
    }

    // Just above the desktop (Progman, which holds the wallpaper renderer): insert after the window above it.
    private IntPtr JustAboveDesktop()
    {
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return HWND_BOTTOM;
        IntPtr above = GetWindow(progman, GW_HWNDPREV);
        if (above == hwnd) return IntPtr.Zero; // already there
        return above == IntPtr.Zero ? HWND_BOTTOM : above;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
    }

    private static bool TryGetWindowLong(IntPtr hWnd, int index, out long value)
    {
        Marshal.SetLastPInvokeError(0);
        IntPtr raw = IntPtr.Size == 8 ? GetWindowLongPtrW(hWnd, index) : GetWindowLongW(hWnd, index);
        if (raw == IntPtr.Zero && Marshal.GetLastPInvokeError() != 0)
        {
            value = 0;
            return false;
        }
        value = raw.ToInt64();
        return true;
    }

    private static void SetWindowLongValue(IntPtr hWnd, int index, IntPtr value)
    {
        if (IntPtr.Size == 8) SetWindowLongPtrW(hWnd, index, value);
        else SetWindowLongW(hWnd, index, value);
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetWindowLongW(IntPtr hWnd, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowLongW(IntPtr hWnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string? windowName);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint command);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
}
