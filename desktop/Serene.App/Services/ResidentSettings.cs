#nullable enable
namespace Serene.Desktop;

// How Serene behaves as a resident (tray) app. Stored in settings.json under "resident".
// Start-with-Windows is not stored here: the Windows Run key is the single source of truth (AutostartRegistration).
internal sealed record ResidentSettings
{
    // The window close button hides Serene to the notification area; Exit is in the tray menu.
    public bool CloseToTray { get; init; } = true;

    // Start the 3D renderer when Serene starts (manual launch and start with Windows).
    public bool LaunchRendererOnStart { get; init; }

    // Show only the character on a transparent, always-on-top window instead of the room.
    public bool MascotMode { get; init; }
}
