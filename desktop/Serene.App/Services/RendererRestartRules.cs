#nullable enable
namespace Serene.Desktop;

// Decides whether Serene should start the renderer again after it ended on its own.
// Exit code 0 means the user closed the Unity window, so it stays closed.
// Exits that Serene requested (stop button, PC lock, app exit) are handled by their own flows.
internal static class RendererRestartRules
{
    public static bool ShouldRestart(RendererExit exit, bool appClosing) =>
        !appClosing && !exit.StopRequested && exit.ExitCode != 0;
}
