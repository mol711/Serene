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
public partial class MainWindow
{
    // The display mode settles (and the mosaic ends) before the character speaks.
    private static readonly TimeSpan GreetingDelay = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan FarewellMinimum = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan StandUpTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan WaveTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan StatePollInterval = TimeSpan.FromMilliseconds(100);
    private const int ExpressionMs = 4000;
    private const int FarewellAmbientPauseSeconds = 30;

    // True from Serene's start, and again when the user starts the 3D; the next ready 3D is greeted once.
    // An automatic restart after a crash, a display change or a new snapshot does not greet again.
    private bool greetingPending = true;
    private DispatcherTimer? greetingTimer;
    private bool farewellInProgress;
    private TimerWindow? timerWindow;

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

    // Gestures start only from standing idle: a walking or seated character stands first. Each wait has a limit, so
    // the power icon never hangs on the 3D.
    private async Task WaveAsync()
    {
        SendCompanionCommand(CommandVerbs.AmbientPause, new CharacterCommandArgs { Seconds = FarewellAmbientPauseSeconds });
        if (CurrentCharacterAction() != CharacterActions.Idle)
        {
            CommandResultPayload stand = await runtimeLink.SendCommandAsync(CommandVerbs.ActionIdle, null, cancellationToken: lifetime.Token);
            if (ResultStatus.IsFinal(stand.Status) && stand.Status != ResultStatus.Completed)
            {
                sessionLog.Append($"Farewell: could not stand up ({stand.Status} {stand.Reason}).");
                return;
            }
            if (!await WaitForActionAsync(action => action == CharacterActions.Idle, StandUpTimeout)) return;
        }
        CommandResultPayload wave = await runtimeLink.SendCommandAsync(CommandVerbs.ActionGesture,
            new CharacterCommandArgs { Name = Gestures.Wave }, cancellationToken: lifetime.Token);
        if (wave.Status != ResultStatus.Accepted)
        {
            sessionLog.Append($"Farewell: wave not played ({wave.Status} {wave.Reason}).");
            return;
        }
        // Until the wave has played (the state leaves "gesturing"), at most WaveTimeout.
        await WaitForActionAsync(action => action == CharacterActions.Gesturing, TimeSpan.FromSeconds(1));
        await WaitForActionAsync(action => action != CharacterActions.Gesturing, WaveTimeout);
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

    private void ShowTimerWindow()
    {
        if (timerWindow is null)
        {
            timerWindow = new TimerWindow(settingsStrings);
            timerWindow.Announced += AnnounceTimer;
        }
        timerWindow.ShowInFront();
    }

    // A countdown or a pomodoro phase ended: a sound, the window comes up, and the character says it.
    private void AnnounceTimer(string line)
    {
        SystemSounds.Exclamation.Play();
        timerWindow?.ShowWithoutFocus();
        if (renderer.IsRunning) SayLine(line, Expressions.Happy);
    }

    private void CloseCompanions()
    {
        greetingTimer?.Stop();
        timerWindow?.CloseForExit();
        timerWindow = null;
    }
}
