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

    public bool MascotMode => DisplayMode == DisplayModes.Mascot;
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
