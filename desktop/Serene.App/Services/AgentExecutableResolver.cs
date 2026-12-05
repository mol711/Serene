#nullable enable
using System.IO;

namespace Serene.Desktop;

// Resolves Serene.Agent.exe without UI dependencies (A9):
// 1. Configured path (SERENE_AGENT_EXE) when it points to an existing file.
// 2. Same directory as the host (<baseDir>\Serene.Agent.exe) - development build layout.
// 3. Bundled subfolder (<baseDir>\agent\Serene.Agent.exe) - self-contained distribution layout.
internal static class AgentExecutableResolver
{
    public const string EnvironmentVariableName = "SERENE_AGENT_EXE";
    public const string ExecutableFileName = "Serene.Agent.exe";
    public const string BundledSubdirectoryName = "agent";

    public static string GetAdjacentCandidatePath(string? baseDirectory = null)
    {
        string root = ResolveBaseDirectory(baseDirectory);
        return Path.Combine(root, ExecutableFileName);
    }

    public static string GetBundledCandidatePath(string? baseDirectory = null)
    {
        string root = ResolveBaseDirectory(baseDirectory);
        return Path.Combine(root, BundledSubdirectoryName, ExecutableFileName);
    }

    public static string? TryResolve(string? configuredPath = null, string? baseDirectory = null)
    {
        string? resolvedConfigured = TryResolveExistingFile(configuredPath);
        if (resolvedConfigured is not null) return resolvedConfigured;

        string? resolvedAdjacent = TryResolveExistingFile(GetAdjacentCandidatePath(baseDirectory));
        if (resolvedAdjacent is not null) return resolvedAdjacent;

        return TryResolveExistingFile(GetBundledCandidatePath(baseDirectory));
    }

    public static string ResolveOrDefault(string? configuredPath = null, string? baseDirectory = null)
    {
        string? resolved = TryResolve(configuredPath, baseDirectory);
        if (resolved is not null) return resolved;
        if (!string.IsNullOrWhiteSpace(configuredPath)) return configuredPath.Trim();
        return GetAdjacentCandidatePath(baseDirectory);
    }

    private static string ResolveBaseDirectory(string? baseDirectory) =>
        Path.GetFullPath(string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory);

    private static string? TryResolveExistingFile(string? candidatePath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath)) return null;
        string trimmed = candidatePath.Trim();
        try
        {
            string fullPath = Path.GetFullPath(trimmed);
            return File.Exists(fullPath) ? fullPath : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
