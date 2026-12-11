#nullable enable
namespace Serene.Desktop;

// Command line for the Unity renderer. The room needs none (Lively starts the same exe without arguments).
// Mascot mode: Unity's per-pixel transparent window needs Direct3D 11 (the default is 12) and a borderless start.
internal static class RendererLaunchArguments
{
    public const string MascotFlag = "-serene-mascot";

    public static string? For(bool mascotMode) =>
        mascotMode ? MascotFlag + " -force-d3d11 -popupwindow -screen-fullscreen 0" : null;

    // The mode of a running renderer, read from its command line; null when the command line is unknown.
    public static bool? IsMascot(string? commandLine) =>
        commandLine is null
            ? null
            : commandLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Any(token => string.Equals(token.Trim('"'), MascotFlag, StringComparison.OrdinalIgnoreCase));

    // A renderer Serene took over after a crash may run in the other mode than the setting (the mode was changed
    // while it ran, or the setting file was edited). An unknown mode also counts as different: start it again.
    public static bool NeedsModeRestart(bool? runningMascot, bool mascotSetting) => runningMascot != mascotSetting;
}
