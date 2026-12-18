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
    private readonly TextBlock pomodoroTimeText = BigTime();
    private readonly TextBlock pomodoroCountText = new();
    private readonly Button pomodoroStartButton;
    private readonly TextBox workMinutesBox = MinutesBox(PomodoroCycle.DefaultWorkMinutes);
    private readonly TextBox shortBreakMinutesBox = MinutesBox(PomodoroCycle.DefaultShortBreakMinutes);
    private readonly TextBox longBreakMinutesBox = MinutesBox(PomodoroCycle.DefaultLongBreakMinutes);

    // Countdown
    private readonly RunningClock countdownClock = new();
    private TimeSpan countdownLength = TimeSpan.FromMinutes(5);
    private readonly TextBlock countdownTimeText = BigTime();
    private readonly TextBox countdownMinutesBox = MinutesBox(5);
    private readonly TextBox countdownSecondsBox = MinutesBox(0);
    private readonly Button countdownStartButton;

    // Stopwatch
    private readonly RunningClock stopwatchClock = new();
    private readonly TextBlock stopwatchTimeText = BigTime();
    private readonly Button stopwatchStartButton;
    private readonly ObservableCollection<string> laps = new();

    public event Action<string>? Announced;

    public TimerWindow(SettingsStrings strings)
    {
        s = strings;
        Title = s.TimerWindowTitle;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        SetResourceReference(BackgroundProperty, "ChatWindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "ChatAssistantBubbleTextBrush");
        SetResourceReference(FontFamilyProperty, "ChatFontFamily");
        FontSize = 14;

        pomodoroStartButton = PrimaryButton(s.TimerStart, (_, _) => TogglePomodoro());
        countdownStartButton = PrimaryButton(s.TimerStart, (_, _) => ToggleCountdown());
        stopwatchStartButton = PrimaryButton(s.TimerStart, (_, _) => ToggleStopwatch());

        var tabs = new TabControl { Margin = new Thickness(12), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        tabs.Items.Add(new TabItem { Header = s.TimerTabPomodoro, Content = BuildPomodoro() });
        tabs.Items.Add(new TabItem { Header = s.TimerTabCountdown, Content = BuildCountdown() });
        tabs.Items.Add(new TabItem { Header = s.TimerTabStopwatch, Content = BuildStopwatch() });
        Content = tabs;

        ticker = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = Tick };
        ticker.Tick += (_, _) => Refresh();
        Refresh();
    }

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
        var panel = Page();
        pomodoroPhaseText.FontSize = 16;
        pomodoroPhaseText.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(pomodoroPhaseText);
        panel.Children.Add(pomodoroTimeText);
        pomodoroCountText.HorizontalAlignment = HorizontalAlignment.Center;
        pomodoroCountText.Opacity = 0.75;
        panel.Children.Add(pomodoroCountText);
        panel.Children.Add(ButtonRow(pomodoroStartButton,
            SecondaryButton(s.TimerSkip, (_, _) => SkipPomodoroPhase()),
            SecondaryButton(s.TimerReset, (_, _) => ResetPomodoro())));
        var settings = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        for (int i = 0; i < 3; i++) settings.ColumnDefinitions.Add(new ColumnDefinition());
        AddMinutesField(settings, 0, s.TimerWorkMinutes, workMinutesBox);
        AddMinutesField(settings, 1, s.TimerShortBreakMinutes, shortBreakMinutesBox);
        AddMinutesField(settings, 2, s.TimerLongBreakMinutes, longBreakMinutesBox);
        panel.Children.Add(settings);
        foreach (TextBox box in new[] { workMinutesBox, shortBreakMinutesBox, longBreakMinutesBox })
            box.LostKeyboardFocus += (_, _) => ApplyPomodoroMinutes();
        return panel;
    }

    private UIElement BuildCountdown()
    {
        var panel = Page();
        panel.Children.Add(countdownTimeText);
        var input = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 8) };
        input.Children.Add(countdownMinutesBox);
        input.Children.Add(new TextBlock { Text = s.TimerMinutes, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) });
        input.Children.Add(countdownSecondsBox);
        input.Children.Add(new TextBlock { Text = s.TimerSeconds, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
        panel.Children.Add(input);
        foreach (TextBox box in new[] { countdownMinutesBox, countdownSecondsBox })
            box.LostKeyboardFocus += (_, _) => ApplyCountdownInput();
        var presets = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
        foreach (int minutes in CountdownPresets)
        {
            Button preset = SecondaryButton($"{minutes}{s.TimerMinutes}", (_, _) => SetCountdown(TimeSpan.FromMinutes(minutes)));
            preset.Margin = new Thickness(3);
            presets.Children.Add(preset);
        }
        panel.Children.Add(presets);
        panel.Children.Add(ButtonRow(countdownStartButton, SecondaryButton(s.TimerReset, (_, _) => ResetCountdown())));
        return panel;
    }

    private UIElement BuildStopwatch()
    {
        var panel = Page();
        panel.Children.Add(stopwatchTimeText);
        panel.Children.Add(ButtonRow(stopwatchStartButton,
            SecondaryButton(s.TimerLap, (_, _) => AddLap()),
            SecondaryButton(s.TimerReset, (_, _) => ResetStopwatch())));
        var list = new ListBox
        {
            ItemsSource = laps,
            Height = 120,
            Margin = new Thickness(0, 10, 0, 0),
            Background = Brushes.Transparent
        };
        list.SetResourceReference(ForegroundProperty, "ChatAssistantBubbleTextBrush");
        AutomationProperties.SetName(list, s.TimerLap);
        panel.Children.Add(list);
        return panel;
    }

    // ---- pomodoro ----

    private void TogglePomodoro()
    {
        DateTime now = DateTime.Now;
        if (pomodoroClock.IsRunning) pomodoroClock.Pause(now);
        else
        {
            ApplyPomodoroMinutes();
            pomodoroClock.Start(now);
        }
        UpdateTicker();
        Refresh();
    }

    private void SkipPomodoroPhase()
    {
        bool running = pomodoroClock.IsRunning;
        pomodoro.Advance();
        pomodoroClock.Reset();
        if (running) pomodoroClock.Start(DateTime.Now);
        Refresh();
    }

    private void ResetPomodoro()
    {
        pomodoro.Reset();
        pomodoroClock.Reset();
        UpdateTicker();
        Refresh();
    }

    private void ApplyPomodoroMinutes()
    {
        pomodoro.WorkMinutes = ReadMinutes(workMinutesBox, pomodoro.WorkMinutes);
        pomodoro.ShortBreakMinutes = ReadMinutes(shortBreakMinutesBox, pomodoro.ShortBreakMinutes);
        pomodoro.LongBreakMinutes = ReadMinutes(longBreakMinutesBox, pomodoro.LongBreakMinutes);
        Refresh();
    }

    // ---- countdown ----

    private void ToggleCountdown()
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

    private void ResetCountdown()
    {
        countdownClock.Reset();
        UpdateTicker();
        Refresh();
    }

    // ---- stopwatch ----

    private void ToggleStopwatch()
    {
        DateTime now = DateTime.UtcNow;
        if (stopwatchClock.IsRunning) stopwatchClock.Pause(now);
        else stopwatchClock.Start(now);
        UpdateTicker();
        Refresh();
    }

    private void AddLap()
    {
        TimeSpan at = stopwatchClock.Elapsed(DateTime.UtcNow);
        if (at == TimeSpan.Zero) return;
        laps.Insert(0, s.TimerLapTemplate.Replace("{n}", (laps.Count + 1).ToString())
            .Replace("{time}", RunningClock.Format(at, roundUp: false) + "." + (at.Milliseconds / 100)));
    }

    private void ResetStopwatch()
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
            PomodoroPhase next = pomodoro.Advance();
            pomodoroClock.Reset();
            pomodoroClock.Start(now);
            Announced?.Invoke(next switch
            {
                PomodoroPhase.Work => s.CompanionPomodoroWork,
                PomodoroPhase.LongBreak => s.CompanionPomodoroLongBreak,
                _ => s.CompanionPomodoroBreak
            });
        }
        if (countdownClock.IsRunning && countdownClock.Remaining(countdownLength, now) <= TimeSpan.Zero)
        {
            countdownClock.Pause(now);
            Announced?.Invoke(s.CompanionTimerDone);
        }

        pomodoroPhaseText.Text = pomodoro.Phase switch
        {
            PomodoroPhase.Work => s.TimerPhaseWork,
            PomodoroPhase.ShortBreak => s.TimerPhaseShortBreak,
            _ => s.TimerPhaseLongBreak
        };
        pomodoroTimeText.Text = RunningClock.Format(pomodoroClock.Remaining(pomodoro.PhaseLength, now), roundUp: true);
        pomodoroCountText.Text = s.TimerPomodoroCountTemplate.Replace("{count}", pomodoro.CompletedWorks.ToString());
        pomodoroStartButton.Content = StartLabel(pomodoroClock, now);

        countdownTimeText.Text = RunningClock.Format(countdownClock.Remaining(countdownLength, now), roundUp: true);
        countdownStartButton.Content = countdownClock.IsRunning ? s.TimerPause
            : countdownClock.Elapsed(now) > TimeSpan.Zero && countdownClock.Remaining(countdownLength, now) > TimeSpan.Zero ? s.TimerResume
            : s.TimerStart;

        stopwatchTimeText.Text = RunningClock.Format(stopwatchClock.Elapsed(now), roundUp: false);
        stopwatchStartButton.Content = StartLabel(stopwatchClock, now);
        UpdateTicker();
    }

    private string StartLabel(RunningClock clock, DateTime now) =>
        clock.IsRunning ? s.TimerPause : clock.Elapsed(now) > TimeSpan.Zero ? s.TimerResume : s.TimerStart;

    // ---- small parts ----

    private static StackPanel Page() => new() { Margin = new Thickness(8, 12, 8, 8) };

    private static TextBlock BigTime() => new()
    {
        FontSize = 44,
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 4, 0, 8),
        FontFamily = new FontFamily("Segoe UI"),
    };

    private static TextBox MinutesBox(int value)
    {
        var box = new TextBox
        {
            Text = value.ToString(),
            Width = 52,
            TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(2)
        };
        box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsDigit);
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Keyboard.ClearFocus(); };
        return box;
    }

    private static void AddMinutesField(Grid grid, int column, string label, TextBox box)
    {
        var field = new StackPanel { Margin = new Thickness(4, 0, 4, 0) };
        field.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.8, HorizontalAlignment = HorizontalAlignment.Center });
        box.HorizontalAlignment = HorizontalAlignment.Center;
        box.Margin = new Thickness(0, 2, 0, 0);
        AutomationProperties.SetName(box, label);
        field.Children.Add(box);
        Grid.SetColumn(field, column);
        grid.Children.Add(field);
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
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        foreach (Button button in buttons)
        {
            button.Margin = new Thickness(4, 0, 4, 0);
            row.Children.Add(button);
        }
        return row;
    }

    private static Button PrimaryButton(string text, RoutedEventHandler click) => StyledButton("ChatSendButtonStyle", text, click);

    private static Button SecondaryButton(string text, RoutedEventHandler click) => StyledButton("ChatSecondaryButtonStyle", text, click);

    private static Button StyledButton(string styleKey, string text, RoutedEventHandler click)
    {
        var button = new Button { Content = text, MinWidth = 72 };
        if (Application.Current?.TryFindResource(styleKey) is Style style) button.Style = style;
        button.Click += click;
        return button;
    }
}
