#nullable enable
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Where Serene's desktop icons (power, settings, chat; ticket F2-4) are shown. No WPF types, so the tests check it.
internal enum DesktopIconPlacement
{
    Hidden,
    // Top left and bottom right of the primary monitor, just above the desktop.
    Wallpaper,
    // Power, settings and chat in a column at the top left of the character box, above every window. Once shown they
    // stay where they are until hidden (the box width follows every motion).
    Mascot,
    // The character is being dragged: hide at once (the icons would trail behind it).
    HideNow,
    // The cursor left the character: hide after a moment, unless it is on an icon (or the power menu is open).
    HideSoon
}

internal static class DesktopIconPolicy
{
    // Long enough to move the cursor from the character to an icon.
    public static readonly TimeSpan HideDelay = TimeSpan.FromSeconds(0.8);

    public static DesktopIconPlacement For(bool rendererRunning, RoomState? room)
    {
        if (!rendererRunning || room is null) return DesktopIconPlacement.Hidden;
        return room.DisplayMode switch
        {
            DisplayModes.Wallpaper => DesktopIconPlacement.Wallpaper,
            DisplayModes.Mascot => room.MascotDragging == true ? DesktopIconPlacement.HideNow
                : room.MascotHover == true && room.MascotBox is { Width: > 0, Height: > 0 } ? DesktopIconPlacement.Mascot
                : DesktopIconPlacement.HideSoon,
            _ => DesktopIconPlacement.Hidden
        };
    }

    // "表示を切り替える": by the mode the user chose (the shown one may be the automatic mascot of the wallpaper).
    public static string ToggledDisplayMode(string requested) =>
        requested == DisplayModes.Mascot ? DisplayModes.Wallpaper : DisplayModes.Mascot;
}
