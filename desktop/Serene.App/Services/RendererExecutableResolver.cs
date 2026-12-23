#nullable enable
using System.IO;
using Serene.Shared;

namespace Serene.Desktop;

// Resolves the Unity renderer executable path without UI dependencies (A9):
// 1. Configured path (e.g. SERENE_RENDERER_EXE) when it points to an existing file.
// 2. Bundled <appDir>\renderer\Serene.exe when it exists as a file.
// 3. null (caller falls back to the file picker dialog).
internal static class RendererExecutableResolver
{
    public const string EnvironmentVariableName = "SERENE_RENDERER_EXE";
    public const string BundledSubdirectoryName = "renderer";

    public static string ExecutableFileName => RuntimeContract.ApplicationName + ".exe";

    public static string GetBundledCandidatePath(string? baseDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;
        return Path.Combine(Path.GetFullPath(root), BundledSubdirectoryName, ExecutableFileName);
    }

    public static string? TryResolve(string? configuredPath = null, string? baseDirectory = null)
    {
        string? resolvedConfigured = TryResolveExistingFile(configuredPath);
        if (resolvedConfigured is not null) return resolvedConfigured;

        return TryResolveExistingFile(GetBundledCandidatePath(baseDirectory));
    }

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
