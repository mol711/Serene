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
        try
        {
            int exitCode = await renderer.RunAsync(executablePath, () =>
            {
                rendererStatusText = settingsStrings.DevRendererRunning;
                NotifyDeveloperStateChanged();
            });
            rendererStatusText = exitCode == 0
                ? settingsStrings.DevRendererStopped
                : settingsStrings.FormatRendererExited(exitCode);
            if (exitCode != 0)
                RecordStatusError(settingsStrings.FormatErrorRendererExited(exitCode));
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
            NotifyDeveloperStateChanged();
            TryResumeRenderer();
        }
    }

    void ISettingsHost.StopRenderer()
    {
        resumeRendererPath = null;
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

    private bool CanStartRenderer => !sessionLocked && !renderer.IsRunning && !wallpaperRequested && !wallpaperApplied;

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!renderer.IsRunning) return;
        e.Cancel = true;
        MessageBox.Show(this, settingsStrings.DevCloseBeforeExitMessage, options.DisplayName);
    }
}
