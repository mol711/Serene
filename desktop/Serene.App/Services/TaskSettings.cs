#nullable enable
using System.IO;

namespace Serene.Desktop;

internal static class TaskCliIds
{
    public const string Antigravity = "antigravity";

    public static bool IsKnown(string? cliId) =>
        string.Equals(cliId?.Trim(), Antigravity, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? cliId) =>
        IsKnown(cliId) ? Antigravity : Antigravity;
}

// Settings for read-only background agent tasks stored in settings.json under "tasks" (T1 §5).
internal sealed record TaskSettings
{
    public const string DefaultWorkspaceFolderName = "workspace";
    public const string DefaultSearchWorkspaceFolderName = "search-workspace";

    public bool Enabled { get; init; } = false;
    public bool IdleSearchEnabled { get; init; } = false;
    public string Cli { get; init; } = TaskCliIds.Antigravity;
    public string? Workspace { get; init; }

    public static TaskSettings Default { get; } = new();

    // P1 only permits the dedicated Serene workspace folder (<settingsDirectory>\workspace).
    // Any custom tasks.workspace value in settings.json is ignored without logging the path value itself.
    public string ResolveWorkspacePath(string settingsDirectory, Action<string>? log = null)
    {
        string dedicated = GetDefaultWorkspacePath(settingsDirectory);
        if (!string.IsNullOrWhiteSpace(Workspace))
        {
            bool differs = true;
            try
            {
                string candidate = Path.GetFullPath(Workspace.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string normalizedDedicated = dedicated.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                differs = !string.Equals(candidate, normalizedDedicated, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                differs = true;
            }

            if (differs)
                log?.Invoke("tasks.workspace was ignored; using the dedicated Serene workspace folder.");
        }
        return dedicated;
    }

    public string ResolveSearchWorkspacePath(string settingsDirectory) =>
        GetDefaultSearchWorkspacePath(settingsDirectory);

    public static string GetDefaultWorkspacePath(string settingsDirectory) =>
        Path.GetFullPath(Path.Combine(settingsDirectory, DefaultWorkspaceFolderName));

    public static string GetDefaultSearchWorkspacePath(string settingsDirectory) =>
        Path.GetFullPath(Path.Combine(settingsDirectory, DefaultSearchWorkspaceFolderName));
}
