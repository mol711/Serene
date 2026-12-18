#nullable enable
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Serene.Desktop;

// The timers opened from the clock in the wallpaper (room.touched "clock", 2026-12-17): pomodoro, timer (countdown)
// and stopwatch in tabs. Closing the window only hides it, so running timers go on; they end with Serene.
// When a countdown or a pomodoro phase ends, Announced carries the character's line (MainWindow says it).
// 2026-12-18: the chat theme (background, gold lines, buttons; Themes/Timer.xaml) with a ring and large numbers in the
// phase's accent (PomodoroAccent); the pomodoro is also driven from the panel on the 3D (PomodoroOverlayWindow), which
// reads Pomodoro and listens to TimersChanged.
// 2026-12-18: the panel shows the timer and the stopwatch too, one page at a time (TimerPage, the same as this
// window's tab), so they are driven from here as well.
internal enum TimerKind { Pomodoro, Countdown }

// The tab of this window and the page of the panel on the 3D (one value: both show the same timer).
internal enum TimerPage { Pomodoro = 0, Countdown = 1, Stopwatch = 2 }

internal sealed record CountdownSnapshot(TimeSpan Remaining, TimeSpan Length, bool IsRunning, bool HasStarted);

internal sealed record StopwatchSnapshot(TimeSpan Elapsed, bool IsRunning, string? LastLap);

// What the panel on the 3D shows of the pomodoro.
internal sealed record PomodoroSnapshot(
    PomodoroPhase Phase,
    TimeSpan Remaining,
    TimeSpan Length,
    bool IsRunning,
    bool HasStarted,
    int SetsDone,
    int SetsPerRound,
    bool IsFinished);

