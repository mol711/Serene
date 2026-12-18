#nullable enable
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Serene.Desktop;

// Speech bubble next to the character. Transparent, never takes focus, and clicks go through it. It follows the
// character box while visible. The full reply stays in the chat window. In mascot mode it is topmost like the mascot;
// in the room window and the wallpaper (greetings, "じゃあね", the timers) it is an ordinary window, so it does not stay
// in front of the user's apps.
internal sealed class MascotBubbleWindow : Window
{
    public const int MaxCharacters = 140;
    private static readonly TimeSpan FollowInterval = TimeSpan.FromMilliseconds(100);

    private readonly Func<IntPtr> mascotWindow;
    private readonly TextBlock text;
    private readonly DispatcherTimer followTimer;
    private readonly DispatcherTimer hideTimer;
    private IntPtr hwnd;
    private bool topmost = true;

    public MascotBubbleWindow(Func<IntPtr> mascotWindow)
    {
        this.mascotWindow = mascotWindow;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;

        text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 280,
            FontSize = 14,
            LineHeight = 21,
            Foreground = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22))
        };
        var bubble = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD6, 0xD6, 0xD6)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 10, 14, 10),
            Child = text,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Opacity = 0.18 }
        };
        Content = new Border { Padding = new Thickness(8), Child = bubble };

        followTimer = new DispatcherTimer { Interval = FollowInterval };
        followTimer.Tick += (_, _) => Follow();
        hideTimer = new DispatcherTimer();
        hideTimer.Tick += (_, _) => HideBubble();
        SizeChanged += (_, _) => Follow();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        hwnd = new WindowInteropHelper(this).Handle;
        if (TryGetWindowLong(hwnd, GWL_EXSTYLE, out long ex))
            SetWindowLongValue(hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
    }

    // duration null: stays until replaced or hidden (the "thinking" bubble).
    public void ShowText(string message, TimeSpan? duration, bool topmost = true)
    {
        this.topmost = topmost;
        Topmost = topmost;
        string shown = message.Length > MaxCharacters ? message[..MaxCharacters] + "…" : message;
        text.Text = shown;
        hideTimer.Stop();
        if (duration is TimeSpan d)
        {
            hideTimer.Interval = d;
            hideTimer.Start();
        }
        if (!IsVisible) Show();
        followTimer.Start();
        Follow();
    }

    public void HideBubble()
    {
        hideTimer.Stop();
        followTimer.Stop();
        if (IsVisible) Hide();
    }

    private void Follow()
    {
        if (hwnd == IntPtr.Zero || !IsVisible) return;
        IntPtr target = mascotWindow();
        // Hidden while a full-screen app is in front (MascotWindowNative.SetHidden): the bubble goes too.
        if (target == IntPtr.Zero || GetProp(target, "Serene.Mascot.Hidden") != IntPtr.Zero ||
            !TryGetCharacterBox(target, out PixelRect mascot))
        {
            HideBubble();
            return;
        }
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        int width = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        PixelRect place = MascotBubblePlacement.Place(mascot, width, height, WorkAreaOf(target));
        // Physical pixels; in mascot mode topmost again so the bubble stays above the (also topmost) mascot.
        if (topmost) SetWindowPos(hwnd, HWND_TOPMOST, place.X, place.Y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        else SetWindowPos(hwnd, IntPtr.Zero, place.X, place.Y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
    }

    // The renderer's window covers the monitor; it publishes where the character is drawn as window properties
    // (MascotWindowNative.PublishBox in Unity). An older renderer without them: the window itself.
    private static bool TryGetCharacterBox(IntPtr window, out PixelRect box)
    {
        IntPtr width = GetProp(window, "Serene.Mascot.Width");
        IntPtr height = GetProp(window, "Serene.Mascot.Height");
        if (width != IntPtr.Zero && height != IntPtr.Zero)
        {
            box = new PixelRect((int)GetProp(window, "Serene.Mascot.X").ToInt64(), (int)GetProp(window, "Serene.Mascot.Y").ToInt64(),
                (int)width.ToInt64(), (int)height.ToInt64());
            return true;
        }
        if (!GetWindowRect(window, out RECT r))
        {
            box = default;
            return false;
        }
        box = new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return true;
    }

    private static PixelRect WorkAreaOf(IntPtr window)
    {
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        IntPtr monitor = MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST);
        if (!GetMonitorInfo(monitor, ref info)) return new PixelRect(0, 0, 1920, 1080);
        RECT w = info.Work;
        return new PixelRect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top);
    }

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x20;
    private const long WS_EX_TOOLWINDOW = 0x80;
    private const long WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOSIZE = 0x1;
    private const uint SWP_NOACTIVATE = 0x10;
    private const uint SWP_NOZORDER = 0x4;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
    }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hWnd, string name);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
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
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
}
