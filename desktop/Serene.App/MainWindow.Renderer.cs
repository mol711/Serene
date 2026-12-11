#nullable enable
using System.ComponentModel;
using System.Diagnostics;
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

    private async Task RunRendererAsync(string executablePath, Window? dialogOwner = null)
    {
        if (!CanStartRenderer) return;
        bool restartScheduled = false;
        try
        {
            bool mascot = residentSettings.MascotMode;
            RendererExit exit = await renderer.RunAsync(executablePath, () =>
            {
                rendererStatusText = settingsStrings.DevRendererRunning;
                mascotBubble?.SetMascotRunning(mascot);
                NotifyDeveloperStateChanged();
            }, RendererLaunchArguments.For(mascot));
            sessionLog.Append($"Renderer exited (code {exit.ExitCode}, stopRequested {exit.StopRequested}).");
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
            mascotBubble?.SetMascotRunning(false);
            NotifyDeveloperStateChanged();
            if (!restartScheduled) TryResumeRenderer();
        }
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
    private void RestartRendererForModeChange()
    {
        if (renderer.ExecutablePath is not string path) return;
        sessionLog.Append($"Display mode changed (mascot {residentSettings.MascotMode}); restarting the renderer.");
        if (RequestRendererStop()) resumeRendererPath = path;
    }

    private bool CanStartRenderer => !sessionLocked && !renderer.IsRunning && !wallpaperRequested && !wallpaperApplied;

}
