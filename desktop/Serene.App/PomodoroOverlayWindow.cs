#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Serene.Desktop;

// The pomodoro on the 3D (2026-12-18): a small panel in the chat theme (background and gold line of the chat window)
// at the top right of the wallpaper's monitor (just above the desktop) or of the monitor the mascot is on (above
// every window), when the setting of that mode is "3D の上に表示する". It shows the phase, a ring with the time left
// and the sets of the round, and starts, pauses, skips and resets the same pomodoro as the timer window.
// The buttons at the top differ by mode:
// - wallpaper: 詳細 (opens the timer window for the minutes and sets) and × (消す).
// - mascot: 小さく表示する (only the time and start/pause; the same button brings it back), ウィンドウで表示する
//   (the mascot's setting becomes "window") and × (消す).
// It never takes the focus (DesktopOverlayWindow), so typing in another app goes on while it is used.
// 2026-12-18: the timer and the stopwatch are on it too, one page at a time, turned with the arrows at both sides of
// the dial (the page is the timer window's tab, TimerWindow.Page). Timer: the time left on the ring, start, a minute
// less or more (before it starts) and reset. Stopwatch: the time, the ring going round once a minute, the last lap,
// start, lap and reset.
internal sealed class PomodoroOverlayWindow : DesktopOverlayWindow
{
    private const string GlyphNext = "\uE893";
    private const string GlyphReset = "\uE72C";
    private const string GlyphMore = "\uE712";
    private const string GlyphClose = "\uE711";
    private const string GlyphMinimize = "\uE921";
    private const string GlyphRestore = "\uE740";
    private const string GlyphWindow = "\uE737";
    private const string GlyphPrevious = "\uE76B";
    private const string GlyphNextPage = "\uE76C";
    private const string GlyphMinus = "\uE738";
    private const string GlyphPlus = "\uE710";
    private const string GlyphLap = "\uE7C1";
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private readonly TimerWindow timer;
    private readonly SettingsStrings s;
    private readonly TextBlock phaseText = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0) };
    private readonly TextBlock timeText = new() { FontSize = 32, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock setsText = new() { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly PomodoroRing ring = new() { Width = 132, Height = 132, StrokeWidth = 7 };
    private readonly StackPanel dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Button startButton;
    private readonly ContentControl startMark = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0), Focusable = false };
    private readonly TextBlock startLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button skipButton;
    private readonly Button resetButton;
    private readonly Button minusButton;
    private readonly Button plusButton;
    private readonly Button lapButton;
    private readonly Button moreButton;
    private readonly Button minimizeButton;
    private readonly Button windowButton;
    private readonly StackPanel fullBody = new();
    private readonly Border panel;

    // The small form (mascot): a dot in the phase's accent, the time, start/pause, restore and ×.
    private readonly StackPanel miniBody = new() { Orientation = Orientation.Horizontal };
    private readonly System.Windows.Shapes.Ellipse miniDot = new() { Width = 9, Height = 9, Margin = new Thickness(2, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock miniTime = new() { FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly Button miniStartButton;

    private TimerPage? paintedPage;
    private PomodoroPhase? paintedPhase;
    private Color? paintedGlow;
    private (int X, int Y, bool Topmost)? placedAt;
    private bool mascotButtons;
    private bool minimized;

    // × pressed (MainWindow keeps it hidden until the clock is pressed or a phase ends).
    public event Action? HideRequested;
    // 詳細 pressed (wallpaper): open the timer window.
    public event Action? DetailsRequested;
    // ウィンドウで表示する pressed (mascot): the mascot's setting becomes "window".
    public event Action? WindowRequested;

    public PomodoroOverlayWindow(TimerWindow timer)
    {
        this.timer = timer;
        s = timer.Strings;
        Title = "Serene pomodoro";
        SetResourceReference(FontFamilyProperty, "ChatFontFamily");
        SetResourceReference(ForegroundProperty, "ChatAssistantBubbleTextBrush");
        timeText.SetResourceReference(TextBlock.FontFamilyProperty, "TimerDigitsFontFamily");
        miniTime.SetResourceReference(TextBlock.FontFamilyProperty, "TimerDigitsFontFamily");
        setsText.SetResourceReference(TextBlock.ForegroundProperty, "ChatStatusTextBrush");
        setsText.SetResourceReference(TextBlock.FontFamilyProperty, "TimerDigitsFontFamily");
        ring.SetResourceReference(PomodoroRing.TrackBrushProperty, "ChatThinkingProgressTrackBrush");

        startButton = new Button { Content = StartContent(), MinWidth = 96, Padding = new Thickness(12, 7, 12, 7), Focusable = false };
        if (Application.Current?.TryFindResource("ChatSendButtonStyle") is Style primary) startButton.Style = primary;
        startButton.Click += (_, _) => ToggleShown();
        skipButton = IconButton(GlyphNext, s.TimerSkip, () => timer.SkipPomodoroPhase());
        minusButton = IconButton(GlyphMinus, s.TimerMinusMinute, () => timer.AdjustCountdown(-1));
        plusButton = IconButton(GlyphPlus, s.TimerPlusMinute, () => timer.AdjustCountdown(1));
        lapButton = IconButton(GlyphLap, s.TimerLap, () => timer.AddLap());
        resetButton = IconButton(GlyphReset, s.TimerReset, ResetShown);
        miniStartButton = IconButton("", s.TimerStart, ToggleShown);

        // Header: phase on the left, the mode's buttons on the right (DockPanel: the last added Right goes leftmost).
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
        Button close = IconButton(GlyphClose, s.TimerHide, () => HideRequested?.Invoke(), small: true);
        moreButton = IconButton(GlyphMore, s.TimerOpenWindow, () => DetailsRequested?.Invoke(), small: true);
        windowButton = IconButton(GlyphWindow, s.TimerToWindow, () => WindowRequested?.Invoke(), small: true);
        minimizeButton = IconButton(GlyphMinimize, s.TimerMinimize, () => SetMinimized(true), small: true);
        foreach (Button button in new[] { close, moreButton, windowButton, minimizeButton })
        {
            if (button != close) button.Margin = new Thickness(0, 0, 4, 0);
            DockPanel.SetDock(button, Dock.Right);
            header.Children.Add(button);
        }
        header.Children.Add(phaseText);

        var dial = new Grid { Width = ring.Width, Height = ring.Height, HorizontalAlignment = HorizontalAlignment.Center };
        dial.Children.Add(ring);
        var inside = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        inside.Children.Add(timeText);
        inside.Children.Add(setsText);
        inside.Children.Add(dots);
        dial.Children.Add(inside);

        // The arrows at both ends turn the page (pomodoro → timer → stopwatch, round).
        var middle = new DockPanel { LastChildFill = true };
        Button previous = IconButton(GlyphPrevious, s.TimerPreviousPage, () => Turn(-1), small: true);
        Button next = IconButton(GlyphNextPage, s.TimerNextPage, () => Turn(1), small: true);
        previous.VerticalAlignment = next.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(previous, Dock.Left);
        DockPanel.SetDock(next, Dock.Right);
        middle.Children.Add(previous);
        middle.Children.Add(next);
        middle.Children.Add(dial);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        startButton.Margin = new Thickness(0, 0, 8, 0);
        foreach (Button button in new[] { skipButton, minusButton, plusButton, lapButton })
            button.Margin = new Thickness(0, 0, 6, 0);
        buttons.Children.Add(startButton);
        buttons.Children.Add(skipButton);
        buttons.Children.Add(minusButton);
        buttons.Children.Add(plusButton);
        buttons.Children.Add(lapButton);
        buttons.Children.Add(resetButton);

        fullBody.Children.Add(header);
        fullBody.Children.Add(middle);
        fullBody.Children.Add(buttons);

        Button restore = IconButton(GlyphRestore, s.TimerRestore, () => SetMinimized(false), small: true);
        Button miniClose = IconButton(GlyphClose, s.TimerHide, () => HideRequested?.Invoke(), small: true);
        miniStartButton.Width = miniStartButton.Height = 28;
        miniStartButton.Margin = new Thickness(0, 0, 6, 0);
        restore.Margin = new Thickness(0, 0, 4, 0);
        miniBody.Children.Add(miniDot);
        miniBody.Children.Add(miniTime);
        miniBody.Children.Add(miniStartButton);
        miniBody.Children.Add(restore);
        miniBody.Children.Add(miniClose);

        var body = new Grid();
        body.Children.Add(fullBody);
        body.Children.Add(miniBody);

        panel = new Border
        {
            Child = body,
            BorderThickness = new Thickness(1.2),
            // Room for the panel's shadow inside the transparent window.
            Margin = new Thickness(10),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.45, Color = Colors.Black }
        };
        panel.SetResourceReference(Border.BackgroundProperty, "SereneMainBackgroundBrush");
        panel.SetResourceReference(Border.BorderBrushProperty, "SereneGoldLineBrush");
        panel.SetResourceReference(Border.CornerRadiusProperty, "SereneOuterCornerRadius");
        Content = panel;
        ApplyForm();

        timer.TimersChanged += Refresh;
        Closed += (_, _) => timer.TimersChanged -= Refresh;
        Refresh();
    }

    // Places the panel by its top right corner; nothing is moved when it is already there. mascot: the mascot's
    // buttons (small form, window, ×); otherwise the wallpaper's (詳細, ×).
    public void ShowTopRight(int right, int top, bool topmost, bool mascot)
    {
        if (mascotButtons != mascot)
        {
            mascotButtons = mascot;
            if (!mascot) minimized = false;
            ApplyForm();
            placedAt = null;
        }
        if (IsVisible && placedAt == (right, top, topmost)) return;
        placedAt = (right, top, topmost);
        ShowAt(right, top, Anchor.TopRight, topmost);
    }

    public void HidePanel()
    {
        placedAt = null;
        minimized = false;
        ApplyForm();
        Hide();
    }

    private void SetMinimized(bool value)
    {
        if (minimized == value) return;
        minimized = value;
        ApplyForm();
        // The size changes with the form: put the top right corner back where it was once the new size is known.
        if (placedAt is (int x, int y, bool topmost))
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (IsVisible) ShowAt(x, y, Anchor.TopRight, topmost); });
    }

    private void ApplyForm()
    {
        fullBody.Visibility = minimized ? Visibility.Collapsed : Visibility.Visible;
        miniBody.Visibility = minimized ? Visibility.Visible : Visibility.Collapsed;
        panel.Width = minimized ? double.NaN : 252;
        panel.Padding = minimized ? new Thickness(12, 6, 8, 6) : new Thickness(14, 10, 14, 14);
        moreButton.Visibility = mascotButtons ? Visibility.Collapsed : Visibility.Visible;
        windowButton.Visibility = mascotButtons ? Visibility.Visible : Visibility.Collapsed;
        minimizeButton.Visibility = mascotButtons ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Turn(int step)
    {
        timer.Page = (TimerPage)(((int)timer.Page + step + 3) % 3);
    }

    private void ToggleShown()
    {
        switch (timer.Page)
        {
            case TimerPage.Countdown: timer.ToggleCountdown(); break;
            case TimerPage.Stopwatch: timer.ToggleStopwatch(); break;
            default: timer.TogglePomodoro(); break;
        }
    }

    private void ResetShown()
    {
        switch (timer.Page)
        {
            case TimerPage.Countdown: timer.ResetCountdown(); break;
            case TimerPage.Stopwatch: timer.ResetStopwatch(); break;
            default: timer.ResetPomodoro(); break;
        }
    }

    private void Refresh()
    {
        TimerPage page = timer.Page;
        string title, time, sub, start;
        double progress;
        bool running;
        // The timer and the stopwatch use the work's accent (the theme's gold).
        PomodoroPhase accent = PomodoroPhase.Work;
        bool adjustable = false;
        switch (page)
        {
            case TimerPage.Countdown:
            {
                CountdownSnapshot c = timer.Countdown;
                title = s.TimerTabCountdown;
                time = RunningClock.Format(c.Remaining, roundUp: true);
                sub = "/ " + RunningClock.Format(c.Length, roundUp: true);
                progress = c.Length > TimeSpan.Zero ? c.Remaining.TotalMilliseconds / c.Length.TotalMilliseconds : 0;
                running = c.IsRunning;
                start = running ? s.TimerPause : c.HasStarted && c.Remaining > TimeSpan.Zero ? s.TimerResume : s.TimerStart;
                // − / + only before the timer starts (afterwards reset first).
                adjustable = !c.IsRunning && !c.HasStarted;
                break;
            }
            case TimerPage.Stopwatch:
            {
                StopwatchSnapshot w = timer.Stopwatch;
                title = s.TimerTabStopwatch;
                time = RunningClock.Format(w.Elapsed, roundUp: false);
                sub = w.LastLap ?? "";
                progress = w.Elapsed > TimeSpan.Zero ? (w.Elapsed.TotalMilliseconds % Minute.TotalMilliseconds) / Minute.TotalMilliseconds : 0;
                running = w.IsRunning;
                start = running ? s.TimerPause : w.Elapsed > TimeSpan.Zero ? s.TimerResume : s.TimerStart;
                lapButton.IsEnabled = w.Elapsed > TimeSpan.Zero;
                break;
            }
            default:
            {
                PomodoroSnapshot p = timer.Pomodoro;
                title = TimerWindow.PhaseName(s, p.Phase, p.IsFinished);
                time = RunningClock.Format(p.Remaining, roundUp: true);
                sub = TimerWindow.SetsText(s, p.SetsDone, p.SetsPerRound);
                progress = p.Length > TimeSpan.Zero ? p.Remaining.TotalMilliseconds / p.Length.TotalMilliseconds : 0;
                running = p.IsRunning;
                start = p.IsRunning ? s.TimerPause : p.HasStarted && !p.IsFinished && p.Remaining < p.Length ? s.TimerResume : s.TimerStart;
                accent = p.Phase;
                TimerWindow.FillDots(dots, p.SetsDone, p.SetsPerRound, p.Phase, p.SetsPerRound > 6 ? 5 : 7);
                break;
            }
        }

        phaseText.Text = title;
        timeText.Text = time;
        miniTime.Text = time;
        setsText.Text = sub;
        setsText.Visibility = sub.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ring.Progress = progress;
        startMark.Content = running ? PauseMark(10) : PlayMark(10);
        startLabel.Text = start;
        AutomationProperties.SetName(startButton, start);
        miniStartButton.Content = running ? PauseMark(9) : PlayMark(9);
        miniStartButton.ToolTip = start;
        AutomationProperties.SetName(miniStartButton, start);

        if (paintedPage != page)
        {
            paintedPage = page;
            dots.Visibility = page == TimerPage.Pomodoro ? Visibility.Visible : Visibility.Collapsed;
            skipButton.Visibility = page == TimerPage.Pomodoro ? Visibility.Visible : Visibility.Collapsed;
            lapButton.Visibility = page == TimerPage.Stopwatch ? Visibility.Visible : Visibility.Collapsed;
            // Long times (an hour and more) get a smaller size so they stay inside the ring.
            paintedPhase = null;
        }
        timeText.FontSize = time.Length > 5 ? 26 : 32;
        minusButton.Visibility = plusButton.Visibility = page == TimerPage.Countdown && adjustable ? Visibility.Visible : Visibility.Collapsed;

        Color glow = PomodoroAccent.GlowColor(accent);
        if (paintedPhase == accent && paintedGlow == glow) return;
        paintedPhase = accent;
        paintedGlow = glow;
        PomodoroAccent.Apply(phaseText, TextBlock.ForegroundProperty, accent);
        PomodoroAccent.Apply(timeText, TextBlock.ForegroundProperty, accent);
        PomodoroAccent.Apply(miniTime, TextBlock.ForegroundProperty, accent);
        PomodoroAccent.Apply(miniDot, System.Windows.Shapes.Shape.FillProperty, accent);
        PomodoroAccent.Apply(ring, PomodoroRing.RingBrushProperty, accent);
        timeText.Effect = PomodoroAccent.Glow(glow, 8, 0.3);
        ring.Effect = PomodoroAccent.Glow(glow, 10, 0.45);
    }

    private object StartContent()
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(startMark);
        content.Children.Add(startLabel);
        return content;
    }

    // Play and pause drawn as shapes in the button's text color (the icon font's pause is outlined and reads as "00").
    private static UIElement PlayMark(double size)
    {
        var play = new System.Windows.Shapes.Polygon
        {
            Points = new PointCollection { new Point(0, 0), new Point(size * 0.85, size / 2), new Point(0, size) },
            VerticalAlignment = VerticalAlignment.Center
        };
        play.SetBinding(System.Windows.Shapes.Shape.FillProperty, ForegroundOfButton());
        return play;
    }

    private static UIElement PauseMark(double size)
    {
        var pause = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 2; i++)
        {
            var bar = new System.Windows.Shapes.Rectangle { Width = size * 0.3, Height = size, RadiusX = 1, RadiusY = 1, Margin = new Thickness(i == 0 ? 0 : size * 0.25, 0, 0, 0) };
            bar.SetBinding(System.Windows.Shapes.Shape.FillProperty, ForegroundOfButton());
            pause.Children.Add(bar);
        }
        return pause;
    }

    private static System.Windows.Data.Binding ForegroundOfButton() =>
        new(nameof(Control.Foreground)) { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) };

    private static Button IconButton(string glyph, string name, Action click, bool small = false)
    {
        var button = new Button { Content = glyph, ToolTip = name };
        if (Application.Current?.TryFindResource("TimerIconButtonStyle") is Style style) button.Style = style;
        if (small)
        {
            button.Width = button.Height = 24;
            button.FontSize = 10;
        }
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }
}
