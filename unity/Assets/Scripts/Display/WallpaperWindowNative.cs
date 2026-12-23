#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Serene.Mascot;

namespace Serene.Display
{
    // Win32 calls of the display modes, apart from the mascot window (MascotWindowNative).
    // Wallpaper: the player window becomes a layered child of the desktop window (Progman), above the icons.
    // Windows 11 24H2 and later draw nothing of a window placed below the icon layer (checked on two PCs, 2026-12-11
    // and 12-14), so the room covers the icons, as Lively did.
    internal static class WallpaperWindowNative
    {
        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const long WS_CHILD = 0x40000000L;
        private const long WS_POPUP = 0x80000000L;
        private const long WS_VISIBLE = 0x10000000L;
        private const long WS_EX_LAYERED = 0x00080000L;
        private const long WS_EX_TOOLWINDOW = 0x00000080L;
        private const long WS_EX_NOACTIVATE = 0x08000000L;
        private const long WS_EX_APPWINDOW = 0x00040000L;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private static readonly IntPtr HWND_TOP = IntPtr.Zero;
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint LWA_ALPHA = 0x2;
        private const uint SMTO_NORMAL = 0x0;
        // Undocumented but long used by wallpaper apps: asks Explorer to create the wallpaper layer (WorkerW).
        private const uint SpawnWorkerW = 0x052C;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const int DWMWA_CLOAKED = 14;
        private const uint MONITOR_DEFAULTTOPRIMARY = 1;
        private const uint GW_HWNDPREV = 3;

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int Size; public RECT Monitor; public RECT Work; public uint Flags; }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string windowName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string windowName);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hWnd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hWnd, ref POINT point);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint command);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT point, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

        // The player window as Unity made it (style, extended style), read once before any mode changes it.
        private static bool originalSaved;
        private static long originalStyle;
        private static long originalExStyle;

        public static void SaveOriginalStyle(IntPtr hWnd)
        {
            if (originalSaved || hWnd == IntPtr.Zero) return;
            originalStyle = GetWindowLongPtr(hWnd, GWL_STYLE).ToInt64();
            originalExStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
            originalSaved = true;
        }

        public static MascotRect GetRect(IntPtr hWnd)
        {
            GetWindowRect(hWnd, out RECT r);
            return new MascotRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }

        public static void PrimaryMonitor(out MascotRect monitor, out MascotRect workArea)
        {
            IntPtr handle = MonitorFromPoint(new POINT(), MONITOR_DEFAULTTOPRIMARY);
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(handle, ref info))
            {
                monitor = workArea = new MascotRect(0, 0, 1920, 1080);
                return;
            }
            monitor = new MascotRect(info.Monitor.Left, info.Monitor.Top,
                info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top);
            workArea = new MascotRect(info.Work.Left, info.Work.Top,
                info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
        }

        // The window that holds the desktop icons: Progman on 24H2 and later; older Windows put the icons in a
        // top-level WorkerW. The room goes on top of the icons in the same parent.
        private static IntPtr IconParent()
        {
            IntPtr progman = FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return IntPtr.Zero;
            SendMessageTimeout(progman, SpawnWorkerW, new IntPtr(0xD), new IntPtr(1), SMTO_NORMAL, 1000, out _);
            if (FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return progman;
            IntPtr found = IntPtr.Zero;
            EnumWindows((top, _) =>
            {
                if (FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero) return true;
                found = top;
                return false;
            }, IntPtr.Zero);
            return found != IntPtr.Zero ? found : progman;
        }

        public static bool IsEmbedded(IntPtr hWnd) => hWnd != IntPtr.Zero && GetParent(hWnd) != IntPtr.Zero &&
            (GetWindowLongPtr(hWnd, GWL_STYLE).ToInt64() & WS_CHILD) != 0;

        // Puts the player window on the desktop over the given monitor, above the icons. False when Explorer's
        // desktop window is not there (Explorer not running).
        public static bool Embed(IntPtr hWnd, MascotRect monitor)
        {
            SaveOriginalStyle(hWnd);
            IntPtr parent = IconParent();
            if (parent == IntPtr.Zero) return false;
            SetWindowLongPtr(hWnd, GWL_STYLE, new IntPtr(WS_CHILD | WS_VISIBLE));
            long ex = (originalExStyle | WS_EX_LAYERED | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW;
            SetWindowLongPtr(hWnd, GWL_EXSTYLE, new IntPtr(ex));
            // A child of Progman is composed only when layered (Progman has WS_EX_NOREDIRECTIONBITMAP).
            SetLayeredWindowAttributes(hWnd, 0, 255, LWA_ALPHA);
            SetParent(hWnd, parent);
            var origin = new POINT { X = monitor.X, Y = monitor.Y };
            ScreenToClient(parent, ref origin);
            SetWindowPos(hWnd, HWND_TOP, origin.X, origin.Y, monitor.Width, monitor.Height,
                SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
            return true;
        }

        // Keeps the room above the icons (Explorer may reorder its children, for example after a refresh).
        // Returns false when the window lost its parent (Explorer restarted): embed again.
        public static bool KeepOnTop(IntPtr hWnd)
        {
            IntPtr parent = GetParent(hWnd);
            if (parent == IntPtr.Zero || !IsWindow(parent)) return false;
            if (GetWindow(hWnd, GW_HWNDPREV) != IntPtr.Zero)
                SetWindowPos(hWnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            return true;
        }

        // Back to a top-level window with Unity's own style, at the given place (the room window, or the mascot's
        // monitor before MascotWindowNative turns it into the mascot window).
        public static void Release(IntPtr hWnd, MascotRect rect, bool showFrame)
        {
            SaveOriginalStyle(hWnd);
            if (GetParent(hWnd) != IntPtr.Zero) SetParent(hWnd, IntPtr.Zero);
            long style = showFrame ? originalStyle : (WS_POPUP | WS_VISIBLE);
            SetWindowLongPtr(hWnd, GWL_STYLE, new IntPtr(style | WS_VISIBLE));
            SetWindowLongPtr(hWnd, GWL_EXSTYLE, new IntPtr(originalExStyle));
            SetWindowPos(hWnd, HWND_NOTOPMOST, rect.X, rect.Y, rect.Width, rect.Height,
                SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        }

        // Is a window of another app shown over the given monitor? Not counted: hidden, minimized and cloaked windows
        // (other virtual desktops), tool windows and windows that never take focus (the speech bubble, palettes),
        // the desktop, the taskbar, the Start menu and other shell surfaces, Serene's own windows (this renderer and
        // the Serene app: its chat and settings windows are used to change the display itself).
        public static bool OtherWindowOver(MascotRect monitor)
        {
            uint own = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            var name = new StringBuilder(128);
            bool found = false;
            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;
                if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
                long ex = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
                if ((ex & WS_EX_TOOLWINDOW) != 0 || (ex & WS_EX_NOACTIVATE) != 0) return true;
                name.Length = 0;
                GetClassName(hWnd, name, name.Capacity);
                if (IsShellClass(name.ToString())) return true;
                if (!DisplayModePolicy.CoversPart(GetRect(hWnd), monitor)) return true;
                GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid == own || IsSereneApp(pid)) return true;
                found = true;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        private static bool IsShellClass(string cls)
        {
            switch (cls)
            {
                case "Progman":
                case "WorkerW":
                case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd":
                case "Windows.UI.Core.CoreWindow":
                case "XamlExplorerHostIslandWindow":
                case "TopLevelWindowForOverflowXamlIsland":
                case "NotifyIconOverflowWindow":
                case "ForegroundStaging":
                case "MultitaskingViewFrame":
                    return true;
                default:
                    return false;
            }
        }

        private const string SereneAppExe = "Serene.App.exe";
        private static readonly long SereneAppCacheTtlTicks = Stopwatch.Frequency * 5L;
        private static readonly Dictionary<uint, (bool IsSerene, long Timestamp)> sereneApp =
            new Dictionary<uint, (bool, long)>();

        private static bool IsSereneApp(uint pid)
        {
            long now = Stopwatch.GetTimestamp();
            if (sereneApp.TryGetValue(pid, out (bool IsSerene, long Timestamp) cached) &&
                now - cached.Timestamp < SereneAppCacheTtlTicks)
            {
                return cached.IsSerene;
            }
            bool result = false;
            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process != IntPtr.Zero)
            {
                var path = new StringBuilder(1024);
                int size = path.Capacity;
                if (QueryFullProcessImageName(process, 0, path, ref size))
                    result = path.ToString().EndsWith("\\" + SereneAppExe, StringComparison.OrdinalIgnoreCase);
                CloseHandle(process);
            }
            // Process ids are reused; the cache only lives for a while.
            if (sereneApp.Count > 256) sereneApp.Clear();
            sereneApp[pid] = (result, now);
            return result;
        }

        // Pointer on the shown room (room.touched, WallpaperTouch; the character box for Serene's speech bubble).
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        private const int VK_LBUTTON = 0x01;

        public static bool IsLeftButtonDown() => (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;

        // The cursor in screen pixels, and whether the window under it is hWnd itself (nothing else is in front).
        public static bool CursorOver(IntPtr hWnd, out int screenX, out int screenY)
        {
            screenX = screenY = 0;
            if (hWnd == IntPtr.Zero || !GetCursorPos(out POINT p)) return false;
            screenX = p.X;
            screenY = p.Y;
            return WindowFromPoint(p) == hWnd;
        }

        // A screen point in the window's client area, top-left origin (physical pixels), and the client size.
        public static bool ScreenToClientPoint(IntPtr hWnd, int screenX, int screenY, out int x, out int y, out int width, out int height)
        {
            x = y = width = height = 0;
            var p = new POINT { X = screenX, Y = screenY };
            if (!ScreenToClient(hWnd, ref p) || !GetClientRect(hWnd, out RECT r)) return false;
            x = p.X;
            y = p.Y;
            width = r.Right - r.Left;
            height = r.Bottom - r.Top;
            return width > 0 && height > 0;
        }

        public static bool ClientToScreenPoint(IntPtr hWnd, int x, int y, out int screenX, out int screenY)
        {
            var p = new POINT { X = x, Y = y };
            bool ok = ClientToScreen(hWnd, ref p);
            screenX = p.X;
            screenY = p.Y;
            return ok;
        }

        public static bool ClientSize(IntPtr hWnd, out int width, out int height)
        {
            width = height = 0;
            if (!GetClientRect(hWnd, out RECT r)) return false;
            width = r.Right - r.Left;
            height = r.Bottom - r.Top;
            return width > 0 && height > 0;
        }
    }
}
#endif
