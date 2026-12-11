#nullable enable
namespace Serene.Desktop;

// Command line for the Unity renderer. The room needs none (Lively starts the same exe without arguments).
// Mascot mode: Unity's per-pixel transparent window needs Direct3D 11 (the default is 12) and a borderless start.
internal static class RendererLaunchArguments
{
    public const string MascotFlag = "-serene-mascot";

    public static string? For(bool mascotMode) =>
        mascotMode ? MascotFlag + " -force-d3d11 -popupwindow -screen-fullscreen 0" : null;
}
