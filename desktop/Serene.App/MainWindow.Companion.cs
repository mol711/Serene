#nullable enable
using System.Media;
using System.Windows.Threading;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Small desktop companions (2026-12-17):
// - When the 3D is ready after Serene starts (or after the user starts it), the character greets by the time of day.
// - The power icon: before 3D closes or Serene quits, the character says "じゃあね" and waves.
// - In the wallpaper, the clock opens the timer window and the papers on the desk open the text editor of the
//   settings (room.touched, contract version 1.11).
// Lines are shown in the speech bubble next to the character (every display mode) and read aloud when voice output
// is on. They are not added to the chat history.
// - 2026-12-18: the pomodoro is shown in its window or as a panel on the 3D, chosen per mode in the settings
//   (TimerPlacementPolicy): top right of the wallpaper's monitor, or top right of the monitor the mascot is on.
public partial class MainWindow
{
    // The display mode settles (and the mosaic ends) before the character speaks.
    private static readonly TimeSpan GreetingDelay = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan FarewellMinimum = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan StandUpTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan WaveTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan StatePollInterval = TimeSpan.FromMilliseconds(100);
    private const int ExpressionMs = 4000;
    private const int GreetingAmbientPauseSeconds = 30;
    private const int FarewellAmbientPauseSeconds = 30;

    // True from Serene's start, and again when the user starts the 3D; the next ready 3D is greeted once.
    // An automatic restart after a crash, a display change or a new snapshot does not greet again.
    private bool greetingPending = true;
    private DispatcherTimer? greetingTimer;
    private bool farewellInProgress;
    private TimerWindow? timerWindow;
    private PomodoroOverlayWindow? pomodoroOverlay;
    // The panel on the 3D was asked for (the clock) and not hidden with × since; a started pomodoro shows it too.
    private bool pomodoroOverlayOpened;
    private bool pomodoroOverlayDismissed;
    // The middle of the last mascot box seen (room.mascotBox comes only while the cursor is on the character): the
    // panel goes to that monitor. Null: the primary monitor.
    private (int X, int Y)? lastMascotPoint;
    private const int PomodoroOverlayMargin = 16;
    // The pomodoro is in one place at a time, the window or the panel (2026-12-18). The placement of the last
    // presentation tells a change to the 3D from a room state that changed nothing.
    private TimerPlacement? lastTimerPlacement;
    private bool presentingPomodoro;

    private void StartCompanions()
    {
        runtimeLink.StateSnapshotReceived += _ => Dispatcher.InvokeAsync(ScheduleGreeting);
        runtimeLink.ConnectionChanged += connected => Dispatcher.InvokeAsync(() =>
        {
            if (!connected) greetingTimer?.Stop();
        });
        runtimeLink.RoomTouchedReceived += touched => Dispatcher.InvokeAsync(() => HandleRoomTouched(touched));
    }

    // From StartRendererCore: a 3D the user starts is greeted when it is ready.
    private void GreetWhenRendererReady() => greetingPending = true;

    private void ScheduleGreeting()
    {
        if (!greetingPending || !runtimeLink.IsConnected) return;
        greetingPending = false;
        greetingTimer ??= CreateGreetingTimer();
        greetingTimer.Stop();
        greetingTimer.Start();
    }

