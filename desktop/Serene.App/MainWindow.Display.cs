#nullable enable
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Display modes on the app side (2026-12-14, Lively removed): the renderer switches between room, wallpaper and mascot
// while it runs. Serene tells it the chosen mode (display.set) and follows the mode it shows (room.displayMode):
// the speech bubble only for the mascot, and while the mascot is out, the room's still image as the Windows wallpaper.
public partial class MainWindow
{
    private string? shownDisplayMode;

    // The chosen mode and the automatic switch, to the running renderer (on connection and on every change).
    private void SendDisplayMode()
    {
        if (!runtimeLink.IsConnected) return;
        string mode = residentSettings.DisplayMode;
        bool autoMascot = residentSettings.AutoMascot;
        _ = SendDisplayModeAsync(mode, autoMascot);
    }

    private async Task SendDisplayModeAsync(string mode, bool autoMascot)
    {
        try
        {
            CommandResultPayload result = await runtimeLink.SendCommandAsync(CommandVerbs.DisplaySet,
                new CharacterCommandArgs { DisplayMode = mode, AutoMascot = autoMascot }, cancellationToken: lifetime.Token);
            sessionLog.Append($"Display: {mode} (auto mascot {autoMascot}) -> {result.Status}" +
                (result.Reason is null ? "" : $" ({result.Reason})"));
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
            sessionLog.Append($"Display: {mode} not confirmed ({ex.GetType().Name}).");
        }
    }

    private void SetDisplayModeFromTray(string mode)
    {
        if (!DisplayModes.IsKnown(mode) || mode == residentSettings.DisplayMode) return;
        ((ISettingsHost)this).SaveResidentSettings(residentSettings with { DisplayMode = mode });
    }

    // room.displayMode from the renderer's state (snapshot or change).
    private void FollowShownDisplayMode()
    {
        RoomState? room = runtimeLink.IsConnected ? runtimeLink.State?.Room : null;
        string? mode = room?.DisplayMode;
        if (mode is null || mode == shownDisplayMode && mode != DisplayModes.Mascot) return;
        shownDisplayMode = mode;
        mascotBubble?.SetMascotRunning(mode == DisplayModes.Mascot && renderer.IsRunning);
        switch (mode)
        {
            case DisplayModes.Mascot:
                if (!string.IsNullOrEmpty(room!.StillImagePath))
                {
                    wallpaper.Apply(room.StillImagePath);
                    ShowMascotWallpaper(room.StillImagePath, save: true);
                }
                break;
            case DisplayModes.Room:
                wallpaper.Restore();
                break;
            // Wallpaper: the room covers the Windows wallpaper; the still image stays for the next time the mascot
            // comes out, so the desktop does not flash.
        }
        UpdateDesktopIcons();
    }

    // The renderer stopped, or Serene is closing: the user's own wallpaper comes back.
    private void EndDisplay()
    {
        shownDisplayMode = null;
        mascotBubble?.SetMascotRunning(false);
        HideDesktopIcons();
        wallpaper.Restore();
    }
}
