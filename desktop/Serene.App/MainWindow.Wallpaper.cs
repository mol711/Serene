#nullable enable

namespace Serene.Desktop;

public partial class MainWindow
{
    Task ISettingsHost.ApplyWallpaperAsync() => UpdateWallpaperAsync(locked: false, requested: true);

    Task ISettingsHost.CloseWallpaperAsync() => UpdateWallpaperAsync(locked: sessionLocked, requested: false);

    private async Task UpdateWallpaperAsync(bool locked, bool? requested = null)
    {
        await wallpaperCommandGate.WaitAsync();
        try
        {
            if (!IsLoaded) return;
            if (requested is bool manualChoice)
            {
                wallpaperRequested = manualChoice;
                locked = sessionLocked;
                if (manualChoice && locked) return;
                if (await RunWallpaperCommandAsync(manualChoice)) wallpaperApplied = manualChoice;
                else if (manualChoice) wallpaperRequested = wallpaperApplied;
                return;
            }
            // Session state may have changed while this request waited for the gate.
            bool shouldApply = wallpaperRequested && !sessionLocked;
            if (shouldApply != wallpaperApplied && await RunWallpaperCommandAsync(shouldApply))
                wallpaperApplied = shouldApply;
        }
        finally
        {
            wallpaperCommandGate.Release();
            NotifyDeveloperStateChanged();
            TryResumeRenderer();
        }
    }

    private async Task<bool> RunWallpaperCommandAsync(bool apply)
    {
        if (apply && renderer.IsRunning)
        {
            wallpaperStatusText = settingsStrings.DevWallpaperStopRendererFirst;
            NotifyDeveloperStateChanged();
            return false;
        }
        isWallpaperBusy = true;
        wallpaperStatusText = settingsStrings.DevWallpaperSending;
        NotifyDeveloperStateChanged();
        try
        {
            var result = await wallpaper.ExecuteAsync(apply);
            wallpaperStatusText = result.Message;
            NotifyDeveloperStateChanged();
            return result.Success;
        }
        finally
        {
            isWallpaperBusy = false;
            NotifyDeveloperStateChanged();
        }
    }
}
