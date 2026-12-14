#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace Serene.Desktop;

public partial class MainWindow
{
    void ISettingsHost.StartRenderer(Window owner) => StartRendererCore(owner);

    private void StartRendererCore(Window owner)
    {
        if (!CanStartRenderer) return;
        // A manual start clears the crash history and any pending automatic restart.
        CancelPendingRendererRestart();
        rendererRestartPolicy.Reset();
        string? resolved = RendererExecutableResolver.TryResolve(options.RendererExecutable);
        if (resolved is not null)
        {
            _ = RunRendererAsync(resolved, owner);
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = settingsStrings.DevRendererFileDialogTitle,
            Filter = settingsStrings.DevRendererFileDialogFilter,
            FileName = RendererExecutableResolver.ExecutableFileName
        };
        if (dialog.ShowDialog(owner) == true) _ = RunRendererAsync(dialog.FileName, owner);
    }

    // adopt: a renderer that is already running (see TryAdoptRunningRenderer); it skips the start checks.
    private async Task RunRendererAsync(string executablePath, Window? dialogOwner = null, Process? adopt = null)
    {
        if (adopt is null && !CanStartRenderer) return;
        bool restartScheduled = false;
        RendererResponsivenessWatch? responsiveness = null;
        try
        {
            // A started renderer runs in the current setting's mode; a taken-over one in the mode it was started with.
            bool? adoptedMascot = adopt is null
                ? null
                : RendererLaunchArguments.IsMascot(RendererProcessService.TryReadCommandLine(adopt));
            bool mascot = adopt is null ? residentSettings.MascotMode : adoptedMascot == true;
            // Unity's log for this run (a taken-over renderer keeps writing where it was started).
            string? runLog = adopt is null ? PrepareRendererRunLog(mascot) : null;
            string? launchArguments = RendererLaunchArguments.For(mascot);
            if (runLog is not null) launchArguments = RendererRunLogs.WithLogFile(launchArguments, runLog);
            Action onStarted = () =>
            {
                string mode = adopt is null ? (mascot ? "mascot" : "room") : (adoptedMascot is null ? "unknown" : mascot ? "mascot" : "room");
                sessionLog.Append(adopt is null
                    ? $"Renderer started (pid {renderer.ProcessId?.ToString() ?? "?"}, mode {mode}, log {(runLog is null ? "Player.log" : Path.GetFileName(runLog))})."
                    : $"Renderer taken over (pid {renderer.ProcessId?.ToString() ?? "?"}, mode {mode}).");
                if (renderer.ProcessId is int pid)
                    responsiveness = RendererResponsivenessWatch.Start(pid, DateTimeOffset.Now,
                        RendererRunLogs.DirectoryFor(options.SettingsDirectory), message => sessionLog.Append(message));
                rendererStatusText = settingsStrings.DevRendererRunning;
                mascotBubble?.SetMascotRunning(mascot);
                NotifyDeveloperStateChanged();
                if (adopt is not null && RendererLaunchArguments.NeedsModeRestart(adoptedMascot, residentSettings.MascotMode))
                    RestartRendererInCurrentMode(
                        $"Taken-over renderer runs in another mode (mascot {adoptedMascot?.ToString() ?? "unknown"}, setting {residentSettings.MascotMode}); restarting it.");
            };
            RendererExit exit = adopt is null
                ? await renderer.RunAsync(executablePath, onStarted, launchArguments)
                : await renderer.AttachAsync(adopt, executablePath, onStarted);
            responsiveness?.Dispose();
            // A run Serene did not end (crash, or the window closed by hand) keeps its log apart from normal runs.
            if (runLog is not null && (!exit.StopRequested || exit.ExitCode != 0))
                runLog = RendererRunLogs.MarkUnexpected(runLog, message => sessionLog.Append(message));
            sessionLog.Append($"Renderer exited (code {exit.ExitCode}, stopRequested {exit.StopRequested})" +
                (exit.ExitCode == 0 ? "" : $" = {RendererRunLogs.DescribeExitCode(exit.ExitCode)}") +
                (runLog is null ? "." : $"; log {Path.GetFileName(runLog)}."));
            rendererStatusText = exit.ExitCode == 0
                ? settingsStrings.DevRendererStopped
                : settingsStrings.FormatRendererExited(exit.ExitCode);
            if (exit.ExitCode != 0)
                RecordStatusError(settingsStrings.FormatErrorRendererExited(exit.ExitCode));
            if (RendererRestartRules.ShouldRestart(exit, lifetime.IsCancellationRequested || exitRequested))
                restartScheduled = ScheduleRendererRestart(executablePath);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
        {
            rendererStatusText = settingsStrings.DevRendererStartFailed;
            RecordStatusError(settingsStrings.ErrorRendererStartFailed);
            Window owner = dialogOwner is { IsLoaded: true } ? dialogOwner : this;
            MessageBox.Show(owner, settingsStrings.FormatRendererStartFailedDialog(ex.Message), options.DisplayName);
        }
        finally
        {
            responsiveness?.Dispose();
            mascotBubble?.SetMascotRunning(false);
            NotifyDeveloperStateChanged();
            if (!restartScheduled) TryResumeRenderer();
        }
    }

    // Path for Unity's log of the run about to start, after old run logs are pruned; null when the folder cannot be
    // made (Unity then writes its usual Player.log).
    private string? PrepareRendererRunLog(bool mascot)
    {
        try
        {
            Directory.CreateDirectory(RendererRunLogs.DirectoryFor(options.SettingsDirectory));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sessionLog.Append($"Could not make the renderer log folder: {ex.Message}");
            return null;
        }
        RendererRunLogs.Prune(options.SettingsDirectory, message => sessionLog.Append(message));
        return RendererRunLogs.NewPath(options.SettingsDirectory, DateTimeOffset.Now, mascot);
    }

    // Starts the renderer again after a crash with backoff. Returns false when the crash limit stopped automatic restarts.
    private bool ScheduleRendererRestart(string executablePath)
    {
        if (!rendererRestartPolicy.TryRecordCrash(out TimeSpan delay))
        {
            sessionLog.Append("Renderer crashed too often; automatic restart stopped.");
            rendererStatusText = settingsStrings.DevRendererRestartStopped;
            RecordStatusError(settingsStrings.ErrorRendererRestartLimit);
            return false;
        }

        CancelPendingRendererRestart();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        pendingRendererRestart = cancellation;
        rendererStatusText = settingsStrings.FormatRendererRestarting(delay);
        sessionLog.Append($"Renderer restart scheduled in {delay.TotalSeconds:0} s.");
        _ = RestartRendererAfterDelayAsync(executablePath, delay, cancellation);
        return true;
    }

    private async Task RestartRendererAfterDelayAsync(string executablePath, TimeSpan delay, CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(delay, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(pendingRendererRestart, cancellation)) pendingRendererRestart = null;
            cancellation.Dispose();
        }

        if (sessionLocked)
        {
            // Resume on unlock through the normal lock/unlock flow.
            resumeRendererPath = executablePath;
            return;
        }
        if (!CanStartRenderer) return;
        sessionLog.Append("Restarting renderer after crash.");
        await RunRendererAsync(executablePath);
    }

