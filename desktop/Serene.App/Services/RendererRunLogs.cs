#nullable enable
using System.Globalization;
using System.IO;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Unity's own log for every renderer that Serene starts. Unity keeps only Player.log and Player-prev.log, so the log
// of a crash was gone after two more starts. Serene passes -logFile with a file per run under renderer-logs\, and
// keeps the newest runs. A run that ended without Serene asking (a crash, or the window closed by hand) is renamed
// with "-unexpected" and kept separately, so normal runs do not push it out.
internal static class RendererRunLogs
{
    public const string DirectoryName = "renderer-logs";
    public const string FilePrefix = "renderer-";
    public const string UnexpectedSuffix = "-unexpected";
    public const int KeepNormalRuns = 20;
    public const int KeepUnexpectedRuns = 20;

    public static string DirectoryFor(string settingsDirectory) => Path.Combine(settingsDirectory, DirectoryName);

    // renderer-20261214-105336-room.log. The time keeps the names in start order.
    // displayMode: the mode the renderer starts in (room, wallpaper or mascot); it may switch later (display.set).
    public static string NewPath(string settingsDirectory, DateTimeOffset startedAt, string displayMode) =>
        Path.Combine(DirectoryFor(settingsDirectory),
            FilePrefix + startedAt.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" +
            (DisplayModes.IsKnown(displayMode) ? displayMode : DisplayModes.Room) + ".log");

    // The launch arguments with -logFile added. Unity accepts a quoted path.
    public static string WithLogFile(string? arguments, string logPath)
    {
        string logArgument = "-logFile \"" + logPath + "\"";
        return string.IsNullOrWhiteSpace(arguments) ? logArgument : arguments + " " + logArgument;
    }

    // Renames the log of a run that ended unexpectedly and returns the path it has now (the same path when the
    // rename fails or the file does not exist).
    public static string MarkUnexpected(string logPath, Action<string>? log = null)
    {
        if (!File.Exists(logPath)) return logPath;
        string marked = Path.Combine(Path.GetDirectoryName(logPath)!,
            Path.GetFileNameWithoutExtension(logPath) + UnexpectedSuffix + Path.GetExtension(logPath));
        try
        {
            File.Move(logPath, marked);
            return marked;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Could not mark the renderer log as unexpected: {ex.Message}");
            return logPath;
        }
    }

    // Deletes the oldest run logs beyond the limits. Only files this class names are touched.
    public static void Prune(string settingsDirectory, Action<string>? log = null,
        int keepNormal = KeepNormalRuns, int keepUnexpected = KeepUnexpectedRuns)
    {
        string directory = DirectoryFor(settingsDirectory);
        if (!Directory.Exists(directory)) return;
        string[] files;
        try { files = Directory.GetFiles(directory, FilePrefix + "*.log"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Could not list renderer logs: {ex.Message}");
            return;
        }
        bool IsUnexpected(string path) =>
            Path.GetFileNameWithoutExtension(path).EndsWith(UnexpectedSuffix, StringComparison.OrdinalIgnoreCase);
        DeleteOldest(files.Where(path => !IsUnexpected(path)), keepNormal, log);
        DeleteOldest(files.Where(IsUnexpected), keepUnexpected, log);
    }

    private static void DeleteOldest(IEnumerable<string> files, int keep, Action<string>? log)
    {
        foreach (string path in files.OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(Math.Max(0, keep)))
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"Could not delete an old renderer log: {ex.Message}");
            }
        }
    }

    // -1073741819 -> "0xC0000005": Windows exit codes are easier to look up in hex.
    public static string FormatExitCodeHex(int exitCode) =>
        "0x" + exitCode.ToString("X8", CultureInfo.InvariantCulture);

    // The hex code and, for codes seen with the renderer, what they mean.
    public static string DescribeExitCode(int exitCode) => FormatExitCodeHex(exitCode) + exitCode switch
    {
        -805306369 => " (closed by Windows as not responding)",
        -1073741819 => " (access violation)",
        -1073740791 => " (stack buffer overrun / fail fast)",
        -1073741571 => " (stack overflow)",
        -1 => " (killed)",
        _ => string.Empty,
    };
}