internal sealed class TimerWindow : Window
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(200);
    private static readonly int[] CountdownPresets = { 1, 3, 5, 10, 15, 30 };

    private readonly SettingsStrings s;
    private readonly DispatcherTimer ticker;
    private bool exiting;

    // Pomodoro
    private readonly PomodoroCycle pomodoro = new();
    private readonly RunningClock pomodoroClock = new();
    private readonly TextBlock pomodoroPhaseText = new();
    private readonly TextBlock pomodoroTimeText = BigTime(46);
    private readonly TextBlock pomodoroSetsText = new();
    private readonly TextBlock pomodoroCountText = new();
    private readonly PomodoroRing pomodoroRing = new() { Width = 196, Height = 196, StrokeWidth = 9 };
    private readonly StackPanel pomodoroDots = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button pomodoroStartButton;
    private readonly Button pomodoroSkipButton;
    private readonly Button pomodoroResetButton;
    private readonly TabControl tabs;
    private readonly TextBox workMinutesBox = MinutesBox(PomodoroCycle.DefaultWorkMinutes);
    private readonly TextBox breakMinutesBox = MinutesBox(PomodoroCycle.DefaultBreakMinutes);
    private readonly TextBox setsBox = MinutesBox(PomodoroCycle.DefaultSets);

    // Countdown
    private readonly RunningClock countdownClock = new();
    private TimeSpan countdownLength = TimeSpan.FromMinutes(5);
    private readonly TextBlock countdownTimeText = BigTime(52);
    private readonly TextBox countdownMinutesBox = MinutesBox(5);
    private readonly TextBox countdownSecondsBox = MinutesBox(0);
    private readonly Button countdownStartButton;

    // Stopwatch
    private readonly RunningClock stopwatchClock = new();
    private readonly TextBlock stopwatchTimeText = BigTime(52);
    private readonly Button stopwatchStartButton;
    private readonly ObservableCollection<string> laps = new();

    public event Action<string, TimerKind>? Announced;
    // After every redraw (each tick while a timer runs, and every button).
    public event Action? TimersChanged;
    // ShowsTimers may have changed: the window was shown, hidden, minimized or restored.
    public event Action? TimersViewChanged;
    // 3D の上に表示する pressed: this mode's setting becomes "3D" (MainWindow), and the timers move to the panel.
    public event Action? OverlayRequested;
    private readonly Button overlayButton;

    public TimerWindow(SettingsStrings strings)
    {
        s = strings;
        Title = s.TimerWindowTitle;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        SetResourceReference(BackgroundProperty, "SereneMainBackgroundBrush");
        SetResourceReference(ForegroundProperty, "ChatAssistantBubbleTextBrush");
        SetResourceReference(FontFamilyProperty, "ChatFontFamily");
        FontSize = 14;

        pomodoroStartButton = PrimaryButton(s.TimerStart, (_, _) => TogglePomodoro());
        pomodoroSkipButton = SecondaryButton(s.TimerSkip, (_, _) => SkipPomodoroPhase());
        pomodoroResetButton = SecondaryButton(s.TimerReset, (_, _) => ResetPomodoro());
        countdownStartButton = PrimaryButton(s.TimerStart, (_, _) => ToggleCountdown());
        stopwatchStartButton = PrimaryButton(s.TimerStart, (_, _) => ToggleStopwatch());

        tabs = new TabControl { Margin = new Thickness(14, 10, 14, 14) };
        if (Application.Current?.TryFindResource("TimerTabControlStyle") is Style tabStyle) tabs.Style = tabStyle;
        tabs.Items.Add(Tab(s.TimerTabPomodoro, BuildPomodoro()));
        tabs.Items.Add(Tab(s.TimerTabCountdown, BuildCountdown()));
        tabs.Items.Add(Tab(s.TimerTabStopwatch, BuildStopwatch()));
        // 3D の上に表示する (2026-12-18): shown while the room is on the desktop (wallpaper or mascot); MainWindow
        // sets CanShowOnOverlay.
        overlayButton = SecondaryButton(s.TimerToOverlay, (_, _) => OverlayRequested?.Invoke());
        overlayButton.HorizontalAlignment = HorizontalAlignment.Right;
        overlayButton.Margin = new Thickness(0, 0, 20, 14);
        overlayButton.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(overlayButton, s.TimerToOverlay);
        var root = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(overlayButton, Dock.Bottom);
        root.Children.Add(overlayButton);
        root.Children.Add(tabs);
        Content = root;
        tabs.SelectionChanged += (_, e) => { if (e.Source == tabs) Refresh(); };
        IsVisibleChanged += (_, _) => TimersViewChanged?.Invoke();
        StateChanged += (_, _) => TimersViewChanged?.Invoke();

        ticker = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = Tick };
        ticker.Tick += (_, _) => Refresh();
        Refresh();
    }

    public PomodoroSnapshot Pomodoro
    {
        get
        {
            DateTime now = DateTime.UtcNow;
            return new PomodoroSnapshot(pomodoro.Phase, pomodoroClock.Remaining(pomodoro.PhaseLength, now), pomodoro.PhaseLength,
                pomodoroClock.IsRunning, pomodoroClock.Elapsed(now) > TimeSpan.Zero || pomodoro.CompletedWorks > 0,
                pomodoro.CompletedWorks, pomodoro.Sets, pomodoro.IsFinished);
        }
    }

    public SettingsStrings Strings => s;

    public CountdownSnapshot Countdown
    {
        get
        {
            DateTime now = DateTime.UtcNow;
            return new CountdownSnapshot(countdownClock.Remaining(countdownLength, now), countdownLength,
                countdownClock.IsRunning, countdownClock.Elapsed(now) > TimeSpan.Zero);
        }
    }

    public StopwatchSnapshot Stopwatch =>
        new(stopwatchClock.Elapsed(DateTime.UtcNow), stopwatchClock.IsRunning, laps.Count > 0 ? laps[0] : null);

    // A timer is under way (started, paused or ended and not reset): the panel on the 3D stays up for it.
    public bool AnyStarted
    {
        get
        {
            DateTime now = DateTime.UtcNow;
            return Pomodoro.HasStarted || countdownClock.Elapsed(now) > TimeSpan.Zero || stopwatchClock.Elapsed(now) > TimeSpan.Zero;
        }
    }

    public TimerPage Page
    {
        get => (TimerPage)Math.Clamp(tabs.SelectedIndex, 0, 2);
        set => tabs.SelectedIndex = (int)value;
    }

    public bool CanShowOnOverlay
    {
        get => overlayButton.Visibility == Visibility.Visible;
        set => overlayButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    // The timers are on screen in this window: shown and not minimized.
    public bool ShowsTimers => IsVisible && WindowState != WindowState.Minimized;

    // From the clock: show it, in front and focused.
    public void ShowInFront()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Refresh();
    }

    // A timer ended: show the window without taking the keyboard from the app the user is in.
    public void ShowWithoutFocus()
    {
        if (IsVisible && WindowState != WindowState.Minimized) return;
        ShowActivated = false;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ShowActivated = true;
    }

    public void CloseForExit()
    {
        exiting = true;
        ticker.Stop();
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (exiting) return;
        e.Cancel = true;
        Hide();
    }

    private UIElement BuildPomodoro()
    {
        var panel = NewPage();
        pomodoroPhaseText.FontSize = 22;
        pomodoroPhaseText.FontWeight = FontWeights.SemiBold;
        pomodoroPhaseText.HorizontalAlignment = HorizontalAlignment.Center;
        pomodoroPhaseText.Margin = new Thickness(0, 2, 0, 10);
        panel.Children.Add(pomodoroPhaseText);

        // The ring with the time in it, and the minutes on a card beside it.
        var middle = new Grid();
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var dial = new Grid { Width = pomodoroRing.Width, Height = pomodoroRing.Height };
        pomodoroRing.SetResourceReference(PomodoroRing.TrackBrushProperty, "ChatThinkingProgressTrackBrush");
        dial.Children.Add(pomodoroRing);
        var inside = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        pomodoroTimeText.Margin = new Thickness(0);
        inside.Children.Add(pomodoroTimeText);
        pomodoroSetsText.FontSize = 13;
        pomodoroSetsText.HorizontalAlignment = HorizontalAlignment.Center;
        pomodoroSetsText.SetResourceReference(ForegroundProperty, "ChatStatusTextBrush");
        pomodoroSetsText.SetResourceReference(FontFamilyProperty, "TimerDigitsFontFamily");
        inside.Children.Add(pomodoroSetsText);
        dial.Children.Add(inside);
        middle.Children.Add(dial);

        var fields = new StackPanel();
        fields.Children.Add(MinutesRow(s.TimerWorkMinutes, workMinutesBox));
        fields.Children.Add(MinutesRow(s.TimerBreakMinutes, breakMinutesBox));
        fields.Children.Add(MinutesRow(s.TimerSetCount, setsBox));
        Border card = Card(fields);
        card.Margin = new Thickness(16, 0, 0, 0);
        card.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(card, 1);
        middle.Children.Add(card);
        panel.Children.Add(middle);

        panel.Children.Add(ButtonRow(pomodoroStartButton, pomodoroSkipButton, pomodoroResetButton));

        // The round so far: one dot per set, and how many works are done.
        var round = new Grid();
        round.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        round.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        round.Children.Add(pomodoroDots);
        pomodoroCountText.FontSize = 13;
        pomodoroCountText.HorizontalAlignment = HorizontalAlignment.Right;
        pomodoroCountText.VerticalAlignment = VerticalAlignment.Center;
        pomodoroCountText.SetResourceReference(ForegroundProperty, "ChatStatusTextBrush");
        pomodoroCountText.SetResourceReference(FontFamilyProperty, "TimerDigitsFontFamily");
        Grid.SetColumn(pomodoroCountText, 1);
        round.Children.Add(pomodoroCountText);
        Border roundCard = Card(round);
        roundCard.Margin = new Thickness(0, 16, 0, 0);
        panel.Children.Add(roundCard);

        foreach (TextBox box in new[] { workMinutesBox, breakMinutesBox, setsBox })
            box.LostKeyboardFocus += (_, _) => ApplyPomodoroMinutes();
        return panel;
    }

    private UIElement BuildCountdown()
    {
        var panel = NewPage();
        panel.Children.Add(countdownTimeText);
        var input = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 8) };
        input.Children.Add(countdownMinutesBox);
        input.Children.Add(UnitText(s.TimerMinutes, new Thickness(6, 0, 16, 0)));
        input.Children.Add(countdownSecondsBox);
        input.Children.Add(UnitText(s.TimerSeconds, new Thickness(6, 0, 0, 0)));
        panel.Children.Add(Card(input));
        foreach (TextBox box in new[] { countdownMinutesBox, countdownSecondsBox })
            box.LostKeyboardFocus += (_, _) => ApplyCountdownInput();
        var presets = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 8) };
        foreach (int minutes in CountdownPresets)
        {
            Button preset = SecondaryButton($"{minutes}{s.TimerMinutes}", (_, _) => SetCountdown(TimeSpan.FromMinutes(minutes)));
            preset.Margin = new Thickness(3);
            preset.MinWidth = 60;
            presets.Children.Add(preset);
        }
        panel.Children.Add(presets);
        panel.Children.Add(ButtonRow(countdownStartButton, SecondaryButton(s.TimerReset, (_, _) => ResetCountdown())));
        return panel;
    }

    private UIElement BuildStopwatch()
    {
        var panel = NewPage();
        panel.Children.Add(stopwatchTimeText);
        panel.Children.Add(ButtonRow(stopwatchStartButton,
            SecondaryButton(s.TimerLap, (_, _) => AddLap()),
            SecondaryButton(s.TimerReset, (_, _) => ResetStopwatch())));
        var list = new ListBox
        {
            ItemsSource = laps,
            Height = 120,
            Margin = new Thickness(0, 12, 0, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 15
        };
        list.SetResourceReference(ForegroundProperty, "ChatAssistantBubbleTextBrush");
        list.SetResourceReference(FontFamilyProperty, "TimerDigitsFontFamily");
        AutomationProperties.SetName(list, s.TimerLap);
        panel.Children.Add(Card(list));
        return panel;
    }

    // ---- pomodoro ----

    public void TogglePomodoro()
    {
        // UTC like Refresh (local time here made the remaining time jump by the time zone, 2026-12-18).
        DateTime now = DateTime.UtcNow;
        if (pomodoroClock.IsRunning) pomodoroClock.Pause(now);
        else
        {
            ApplyPomodoroMinutes();
            if (pomodoro.IsFinished)
            {
                pomodoro.BeginNewRound();
                pomodoroClock.Reset();
            }
            pomodoroClock.Start(now);
        }
        UpdateTicker();
        Refresh();
    }

    public void SkipPomodoroPhase()
    {
        bool running = pomodoroClock.IsRunning;
        PomodoroStep step = pomodoro.Advance();
        pomodoroClock.Reset();
        if (running && step != PomodoroStep.Finished) pomodoroClock.Start(DateTime.UtcNow);
        UpdateTicker();
        Refresh();
    }

    public void ResetPomodoro()
    {
        pomodoro.Reset();
        pomodoroClock.Reset();
        UpdateTicker();
        Refresh();
    }

    private void ApplyPomodoroMinutes()
    {
        pomodoro.WorkMinutes = ReadMinutes(workMinutesBox, pomodoro.WorkMinutes);
        pomodoro.BreakMinutes = ReadMinutes(breakMinutesBox, pomodoro.BreakMinutes);
        pomodoro.Sets = PomodoroCycle.ClampSets(ReadNumber(setsBox, pomodoro.Sets));
        setsBox.Text = pomodoro.Sets.ToString();
        Refresh();
    }

    // ---- countdown ----

    public void ToggleCountdown()
    {
        DateTime now = DateTime.UtcNow;
        if (countdownClock.IsRunning) countdownClock.Pause(now);
        else
        {
            if (countdownClock.Elapsed(now) > TimeSpan.Zero && countdownClock.Remaining(countdownLength, now) <= TimeSpan.Zero)
                countdownClock.Reset();
            if (countdownClock.Elapsed(now) == TimeSpan.Zero) ApplyCountdownInput();
            if (countdownLength > TimeSpan.Zero) countdownClock.Start(now);
        }
        UpdateTicker();
        Refresh();
    }

    // − / + on the panel: a minute less or more, while the timer has not started.
    public void AdjustCountdown(int minutes)
    {
        ApplyCountdownInput();
        if (countdownClock.IsRunning || countdownClock.Elapsed(DateTime.UtcNow) > TimeSpan.Zero) return;
        int total = Math.Clamp((int)countdownLength.TotalMinutes + minutes, 1, 999);
        countdownLength = TimeSpan.FromMinutes(total);
        countdownMinutesBox.Text = total.ToString();
        countdownSecondsBox.Text = "0";
        Refresh();
    }

    private void SetCountdown(TimeSpan length)
    {
        countdownClock.Reset();
        countdownLength = length;
        countdownMinutesBox.Text = ((int)length.TotalMinutes).ToString();
        countdownSecondsBox.Text = length.Seconds.ToString();
        countdownClock.Start(DateTime.UtcNow);
        UpdateTicker();
        Refresh();
    }

    private void ApplyCountdownInput()
    {
        if (countdownClock.IsRunning) return;
        DateTime now = DateTime.UtcNow;
        if (countdownClock.Elapsed(now) > TimeSpan.Zero)
        {
            if (countdownClock.Remaining(countdownLength, now) <= TimeSpan.Zero)
                countdownClock.Reset();
            else
                return;
        }
        int minutes = Math.Clamp(ReadNumber(countdownMinutesBox, (int)countdownLength.TotalMinutes), 0, 999);
        int seconds = Math.Clamp(ReadNumber(countdownSecondsBox, countdownLength.Seconds), 0, 59);
        countdownMinutesBox.Text = minutes.ToString();
        countdownSecondsBox.Text = seconds.ToString();
        countdownLength = new TimeSpan(0, minutes, seconds);
        Refresh();
    }

    public void ResetCountdown()
    {
        countdownClock.Reset();
        UpdateTicker();
        Refresh();
    }

    // ---- stopwatch ----

    public void ToggleStopwatch()
    {
        DateTime now = DateTime.UtcNow;
        if (stopwatchClock.IsRunning) stopwatchClock.Pause(now);
        else stopwatchClock.Start(now);
        UpdateTicker();
        Refresh();
    }

    public void AddLap()
    {
        TimeSpan at = stopwatchClock.Elapsed(DateTime.UtcNow);
        if (at == TimeSpan.Zero) return;
        laps.Insert(0, s.TimerLapTemplate.Replace("{n}", (laps.Count + 1).ToString())
            .Replace("{time}", RunningClock.Format(at, roundUp: false) + "." + (at.Milliseconds / 100)));
        Refresh();
    }

    public void ResetStopwatch()
    {
        stopwatchClock.Reset();
        laps.Clear();
        UpdateTicker();
        Refresh();
    }

    // ---- drawing and ends ----

    private void UpdateTicker()
    {
        bool any = pomodoroClock.IsRunning || countdownClock.IsRunning || stopwatchClock.IsRunning;
        if (any && !ticker.IsEnabled) ticker.Start();
        else if (!any) ticker.Stop();
    }

    private void Refresh()
    {
        DateTime now = DateTime.UtcNow;

        if (pomodoroClock.IsRunning && pomodoroClock.Remaining(pomodoro.PhaseLength, now) <= TimeSpan.Zero)
        {
            PomodoroStep step = pomodoro.Advance();
            pomodoroClock.Reset();
            // After the last set's work the pomodoro stops; the next start begins a new round.
            if (step != PomodoroStep.Finished) pomodoroClock.Start(now);
            Announced?.Invoke(step switch
            {
                PomodoroStep.Work => s.CompanionPomodoroWork,
                PomodoroStep.Finished => s.CompanionPomodoroFinished,
                _ => s.CompanionPomodoroBreak
            }, TimerKind.Pomodoro);
        }
        if (countdownClock.IsRunning && countdownClock.Remaining(countdownLength, now) <= TimeSpan.Zero)
        {
            countdownClock.Pause(now);
            Announced?.Invoke(s.CompanionTimerDone, TimerKind.Countdown);
        }

        RefreshPomodoro(now);

        countdownTimeText.Text = RunningClock.Format(countdownClock.Remaining(countdownLength, now), roundUp: true);
        countdownStartButton.Content = countdownClock.IsRunning ? s.TimerPause
            : countdownClock.Elapsed(now) > TimeSpan.Zero && countdownClock.Remaining(countdownLength, now) > TimeSpan.Zero ? s.TimerResume
            : s.TimerStart;

        stopwatchTimeText.Text = RunningClock.Format(stopwatchClock.Elapsed(now), roundUp: false);
        stopwatchStartButton.Content = StartLabel(stopwatchClock, now);
        UpdateTicker();
        TimersChanged?.Invoke();
    }

    private PomodoroPhase? paintedPhase;
    private Color? paintedGlow;

    private void RefreshPomodoro(DateTime now)
    {
        TimeSpan length = pomodoro.PhaseLength;
        TimeSpan remaining = pomodoroClock.Remaining(length, now);
        pomodoroPhaseText.Text = PhaseName(s, pomodoro.Phase, pomodoro.IsFinished);
        pomodoroTimeText.Text = RunningClock.Format(remaining, roundUp: true);
        pomodoroRing.Progress = length > TimeSpan.Zero ? remaining.TotalMilliseconds / length.TotalMilliseconds : 0;
        pomodoroSetsText.Text = SetsText(s, pomodoro.CompletedWorks, pomodoro.Sets);
        pomodoroCountText.Text = s.TimerPomodoroCountTemplate.Replace("{count}", pomodoro.CompletedWorks.ToString());
        pomodoroStartButton.Content = StartLabel(pomodoroClock, now);

        FillDots(pomodoroDots, pomodoro.CompletedWorks, pomodoro.Sets, pomodoro.Phase, 12);
        Color glow = PomodoroAccent.GlowColor(pomodoro.Phase);
        if (paintedPhase == pomodoro.Phase && paintedGlow == glow) return;
        paintedPhase = pomodoro.Phase;
        paintedGlow = glow;
        PomodoroAccent.Apply(pomodoroPhaseText, TextBlock.ForegroundProperty, pomodoro.Phase);
        PomodoroAccent.Apply(pomodoroTimeText, TextBlock.ForegroundProperty, pomodoro.Phase);
        PomodoroAccent.Apply(pomodoroRing, PomodoroRing.RingBrushProperty, pomodoro.Phase);
        pomodoroTimeText.Effect = PomodoroAccent.Glow(glow, 10, 0.3);
        pomodoroRing.Effect = PomodoroAccent.Glow(glow, 12, 0.45);
    }

    public static string PhaseName(SettingsStrings s, PomodoroPhase phase, bool finished) =>
        finished ? s.TimerPhaseFinished : phase == PomodoroPhase.Work ? s.TimerPhaseWork : s.TimerPhaseBreak;

    public static string SetsText(SettingsStrings s, int done, int every) =>
        s.TimerSetsTemplate.Replace("{done}", done.ToString()).Replace("{every}", every.ToString());

    // One dot per work of the round; the finished ones filled with the phase's accent.
    public static void FillDots(StackPanel dots, int done, int every, PomodoroPhase phase, double size)
    {
        if (dots.Children.Count != every)
        {
            dots.Children.Clear();
            for (int i = 0; i < every; i++)
                dots.Children.Add(new System.Windows.Shapes.Ellipse { Width = size, Height = size, Margin = new Thickness(0, 0, size * 0.6, 0), StrokeThickness = 1.2 });
        }
        for (int i = 0; i < every; i++)
        {
            var dot = (System.Windows.Shapes.Ellipse)dots.Children[i];
            PomodoroAccent.Apply(dot, System.Windows.Shapes.Shape.StrokeProperty, phase);
            if (i < done) PomodoroAccent.Apply(dot, System.Windows.Shapes.Shape.FillProperty, phase);
            else dot.Fill = Brushes.Transparent;
        }
    }

    private string StartLabel(RunningClock clock, DateTime now) =>
        clock.IsRunning ? s.TimerPause : clock.Elapsed(now) > TimeSpan.Zero ? s.TimerResume : s.TimerStart;

    // ---- small parts ----

    private static StackPanel NewPage() => new() { Margin = new Thickness(6, 10, 6, 4) };

    private static TabItem Tab(string header, UIElement content)
    {
        var tab = new TabItem { Header = header, Content = content };
        if (Application.Current?.TryFindResource("TimerTabItemStyle") is Style style) tab.Style = style;
        return tab;
    }

    private static TextBlock BigTime(double size)
    {
        var text = new TextBlock
        {
            FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 10),
        };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "TimerDigitsFontFamily");
        text.SetResourceReference(TextBlock.ForegroundProperty, "ChatAssistantBubbleTextBrush");
        return text;
    }

    private static Border Card(UIElement child)
    {
        var card = new Border { Child = child };
        if (Application.Current?.TryFindResource("TimerCardStyle") is Style style) card.Style = style;
        return card;
    }

    private static TextBlock UnitText(string text, Thickness margin)
    {
        var unit = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Bottom, Margin = margin, FontSize = 14 };
        unit.SetResourceReference(TextBlock.ForegroundProperty, "ChatStatusTextBrush");
        return unit;
    }

    // "作業（分）" over an underlined number, one per row of the minutes card.
    private static UIElement MinutesRow(string label, TextBox box)
    {
        var row = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        var caption = new TextBlock { Text = label, FontSize = 12 };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "ChatStatusTextBrush");
        row.Children.Add(caption);
        box.HorizontalAlignment = HorizontalAlignment.Left;
        box.Margin = new Thickness(0, 2, 0, 0);
        AutomationProperties.SetName(box, label);
        row.Children.Add(box);
        return row;
    }

    private static TextBox MinutesBox(int value)
    {
        var box = new TextBox { Text = value.ToString() };
        if (Application.Current?.TryFindResource("TimerFieldTextBoxStyle") is Style style) box.Style = style;
        box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsDigit);
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Keyboard.ClearFocus(); };
        return box;
    }

    private static int ReadMinutes(TextBox box, int fallback)
    {
        int value = PomodoroCycle.Clamp(ReadNumber(box, fallback));
        box.Text = value.ToString();
        return value;
    }

    private static int ReadNumber(TextBox box, int fallback) =>
        int.TryParse(box.Text.Trim(), out int value) ? value : fallback;

    private static StackPanel ButtonRow(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
        foreach (Button button in buttons)
        {
            button.Margin = new Thickness(5, 0, 5, 0);
            row.Children.Add(button);
        }
        return row;
    }

    private static Button PrimaryButton(string text, RoutedEventHandler click) => StyledButton("ChatSendButtonStyle", text, click);

    private static Button SecondaryButton(string text, RoutedEventHandler click) => StyledButton("ChatSecondaryButtonStyle", text, click);

    private static Button StyledButton(string styleKey, string text, RoutedEventHandler click)
    {
        var button = new Button { Content = text, MinWidth = 88 };
        if (Application.Current?.TryFindResource(styleKey) is Style style) button.Style = style;
        button.Click += click;
        return button;
    }
}
