#nullable enable
using System.ComponentModel;
using System.IO;
using System.Security;
using System.Windows;

namespace Serene.Desktop;

// Resident (tray) behavior: notification-area icon, close-to-tray, the exit flow that stops 3D first,
// start with Windows, and starting 3D together with Serene.
public partial class MainWindow
{
    private static readonly TimeSpan RendererGracefulExitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RendererKillTimeout = TimeSpan.FromSeconds(3);

    private ResidentSettings residentSettings = new();
    private AutostartRegistration? autostart;
    private TrayIconService? trayIcon;
    private bool exitRequested;   // the user chose to exit (tray menu, or close with close-to-tray off)
    private bool exitReady;       // 3D has stopped; the window may close now
    private bool exitInProgress;
    private bool trayNoticeShown;

    // Set by App for "--startup": the window is created minimized and hidden once it has loaded.
    internal bool StartHidden { get; set; }

    private void InitializeResident()
    {
        residentSettings = settings.LoadResidentSettings(message => sessionLog.Append("Settings " + message));
        if (Environment.ProcessPath is not string executablePath) return;

        autostart = new AutostartRegistration(new RegistryRunKeyStore(), executablePath);
        try
        {
            if (autostart.RepairIfMoved())
                sessionLog.Append("Autostart registration pointed elsewhere; updated to this executable.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            sessionLog.Append($"Could not check the autostart registration ({ex.GetType().Name}).");
        }
    }

    // Runs at the end of OnLoaded.
    private void StartResident()
    {
        try
        {
            trayIcon = new TrayIconService(
                settingsStrings,
                () => new TrayMenuState(CanStartRenderer, renderer.IsRunning || pendingRendererRestart is not null,
                    residentSettings.DisplayMode, CanMoveDisplay),
                new TrayActions(
                    OpenChat: ShowChatWindow,
                    OpenSettings: OpenSettingsWindow,
                    StartRenderer: StartRendererFromTray,
                    StopRenderer: () => ((ISettingsHost)this).StopRenderer(),
                    SetDisplayMode: SetDisplayModeFromTray,
                    MoveDisplay: MoveDisplayToNextMonitor,
                    Exit: RequestExit));
        }
        catch (Exception ex) when (ex is Win32Exception or System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            // Without a tray icon the window must stay reachable: close-to-tray and hidden start are skipped.
            sessionLog.Append($"Could not create the tray icon ({ex.GetType().Name}).");
            trayIcon = null;
        }
        InitializeCharacterIcon();

        if (StartHidden)
        {
            StartHidden = false;
            WindowState = WindowState.Normal;
            ShowInTaskbar = true;
            if (trayIcon is not null) Hide();
            else Activate();
        }

        // Take over a 3D left running by a crashed Serene before deciding to start one.
        bool adopted = TryAdoptRunningRenderer();
        if (!adopted && residentSettings.LaunchRendererOnStart) TryAutoStartRenderer();
    }

    private void ShowChatWindow() => ActivateFromOtherInstance();

    private void HideToTray()
    {
        Hide();
        if (trayNoticeShown) return;
        trayNoticeShown = true;
        trayIcon?.ShowNotice(settingsStrings.TrayHiddenNoticeTitle, settingsStrings.TrayHiddenNotice);
    }

    // Tray menu "Serene を終了".
    internal void RequestExit()
    {
        exitRequested = true;
        if (exitInProgress) return;
        Close();
    }

    // Windows is signing out or shutting down: do not hide or wait, just ask 3D to close.
    internal void PrepareForSessionEnd()
    {
        exitRequested = true;
        exitReady = true;
        resumeRendererPath = null;
        CancelPendingRendererRestart();
        try { renderer.RequestStop(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        EndDisplay();
        sessionLog.Append("Windows session is ending.");
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (fatalShutdownRequested || exitReady) return;

        if (!exitRequested && residentSettings.CloseToTray && trayIcon is not null)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        exitRequested = true;
        if (!renderer.IsRunning && pendingRendererRestart is null) return;

        e.Cancel = true;
        _ = ExitAfterRendererStopsAsync();
    }

    // Stops 3D (asks first, kills after the timeout), then closes the window and the app.
    private async Task ExitAfterRendererStopsAsync()
    {
        if (exitInProgress) return;
        exitInProgress = true;
        resumeRendererPath = null;
        CancelPendingRendererRestart();
        rendererStatusText = settingsStrings.ExitWaitingRenderer;
        NotifyDeveloperStateChanged();
        sessionLog.Append("Exit: waiting for the renderer to close.");

        try
        {
            bool graceful = await renderer.StopAndWaitAsync(RendererGracefulExitTimeout, RendererKillTimeout);
            sessionLog.Append(graceful ? "Exit: renderer closed." : "Exit: renderer did not close in time and was stopped.");
        }
        catch (Exception ex)
        {
            sessionLog.Append($"Exit: error stopping renderer ({ex.GetType().Name}).");
        }
        finally
        {
            exitReady = true;
            exitInProgress = false;
            if (!isClosed) Close();
        }
    }

    private void StartRendererFromTray()
    {
        if (!CanStartRenderer) return;
        if (RendererExecutableResolver.TryResolve(options.RendererExecutable) is null)
        {
            // The file dialog needs a visible owner.
            ShowChatWindow();
        }
        StartRendererCore(this);
    }

    private void TryAutoStartRenderer()
    {
        if (!CanStartRenderer) return;
        string? resolved = RendererExecutableResolver.TryResolve(options.RendererExecutable);
        if (resolved is null)
        {
            sessionLog.Append("Launch 3D on start: renderer executable not found.");
            RecordStatusError(settingsStrings.ErrorRendererAutoStartNotFound);
            return;
        }
        rendererRestartPolicy.Reset();
        _ = RunRendererAsync(resolved);
    }

    ResidentViewState ISettingsHost.GetResidentState()
    {
        bool startWithWindows = false;
        bool available = autostart is not null;
        if (autostart is not null)
        {
            try { startWithWindows = autostart.IsEnabled; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
            {
                available = false;
                sessionLog.Append($"Could not read the autostart registration ({ex.GetType().Name}).");
            }
        }
        return new ResidentViewState(startWithWindows, available, residentSettings.CloseToTray, residentSettings.LaunchRendererOnStart,
            residentSettings.DisplayMode, residentSettings.AutoMascot, residentSettings.PowerAction, residentSettings.TextEditor,
            residentSettings.TimerWallpaper, residentSettings.TimerMascot);
    }

    ResidentSaveResult ISettingsHost.SetStartWithWindows(bool enabled)
    {
        if (autostart is null) return new ResidentSaveResult(false, settingsStrings.ResidentAutostartFailed);
        try
        {
            if (enabled) autostart.Enable();
            else autostart.Disable();
            sessionLog.Append(enabled ? "Autostart enabled." : "Autostart disabled.");
            return new ResidentSaveResult(true, settingsStrings.ResidentSaved);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            sessionLog.Append($"Could not change the autostart registration ({ex.GetType().Name}).");
            return new ResidentSaveResult(false, settingsStrings.ResidentAutostartFailed);
        }
    }

    ResidentSaveResult ISettingsHost.SaveResidentSettings(ResidentSettings next)
    {
        (bool textEditorValid, _, _) = TextEditorLauncher.Validate(next.TextEditor);
        if (!textEditorValid)
            return new ResidentSaveResult(false, settingsStrings.ResidentSaveFailed);

        try
        {
            settings.SaveResidentSettings(next);
            bool displayChanged = next.DisplayMode != residentSettings.DisplayMode || next.AutoMascot != residentSettings.AutoMascot;
            bool timerChanged = next.TimerWallpaper != residentSettings.TimerWallpaper || next.TimerMascot != residentSettings.TimerMascot;
            residentSettings = next;
            if (displayChanged) SendDisplayMode();
            if (timerChanged) PresentPomodoro(reason: TimerPresentReason.SettingChanged);
            return new ResidentSaveResult(true, settingsStrings.ResidentSaved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sessionLog.Append($"Could not save resident settings ({ex.GetType().Name}).");
            return new ResidentSaveResult(false, settingsStrings.ResidentSaveFailed);
        }
    }
}
