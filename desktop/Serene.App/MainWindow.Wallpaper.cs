#nullable enable
using System.Windows;

namespace Serene.Desktop;

public partial class MainWindow
{
    private async void ApplyWallpaper_Click(object sender, RoutedEventArgs e) =>
        await UpdateWallpaperAsync(locked: false, requested: true);

    private async void CloseWallpaper_Click(object sender, RoutedEventArgs e) =>
        await UpdateWallpaperAsync(locked: sessionLocked, requested: false);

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
            UpdateRendererStartButton();
            TryResumeRenderer();
        }
    }

    private async Task<bool> RunWallpaperCommandAsync(bool apply)
    {
        if (apply && renderer.IsRunning)
        {
            WallpaperStatus.Text = "先に通常ウィンドウの3Dを終了してください";
            return false;
        }
        ApplyWallpaperButton.IsEnabled = false;
        CloseWallpaperButton.IsEnabled = false;
        WallpaperStatus.Text = "Livelyに指示を送っています…";
        try
        {
            var result = await wallpaper.ExecuteAsync(apply);
            WallpaperStatus.Text = result.Message;
            return result.Success;
        }
        finally
        {
            ApplyWallpaperButton.IsEnabled = true;
            CloseWallpaperButton.IsEnabled = true;
        }
    }
}