    private void CancelPendingRendererRestart()
    {
        CancellationTokenSource? pending = pendingRendererRestart;
        pendingRendererRestart = null;
        if (pending is null) return;
        try { pending.Cancel(); } catch (ObjectDisposedException) { }
    }

    void ISettingsHost.StopRenderer()
    {
        resumeRendererPath = null;
        if (pendingRendererRestart is not null)
        {
            CancelPendingRendererRestart();
            rendererStatusText = settingsStrings.DevRendererStopped;
            NotifyDeveloperStateChanged();
        }
        RequestRendererStop();
    }

    private bool RequestRendererStop()
    {
        if (!renderer.IsRunning || renderer.StopRequested) return false;
        try
        {
            bool requested = renderer.RequestStop();
            rendererStatusText = requested ? settingsStrings.DevRendererStopWaiting : settingsStrings.DevRendererCheckWindow;
            NotifyDeveloperStateChanged();
            return requested;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            rendererStatusText = settingsStrings.DevRendererStopRequestFailed;
            NotifyDeveloperStateChanged();
            Debug.WriteLine(ex.Message);
            return false;
        }
    }

    private void TryResumeRenderer()
    {
        if (!CanStartRenderer || resumeRendererPath is not string path) return;
        resumeRendererPath = null;
        _ = RunRendererAsync(path);
    }

    // Room and mascot are the same exe with different arguments: stop it and start it again in the new mode.
    private void RestartRendererForModeChange() =>
        RestartRendererInCurrentMode($"Display mode changed (mascot {residentSettings.MascotMode}); restarting the renderer.");

    // The start after the stop runs from RunRendererAsync's finally, or from ShowRuntimeLink when the pipe
    // is still connected at that moment (CanStartRenderer waits for it to close).
    private void RestartRendererInCurrentMode(string reason)
    {
        if (renderer.ExecutablePath is not string path) return;
        sessionLog.Append(reason);
        if (RequestRendererStop()) resumeRendererPath = path;
    }

    // A connected 3D that Serene does not manage (Unity Editor Play, or one Serene could not take over) also blocks
    // starting another: both would use the same pipe.
    private bool CanStartRenderer => !sessionLocked && !renderer.IsRunning && !runtimeLink.IsConnected &&
        !wallpaperRequested && !wallpaperApplied;

    // After Serene itself crashed, the 3D it started keeps running and reconnects to the new Serene.
    // Take it over so the stop button, the exit flow and PC lock handling reach it.
    private bool TryAdoptRunningRenderer()
    {
        if (renderer.IsRunning) return false;
        string? path = RendererExecutableResolver.TryResolve(options.RendererExecutable);
        if (path is null) return false;
        Process? existing;
        try { existing = RendererProcessService.FindRunning(path); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            sessionLog.Append($"Could not look for a running renderer ({ex.GetType().Name}).");
            return false;
        }
        if (existing is null) return false;
        sessionLog.Append($"Took over the running renderer (pid {existing.Id}).");
        _ = RunRendererAsync(path, adopt: existing);
        return true;
    }

}
