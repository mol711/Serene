#nullable enable
using Serene.Shared.Contract;

namespace Serene.Desktop;

// How Serene behaves as a resident (tray) app. Stored in settings.json under "resident".
// Start-with-Windows is not stored here: the Windows Run key is the single source of truth (AutostartRegistration).
internal sealed record ResidentSettings
{
    // The window close button hides Serene to the notification area; Exit is in the tray menu.
    public bool CloseToTray { get; init; } = true;

    // Start the 3D renderer when Serene starts (manual launch and start with Windows). On by default (2026-12-17).
    public bool LaunchRendererOnStart { get; init; } = true;

    // How the 3D is shown (DisplayModes): room = an ordinary window, wallpaper = the room on the desktop above the
    // icons, mascot = only the character on a transparent always-on-top window. The renderer switches while it runs.
    public string DisplayMode { get; init; } = DisplayModes.Room;

    // Wallpaper only: when another app's window comes over the wallpaper, the character comes out as the mascot,
    // and goes back into the wallpaper when the desktop is clear again.
    public bool AutoMascot { get; init; } = true;

    // What the power icon (wallpaper and mascot, ticket F2-4) does when pressed (PowerActions). Quits Serene by
    // default (2026-12-17); the menu is still one of the choices.
    public string PowerAction { get; init; } = PowerActions.QuitSerene;

    // What a click on the papers on the desk (wallpaper, room.touched) opens: a URI, a program or a path
    // (TextEditorLauncher). Obsidian by default (2026-12-17).
    public string TextEditor { get; init; } = TextEditorLauncher.Default;

    // How the pomodoro timer is shown in the wallpaper and in the mascot (TimerDisplays, 2026-12-18): its own window,
    // or a small panel on the 3D (top right of the wallpaper's monitor; top right of the mascot's monitor, which the
    // mascot window covers). The room window always uses the timer window.
    public string TimerWallpaper { get; init; } = TimerDisplays.Overlay;
    public string TimerMascot { get; init; } = TimerDisplays.Overlay;

    public bool MascotMode => DisplayMode == DisplayModes.Mascot;
}

internal static class TimerDisplays
{
    public const string Window = "window";
    public const string Overlay = "overlay";

    public static bool IsKnown(string? value) => value is Window or Overlay;
}

// Where the pomodoro timer goes in the display mode shown now. No WPF types, so the tests check it.
internal enum TimerPlacement
{
    Window,
    // Top right of the wallpaper's monitor, just above the desktop (ordinary windows cover it).
    WallpaperOverlay,
    // Top right of the monitor the mascot is on, above every window.
    MascotOverlay
}

internal static class TimerPlacementPolicy
{
    public static TimerPlacement For(bool rendererRunning, string? shownDisplayMode, ResidentSettings settings)
    {
        if (!rendererRunning) return TimerPlacement.Window;
        return shownDisplayMode switch
        {
            DisplayModes.Wallpaper when settings.TimerWallpaper == TimerDisplays.Overlay => TimerPlacement.WallpaperOverlay,
            DisplayModes.Mascot when settings.TimerMascot == TimerDisplays.Overlay => TimerPlacement.MascotOverlay,
            _ => TimerPlacement.Window
        };
    }
}

// U-10 (2026-12-14): the power icon shows a menu, closes 3D, quits Serene (default since 2026-12-17) or switches
// wallpaper and mascot.
internal static class PowerActions
{
    public const string Menu = "menu";
    public const string CloseRenderer = "closeRenderer";
    public const string QuitSerene = "quitSerene";
    public const string ToggleDisplay = "toggleDisplay";

    public static bool IsKnown(string? value) =>
        value is Menu or CloseRenderer or QuitSerene or ToggleDisplay;
}