    private DispatcherTimer CreateGreetingTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = GreetingDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!runtimeLink.IsConnected || farewellInProgress) return;
            GreetingTime time = CompanionGreeting.For(DateTime.Now);
            sessionLog.Append($"Greeting ({time}).");
            SayLine(CompanionGreeting.Text(time, settingsStrings), Expressions.Happy);
            _ = WaveForGreetingAsync();
        };
        return timer;
    }

    // The bubble, the voice (when on) and a short expression.
    private void SayLine(string text, string? expression = null)
    {
        mascotBubble?.Say(text);
        ReadAloud(text);
        if (expression is not null && runtimeLink.IsConnected)
            SendCompanionCommand(CommandVerbs.ExpressionSet, new CharacterCommandArgs { Expression = expression, DurationMs = ExpressionMs });
    }

    private void SendCompanionCommand(string verb, CharacterCommandArgs args) =>
        _ = runtimeLink.SendCommandAsync(verb, args, cancellationToken: lifetime.Token)
            .ContinueWith(t => _ = t.Exception, TaskScheduler.Default);

    // The power icon (and its menu): say goodbye, wave, then close 3D or quit. Without a connected 3D the action
    // runs at once. A second press during the goodbye is ignored.
    private async void FarewellThen(Action then)
    {
        if (farewellInProgress) return;
        if (!runtimeLink.IsConnected || !renderer.IsRunning)
        {
            then();
            return;
        }
        farewellInProgress = true;
        greetingTimer?.Stop();
        DateTime started = DateTime.UtcNow;
        try
        {
            HideDesktopIcons();
            SayLine(settingsStrings.CompanionFarewell, Expressions.Happy);
            await WaveAsync();
            TimeSpan shown = DateTime.UtcNow - started;
            if (shown < FarewellMinimum) await Task.Delay(FarewellMinimum - shown, lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            if (isClosed || lifetime.IsCancellationRequested) return;
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or ObjectDisposedException)
        {
            sessionLog.Append($"Farewell wave skipped ({ex.GetType().Name}).");
        }
        finally
        {
            farewellInProgress = false;
        }
        if (isClosed || lifetime.IsCancellationRequested) return;
        then();
    }

    // Waves on startup/ready greeting when standing idle or sitting on a chair.
    private async Task WaveForGreetingAsync()
    {
        try
        {
            if (!runtimeLink.IsConnected || farewellInProgress) return;
            string? action = CurrentCharacterAction();
            if (action != CharacterActions.Idle && action != CharacterActions.Sitting && action != CharacterActions.Working) return;
            SendCompanionCommand(CommandVerbs.AmbientPause, new CharacterCommandArgs { Seconds = GreetingAmbientPauseSeconds });
            CommandResultPayload wave = await runtimeLink.SendCommandAsync(
                CommandVerbs.ActionGesture,
                new CharacterCommandArgs { Name = Gestures.Wave },
                cancellationToken: lifetime.Token);
            if (wave.Status != ResultStatus.Accepted && wave.Status != ResultStatus.Completed)
                sessionLog.Append($"Greeting: wave not played ({wave.Status} {wave.Reason}).");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or ObjectDisposedException)
        {
            sessionLog.Append($"Greeting wave skipped ({ex.GetType().Name}).");
        }
    }

    // Gestures start from standing idle or sitting on a chair (wave); a walking character stops first.
    // Each wait has a limit, so the power icon never hangs on the 3D.
    private async Task WaveAsync()
    {
        SendCompanionCommand(CommandVerbs.AmbientPause, new CharacterCommandArgs { Seconds = FarewellAmbientPauseSeconds });
        string? currentAction = CurrentCharacterAction();
        if (currentAction != CharacterActions.Idle && currentAction != CharacterActions.Sitting && currentAction != CharacterActions.Working)
        {
            CommandResultPayload stand = await runtimeLink.SendCommandAsync(CommandVerbs.ActionIdle, null, cancellationToken: lifetime.Token);
            if (ResultStatus.IsFinal(stand.Status) && stand.Status != ResultStatus.Completed)
            {
                sessionLog.Append($"Farewell: could not stand up ({stand.Status} {stand.Reason}).");
                return;
            }
            if (!await WaitForActionAsync(action => action == CharacterActions.Idle, StandUpTimeout)) return;
        }

        string commandId = Envelope.NewId();
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnResult(CommandResultPayload result)
        {
            if (string.Equals(result.CommandId, commandId, StringComparison.Ordinal) && ResultStatus.IsFinal(result.Status))
                completed.TrySetResult(true);
        }

        runtimeLink.CommandResultReceived += OnResult;
        try
        {
            CommandResultPayload wave = await runtimeLink.SendCommandAsync(
                CommandVerbs.ActionGesture,
                new CharacterCommandArgs { Name = Gestures.Wave },
                cancellationToken: lifetime.Token,
                commandId: commandId);
            if (wave.Status != ResultStatus.Accepted && wave.Status != ResultStatus.Completed)
            {
                sessionLog.Append($"Farewell: wave not played ({wave.Status} {wave.Reason}).");
                return;
            }
            if (ResultStatus.IsFinal(wave.Status)) return;
            await Task.WhenAny(completed.Task, Task.Delay(WaveTimeout, lifetime.Token));
        }
        finally
        {
            runtimeLink.CommandResultReceived -= OnResult;
        }
    }

    private string? CurrentCharacterAction() => runtimeLink.IsConnected ? runtimeLink.State?.Character?.Action : null;

    private async Task<bool> WaitForActionAsync(Func<string?, bool> reached, TimeSpan timeout)
    {
        DateTime until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if (!runtimeLink.IsConnected) return false;
            if (reached(CurrentCharacterAction())) return true;
            await Task.Delay(StatePollInterval, lifetime.Token);
        }
        return reached(CurrentCharacterAction());
    }

    private void HandleRoomTouched(RoomTouchedPayload touched)
    {
        sessionLog.Append($"Room touched: {touched.Target ?? "?"}.");
        switch (touched.Target)
        {
            case TouchTargets.Clock:
                ShowTimerWindow();
                break;
            case TouchTargets.DeskPapers:
                OpenTextEditor();
                break;
        }
    }

    private void OpenTextEditor()
    {
        string? error = TextEditorLauncher.TryStart(residentSettings.TextEditor);
        if (error is null) return;
        sessionLog.Append($"Text editor did not start ({TextEditorLauncher.Split(residentSettings.TextEditor).File}): {error}");
        SayLine(settingsStrings.CompanionEditorFailed, Expressions.Sad);
    }

    private TimerWindow EnsureTimerWindow()
    {
        if (timerWindow is null)
        {
            timerWindow = new TimerWindow(settingsStrings);
            timerWindow.Announced += AnnounceTimer;
            timerWindow.TimersViewChanged += OnTimerWindowView;
            timerWindow.OverlayRequested += MoveTimersToOverlay;
            timerWindow.CanShowOnOverlay = CanShowTimersOnOverlay();
        }
        return timerWindow;
    }

    // The clock in the wallpaper: the timer window, or the pomodoro on the 3D when that is this mode's setting.
    private void ShowTimerWindow()
    {
        if (CurrentTimerPlacement() == TimerPlacement.Window)
        {
            EnsureTimerWindow().ShowInFront();
            return;
        }
        pomodoroOverlayOpened = true;
        pomodoroOverlayDismissed = false;
        PresentPomodoro(TimerPresentReason.Clock);
    }

    // The room is on the desktop (wallpaper or mascot), so the timers can go on the 3D.
    private bool CanShowTimersOnOverlay() =>
        renderer.IsRunning && runtimeLink.IsConnected &&
        (shownDisplayMode == DisplayModes.Wallpaper || shownDisplayMode == DisplayModes.Mascot);

    // 3D の上に表示する in the timer window: the shown mode's setting becomes "3D"; saving it moves the timers from
    // the window to the panel (PresentPomodoro, SettingChanged).
    private void MoveTimersToOverlay()
    {
        if (!CanShowTimersOnOverlay()) return;
        pomodoroOverlayOpened = true;
        pomodoroOverlayDismissed = false;
        ResidentSettings next = shownDisplayMode == DisplayModes.Mascot
            ? residentSettings with { TimerMascot = TimerDisplays.Overlay }
            : residentSettings with { TimerWallpaper = TimerDisplays.Overlay };
        ((ISettingsHost)this).SaveResidentSettings(next);
        settingsWindow?.RefreshResident();
        // Also when the setting was "3D" already (the window opened with 詳細): the window goes, the panel comes.
        PresentPomodoro(TimerPresentReason.Clock);
    }

    private TimerPlacement CurrentTimerPlacement() =>
        TimerPlacementPolicy.For(renderer.IsRunning && runtimeLink.IsConnected, shownDisplayMode, residentSettings);

    private enum TimerPresentReason { Clock, PhaseEnded, DisplayChanged, SettingChanged, WindowLeft }

    // The timers are in one place: the window opened (詳細) hides the panel; the window closed or minimized brings
    // the panel back where this mode wants it (the panel shows the timer of the window's tab, TimerWindow.Page).
    private void OnTimerWindowView()
    {
        if (presentingPomodoro || isClosed || timerWindow is null) return;
        if (timerWindow.ShowsTimers) pomodoroOverlay?.HidePanel();
        else PresentPomodoro(TimerPresentReason.WindowLeft);
    }

    // Shows the pomodoro where the shown mode wants it. From the clock, a phase end, every display change (and mascot
    // state) and the setting. The panel stays where it is when nothing moved.
    private void PresentPomodoro(TimerPresentReason reason)
    {
        if (isClosed || presentingPomodoro) return;
        presentingPomodoro = true;
        try { PresentPomodoroCore(reason); }
        finally { presentingPomodoro = false; }
    }

    private void PresentPomodoroCore(TimerPresentReason reason)
    {
        TimerPlacement placement = CurrentTimerPlacement();
        TimerPlacement? previous = lastTimerPlacement;
        lastTimerPlacement = placement;
        if (timerWindow is not null) timerWindow.CanShowOnOverlay = CanShowTimersOnOverlay();
        if (placement == TimerPlacement.Window)
        {
            bool panelWasShown = pomodoroOverlay?.IsVisible == true;
            // The panel never stays on the 3D when this mode uses the window (2026-12-18).
            pomodoroOverlay?.HidePanel();
            if (panelWasShown && timerWindow is not null)
            {
                // The pomodoro was on the 3D (setting or display changed to the window): the window comes to the
                // front, above the settings window that changed it.
                timerWindow.ShowInFront();
            }
            else if (reason == TimerPresentReason.PhaseEnded)
            {
                // A phase or the timer ended (AnnounceTimer turned to its tab): the window comes up without taking
                // the keyboard from the app the user is in.
                timerWindow?.ShowWithoutFocus();
            }
            return;
        }

        if (reason == TimerPresentReason.PhaseEnded) pomodoroOverlayDismissed = false;
        bool wanted = !pomodoroOverlayDismissed && (pomodoroOverlayOpened || timerWindow?.AnyStarted == true);
        if (!wanted)
        {
            pomodoroOverlay?.HidePanel();
            return;
        }
        if (timerWindow?.ShowsTimers == true)
        {
            // Never in both places. The clock, or this mode turning from the window to the 3D, moves it to the
            // panel; otherwise (詳細 opened it, a phase ended in it) it stays in the window.
            if (reason == TimerPresentReason.Clock || previous == TimerPlacement.Window)
                timerWindow.Hide();
            else
            {
                pomodoroOverlay?.HidePanel();
                return;
            }
        }
        if (pomodoroOverlay is null)
        {
            pomodoroOverlay = new PomodoroOverlayWindow(EnsureTimerWindow());
            pomodoroOverlay.HideRequested += () =>
            {
                pomodoroOverlayOpened = false;
                pomodoroOverlayDismissed = true;
                pomodoroOverlay?.HidePanel();
            };
            pomodoroOverlay.DetailsRequested += () =>
            {
                EnsureTimerWindow().ShowInFront();
            };
            // ウィンドウで表示する (mascot): the mascot's setting becomes "window"; saving it moves the pomodoro to
            // the window in front and takes the panel away (PresentPomodoro, SettingChanged).
            pomodoroOverlay.WindowRequested += () =>
            {
                ((ISettingsHost)this).SaveResidentSettings(residentSettings with { TimerMascot = TimerDisplays.Window });
                settingsWindow?.RefreshResident();
            };
        }

        int left, top, right, bottom;
        RoomState? room = runtimeLink.IsConnected ? runtimeLink.State?.Room : null;
        if (placement == TimerPlacement.WallpaperOverlay && room?.WallpaperMonitor is ScreenRect monitor)
            DesktopOverlayWindow.WorkAreaOf(monitor.X, monitor.Y, monitor.Width, monitor.Height, out left, out top, out right, out bottom);
        else if (placement == TimerPlacement.MascotOverlay && lastMascotPoint is (int x, int y))
            DesktopOverlayWindow.WorkAreaAround(x, y, out left, out top, out right, out bottom);
        else
            DesktopOverlayWindow.PrimaryWorkArea(out left, out top, out right, out bottom);
        pomodoroOverlay.ShowTopRight(right - PomodoroOverlayMargin, top + PomodoroOverlayMargin,
            topmost: placement == TimerPlacement.MascotOverlay, mascot: placement == TimerPlacement.MascotOverlay);
    }

    // From every room state of the mascot: remember the monitor the character is on.
    private void NoteMascotBox(RoomState? room)
    {
        if (room?.MascotBox is { Width: > 0, Height: > 0 } box)
            lastMascotPoint = (box.X + box.Width / 2, box.Y + box.Height / 2);
    }

    // A countdown or a pomodoro phase ended: a sound, the timer comes up, and the character says it.
    private void AnnounceTimer(string line, TimerKind kind)
    {
        SystemSounds.Exclamation.Play();
        // The timer that ended comes to the front: the window's tab and the panel's page.
        if (timerWindow is not null)
            timerWindow.Page = kind == TimerKind.Pomodoro ? TimerPage.Pomodoro : TimerPage.Countdown;
        PresentPomodoro(TimerPresentReason.PhaseEnded);
        if (renderer.IsRunning) SayLine(line, Expressions.Happy);
    }

    private void CloseCompanions()
    {
        greetingTimer?.Stop();
        pomodoroOverlay?.Close();
        pomodoroOverlay = null;
        timerWindow?.CloseForExit();
        timerWindow = null;
    }
}
