#nullable enable
using Serene.Display;

namespace Serene.Desktop;

// Command line for the Unity renderer: the display mode it starts in and whether a window over the wallpaper turns
// the character into the mascot. The renderer switches modes while it runs (display.set), so every start gets
// Direct3D 11 (the mascot's per-pixel transparent window needs it; the default is 12) and a windowed start.
internal static class RendererLaunchArguments
{
    public static string For(string displayMode, bool autoMascot) =>
        $"{DisplayLaunchOptions.ModeFlag} {Normalize(displayMode)} {DisplayLaunchOptions.AutoMascotFlag} {(autoMascot ? 1 : 0)}" +
        " -force-d3d11 -screen-fullscreen 0";

    private static string Normalize(string displayMode) =>
        DisplayLaunchOptions.TryParse(displayMode, out DisplayMode mode) ? DisplayLaunchOptions.Name(mode) : "room";

    // A renderer Serene took over after a crash can switch modes only if it was started by this version
    // (with the display flag and Direct3D 11). One started by an older Serene is started again.
    public static bool CanSwitchAtRuntime(string? commandLine)
    {
        if (commandLine is null) return false;
        string[] tokens = commandLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(token => token.Trim('"')).ToArray();
        return tokens.Any(token => string.Equals(token, DisplayLaunchOptions.ModeFlag, StringComparison.OrdinalIgnoreCase)) &&
            tokens.Any(token => string.Equals(token, "-force-d3d11", StringComparison.OrdinalIgnoreCase));
    }
}
