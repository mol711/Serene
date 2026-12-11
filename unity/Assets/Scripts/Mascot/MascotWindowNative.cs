#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Serene.Mascot;

// Win32 calls for the mascot window: borderless, covering the monitor, per-pixel transparent (DWM), topmost,
// click-through where nothing is drawn, and the mouse wheel.
// Per-pixel transparency needs Direct3D 11 without the flip-model swapchain (Serene passes -force-d3d11).
internal static class MascotWindowNative
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int GWLP_WNDPROC = -4;

    private const long WS_POPUP = 0x80000000L;
    private const long WS_VISIBLE = 0x10000000L;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_LAYERED = 0x00080000L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint LWA_ALPHA = 0x2;
    private const uint WM_MOUSEWHEEL = 0x020A;
    private const int VK_LBUTTON = 0x01;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int command);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern IntPtr CallWindowProc(IntPtr previous, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS margins);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmEnableBlurBehindWindow(IntPtr hWnd, ref DWM_BLURBEHIND blur);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr hWnd, string name, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint Size; public uint Time; }
    private const int DWMWA_CLOAKED = 14;
    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data);

    private const uint WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_NOREPEAT = 0x4000;
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const int QUNS_PRESENTATION_MODE = 4;
    public const int MoveMonitorHotKeyId = 0x5301;
    // Ctrl + Alt + M: move the character to the next monitor.
    public const uint MoveMonitorKey = 0x4D;
    public const string HiddenProp = "Serene.Mascot.Hidden";
    private static int hotKeyPresses;

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_BLURBEHIND
    {
        public uint Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Enable;
        public IntPtr Region;
        [MarshalAs(UnmanagedType.Bool)] public bool TransitionOnMaximized;
    }

    private const int DWMWA_NCRENDERING_POLICY = 2;
    private const int DWMNCRP_DISABLED = 1;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_DONOTROUND = 1;
    private const uint DWM_BB_ENABLE = 0x1;
    private const uint DWM_BB_BLURREGION = 0x2;

    // Read by Serene (the speech bubble) with GetProp: where the character is drawn, in screen pixels.
    public const string BoxPropX = "Serene.Mascot.X";
    public const string BoxPropY = "Serene.Mascot.Y";
    public const string BoxPropWidth = "Serene.Mascot.Width";
    public const string BoxPropHeight = "Serene.Mascot.Height";

    private static IntPtr previousWndProc;
    private static WndProc wndProcDelegate; // kept alive while the window is subclassed
    private static int wheelDelta;
    private static int zoomDelta;
    private const long MK_CONTROL = 0x0008;

    public static IntPtr FindOwnWindow()
    {
        uint pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        IntPtr found = IntPtr.Zero;
        var name = new StringBuilder(64);
        EnumWindows((hWnd, _) =>
        {
            GetWindowThreadProcessId(hWnd, out uint owner);
            if (owner != pid || !IsWindowVisible(hWnd)) return true;
            name.Length = 0;
            GetClassName(hWnd, name, name.Capacity);
            if (name.ToString() != "UnityWndClass") return true;
            found = hWnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static void MakeMascotWindow(IntPtr hWnd, MascotRect rect)
    {
        // Hidden while the extended styles change, so the taskbar drops the button (tool window).
        ShowWindow(hWnd, SW_HIDE);
        SetWindowLongPtr(hWnd, GWL_STYLE, new IntPtr(WS_POPUP | WS_VISIBLE));
        long ex = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
        ex = (ex | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(hWnd, GWL_EXSTYLE, new IntPtr(ex));
        // Fully opaque layer: the per-pixel alpha comes from DWM below. The layer is needed for click-through.
        SetLayeredWindowAttributes(hWnd, 0, 255, LWA_ALPHA);
        // Windows 11 would round the corners and draw a shadow and frame material around a popup.
        int policy = DWMNCRP_DISABLED;
        DwmSetWindowAttribute(hWnd, DWMWA_NCRENDERING_POLICY, ref policy, sizeof(int));
        int corner = DWMWCP_DONOTROUND;
        DwmSetWindowAttribute(hWnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hWnd, ref margins);
        // Blur-behind with an empty region: DWM uses the per-pixel alpha without blurring anything.
        IntPtr empty = CreateRectRgn(0, 0, -1, -1);
        var blur = new DWM_BLURBEHIND { Flags = DWM_BB_ENABLE | DWM_BB_BLURREGION, Enable = true, Region = empty };
        DwmEnableBlurBehindWindow(hWnd, ref blur);
        DeleteObject(empty);
        SetWindowPos(hWnd, HWND_TOPMOST, rect.X, rect.Y, rect.Width, rect.Height,
            SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        ShowWindow(hWnd, SW_SHOWNOACTIVATE);
        Subclass(hWnd);
    }

    public static void SetClickThrough(IntPtr hWnd, bool clickThrough)
    {
        long ex = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
        long next = clickThrough ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        if (next != ex) SetWindowLongPtr(hWnd, GWL_EXSTYLE, new IntPtr(next));
    }

    // Another topmost window (or Explorer restarting) can push us down; restore without stealing focus.
    public static void KeepTopmost(IntPtr hWnd)
    {
        long ex = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_TOPMOST) == 0)
            SetWindowPos(hWnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static void Place(IntPtr hWnd, MascotRect rect, bool resize)
    {
        uint flags = SWP_NOACTIVATE | (resize ? 0u : SWP_NOSIZE);
        SetWindowPos(hWnd, HWND_TOPMOST, rect.X, rect.Y, rect.Width, rect.Height, flags);
    }

    public static MascotRect GetRect(IntPtr hWnd)
    {
        GetWindowRect(hWnd, out RECT r);
        return new MascotRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    public static void GetCursor(out int x, out int y)
    {
        GetCursorPos(out POINT p);
        x = p.X;
        y = p.Y;
    }

    public static bool IsLeftButtonDown() => (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;

    private const int VK_CONTROL = 0x11;
    public static bool IsControlDown() => (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;

    // The monitor nearest to the point: its whole rectangle and its work area (without the taskbar).
    public static void MonitorAt(int x, int y, out MascotRect monitorRect, out MascotRect workArea)
    {
        IntPtr monitor = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            monitorRect = workArea = new MascotRect(0, 0, 1280, 720);
            return;
        }
        RECT m = info.Monitor, w = info.Work;
        monitorRect = new MascotRect(m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top);
        workArea = new MascotRect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top);
    }

    public static void PublishBox(IntPtr hWnd, MascotRect box)
    {
        SetProp(hWnd, BoxPropX, new IntPtr(box.X));
        SetProp(hWnd, BoxPropY, new IntPtr(box.Y));
        SetProp(hWnd, BoxPropWidth, new IntPtr(box.Width));
        SetProp(hWnd, BoxPropHeight, new IntPtr(box.Height));
    }

    // True while another app fills the mascot's monitor (full-screen video, game, slides). The desktop itself,
    // the taskbar and the mascot window do not count.
    public static bool FullScreenAppOn(IntPtr own, MascotRect monitor)
    {
        if (SHQueryUserNotificationState(out int state) == 0 &&
            (state == QUNS_RUNNING_D3D_FULL_SCREEN || state == QUNS_PRESENTATION_MODE)) return true;
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == own) return false;
        var name = new StringBuilder(64);
        GetClassName(foreground, name, name.Capacity);
        switch (name.ToString())
        {
            case "Progman":
            case "WorkerW":
            case "Shell_TrayWnd":
            case "Shell_SecondaryTrayWnd":
                return false;
        }
        return MascotWindowLayout.CoversMonitor(GetRect(foreground), monitor);
    }

    // Hidden = fully transparent layer and click-through; the bubble reads the property and hides too.
    public static void SetHidden(IntPtr hWnd, bool hidden)
    {
        SetLayeredWindowAttributes(hWnd, 0, hidden ? (byte)0 : (byte)255, LWA_ALPHA);
        SetProp(hWnd, HiddenProp, new IntPtr(hidden ? 1 : 0));
    }

    public static System.Collections.Generic.List<MascotRect> Monitors()
    {
        var list = new System.Collections.Generic.List<MascotRect>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr hdc, ref RECT r, IntPtr data) =>
        {
            list.Add(new MascotRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // Windows a character could sit on, top of the z-order first: visible, not minimized or cloaked (other virtual
    // desktops, suspended apps), not tool windows (the bubble, palettes), not the desktop or taskbar, not our own.
    public static void SeatableWindows(IntPtr own, System.Collections.Generic.List<IntPtr> handles,
        System.Collections.Generic.List<MascotRect> rects)
    {
        handles.Clear();
        rects.Clear();
        var name = new StringBuilder(64);
        EnumWindows((hWnd, _) =>
        {
            if (hWnd == own || !IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;
            if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            long ex = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_TOOLWINDOW) != 0 || (ex & WS_EX_NOACTIVATE) != 0) return true;
            name.Length = 0;
            GetClassName(hWnd, name, name.Capacity);
            string cls = name.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return true;
            MascotRect r = GetRect(hWnd);
            if (r.Width < 120 || r.Height < 60) return true;
            handles.Add(hWnd);
            rects.Add(r);
            return true;
        }, IntPtr.Zero);
    }

    // Still there and where: false when closed, hidden or minimized.
    public static bool TryGetSeatWindow(IntPtr hWnd, out MascotRect rect)
    {
        rect = default;
        if (hWnd == IntPtr.Zero || !IsWindowVisible(hWnd) || IsIconic(hWnd)) return false;
        rect = GetRect(hWnd);
        return rect.Width > 0;
    }

    public static double IdleSeconds()
    {
        var info = new LASTINPUTINFO { Size = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return 0;
        return unchecked((uint)Environment.TickCount - info.Time) / 1000.0;
    }

    public static bool RegisterMoveMonitorHotKey(IntPtr hWnd) =>
        RegisterHotKey(hWnd, MoveMonitorHotKeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, MoveMonitorKey);

    public static int TakeHotKeyPresses() => Interlocked.Exchange(ref hotKeyPresses, 0);

    // Wheel notches received since the last call (the window gets wheel input while the cursor is on the character).
    public static int TakeWheelDelta() => Interlocked.Exchange(ref wheelDelta, 0);

    // Wheel notches with Ctrl held (framing: closer / farther).
    public static int TakeZoomDelta() => Interlocked.Exchange(ref zoomDelta, 0);

    private static void Subclass(IntPtr hWnd)
    {
        if (previousWndProc != IntPtr.Zero) return;
        wndProcDelegate = HookedWndProc;
        previousWndProc = SetWindowLongPtr(hWnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(wndProcDelegate));
    }

    public static void Unsubclass(IntPtr hWnd)
    {
        if (previousWndProc == IntPtr.Zero) return;
        UnregisterHotKey(hWnd, MoveMonitorHotKeyId);
        SetWindowLongPtr(hWnd, GWLP_WNDPROC, previousWndProc);
        previousWndProc = IntPtr.Zero;
    }

    [AOT.MonoPInvokeCallback(typeof(WndProc))]
    private static IntPtr HookedWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_HOTKEY && wParam.ToInt64() == MoveMonitorHotKeyId)
        {
            Interlocked.Increment(ref hotKeyPresses);
            return IntPtr.Zero;
        }
        if (msg == WM_MOUSEWHEEL)
        {
            short delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
            bool control = (wParam.ToInt64() & MK_CONTROL) != 0;
            if (control) Interlocked.Add(ref zoomDelta, delta);
            else Interlocked.Add(ref wheelDelta, delta);
        }
        return CallWindowProc(previousWndProc, hWnd, msg, wParam, lParam);
    }
}
#endif
