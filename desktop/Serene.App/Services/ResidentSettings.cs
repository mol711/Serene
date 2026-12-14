#nullable enable
using Serene.Shared.Contract;

namespace Serene.Desktop;

// How Serene behaves as a resident (tray) app. Stored in settings.json under "resident".
// Start-with-Windows is not stored here: the Windows Run key is the single source of truth (AutostartRegistration).
internal sealed record ResidentSettings
{
    // The window close button hides Serene to the notification area; Exit is in the tray menu.
    public bool CloseToTray { get; init; } = true;

    // Start the 3D renderer when Serene starts (manual launch and start with Windows).
    public bool LaunchRendererOnStart { get; init; }

    // How the 3D is shown (DisplayModes): room = an ordinary window, wallpaper = the room on the desktop above the
    // icons, mascot = only the character on a transparent always-on-top window. The renderer switches while it runs.
    public string DisplayMode { get; init; } = DisplayModes.Room;

    // Wallpaper only: when another app's window comes over the wallpaper, the character comes out as the mascot,
    // and goes back into the wallpaper when the desktop is clear again.
    public bool AutoMascot { get; init; } = true;

    public bool MascotMode => DisplayMode == DisplayModes.Mascot;
}
