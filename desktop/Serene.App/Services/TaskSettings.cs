#nullable enable
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Serene.Desktop;

internal static class TaskCliIds
{
    public const string Antigravity = "antigravity";

    public static bool IsKnown(string? cliId) =>
        string.Equals(cliId?.Trim(), Antigravity, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? cliId) =>
        IsKnown(cliId) ? Antigravity : Antigravity;
}

internal enum WorkspaceCheck
{
    Ok,
    IsDefault,
    NotAbsolute,
    NotFound,
    DriveRoot,
    SereneFolder,
    ProtectedFolder,
    HasGitOrAgents,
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

    // The workspace is the dedicated Serene folder (<settingsDirectory>\workspace) unless the user chose another folder
    // on the settings page (2026-12-15). A chosen folder is used only while CheckCustomWorkspace accepts it; otherwise
    // the dedicated folder is used and one notice is logged without the path value itself.
    public string ResolveWorkspacePath(string settingsDirectory, Action<string>? log = null)
    {
        string dedicated = GetDefaultWorkspacePath(settingsDirectory);
        if (string.IsNullOrWhiteSpace(Workspace)) return dedicated;

        WorkspaceCheck check = CheckCustomWorkspace(Workspace, settingsDirectory, out string? full);
        if (check == WorkspaceCheck.Ok && full is not null) return full;
        if (check != WorkspaceCheck.IsDefault)
            log?.Invoke($"tasks.workspace was ignored ({check}); using the dedicated Serene workspace folder.");
        return dedicated;
    }

    // Whether a folder may be the task workspace. The AI may read everything inside it, so folders that hold Serene's
    // own files (API key, memory), the whole user profile, a drive or Windows itself are refused. A folder with its own
    // .git or .agents is refused too: the task runner puts a temporary .git and .agents there and would refuse to start.
    public static WorkspaceCheck CheckCustomWorkspace(string? path, string settingsDirectory, out string? fullPath)
    {
        fullPath = null;
        if (string.IsNullOrWhiteSpace(path)) return WorkspaceCheck.IsDefault;
        string trimmed = path.Trim();
        if (ContainsShellMetacharacters(trimmed) || trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            return WorkspaceCheck.ProtectedFolder;
        if (!Path.IsPathFullyQualified(trimmed)) return WorkspaceCheck.NotAbsolute;

        string full;
        try { full = TrimSeparators(Path.GetFullPath(trimmed)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return WorkspaceCheck.NotAbsolute;
        }

        string dedicated = TrimSeparators(GetDefaultWorkspacePath(settingsDirectory));
        if (string.Equals(full, dedicated, StringComparison.OrdinalIgnoreCase)) return WorkspaceCheck.IsDefault;
        if (IsProtectedPath(full, settingsDirectory) is WorkspaceCheck lexicalCheck && lexicalCheck != WorkspaceCheck.Ok)
            return lexicalCheck;

        if (!Directory.Exists(full)) return WorkspaceCheck.NotFound;

        string? canonical = TryResolveFinalDirectoryPath(full);
        if (canonical is null)
            return WorkspaceCheck.ProtectedFolder;
        if (ContainsShellMetacharacters(canonical))
            return WorkspaceCheck.ProtectedFolder;
        if (string.Equals(canonical, dedicated, StringComparison.OrdinalIgnoreCase)) return WorkspaceCheck.IsDefault;
        if (IsProtectedPath(canonical, settingsDirectory) is WorkspaceCheck canonicalCheck && canonicalCheck != WorkspaceCheck.Ok)
            return canonicalCheck;

        if (Directory.Exists(Path.Combine(full, ".git")) || File.Exists(Path.Combine(full, ".git")) ||
            Directory.Exists(Path.Combine(full, ".agents")) || File.Exists(Path.Combine(full, ".agents")))
            return WorkspaceCheck.HasGitOrAgents;

        fullPath = full;
        return WorkspaceCheck.Ok;
    }

    internal static bool ContainsShellMetacharacters(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        if (McpCommandValidator.ContainsForbiddenCharacters(value)) return true;
        return value.IndexOfAny(new[] { ';', '$', '`' }) >= 0;
    }

    private static WorkspaceCheck IsProtectedPath(string full, string settingsDirectory)
    {
        if (string.Equals(full, TrimSeparators(Path.GetPathRoot(full) ?? string.Empty), StringComparison.OrdinalIgnoreCase))
            return WorkspaceCheck.DriveRoot;

        string settings = TrimSeparators(Path.GetFullPath(settingsDirectory));
        if (IsSameOrInside(full, settings) || IsSameOrInside(settings, full)) return WorkspaceCheck.SereneFolder;

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0 && string.Equals(full, TrimSeparators(profile), StringComparison.OrdinalIgnoreCase))
            return WorkspaceCheck.ProtectedFolder;
        foreach (Environment.SpecialFolder special in new[]
        {
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData
        })
        {
            string folder = Environment.GetFolderPath(special);
            if (folder.Length > 0 && (IsSameOrInside(full, TrimSeparators(folder)) || IsSameOrInside(TrimSeparators(folder), full)))
                return WorkspaceCheck.ProtectedFolder;
        }
        return WorkspaceCheck.Ok;
    }

    private static string? TryResolveFinalDirectoryPath(string full)
    {
        if (!OperatingSystem.IsWindows())
            return full;

        try
        {
            using SafeFileHandle handle = CreateFileW(
                full,
                dwDesiredAccess: 0,
                dwShareMode: FileShare.ReadWrite | FileShare.Delete,
                lpSecurityAttributes: IntPtr.Zero,
                dwCreationDisposition: FileMode.Open,
                dwFlagsAndAttributes: FileFlagBackupSemantics,
                hTemplateFile: IntPtr.Zero);
            if (handle.IsInvalid)
                return null;

            var sb = new StringBuilder(1024);
            uint len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, FileNameNormalized);
            if (len == 0)
                return null;
            if (len >= sb.Capacity)
            {
                sb.EnsureCapacity((int)len + 1);
                len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, FileNameNormalized);
                if (len == 0 || len >= sb.Capacity)
                    return null;
            }

            string resolved = sb.ToString(0, (int)len);
            if (resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                return null;
            if (resolved.StartsWith(@"\\?\", StringComparison.Ordinal))
                resolved = resolved[4..];
            return TrimSeparators(Path.GetFullPath(resolved));
        }
        catch
        {
            return null;
        }
    }

    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileNameNormalized = 0x0;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        FileShare dwShareMode,
        IntPtr lpSecurityAttributes,
        FileMode dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        StringBuilder lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    private static string TrimSeparators(string path) =>
        path.Length > 3 ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : path;

    private static bool IsSameOrInside(string path, string folder)
    {
        if (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)) return true;
        string prefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public string ResolveSearchWorkspacePath(string settingsDirectory) =>
        GetDefaultSearchWorkspacePath(settingsDirectory);

    public static string GetDefaultWorkspacePath(string settingsDirectory) =>
        Path.GetFullPath(Path.Combine(settingsDirectory, DefaultWorkspaceFolderName));

    public static string GetDefaultSearchWorkspacePath(string settingsDirectory) =>
        Path.GetFullPath(Path.Combine(settingsDirectory, DefaultSearchWorkspaceFolderName));
}
