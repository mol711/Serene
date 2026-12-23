#nullable enable
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Serene.TaskGate;

public sealed class TaskGateConfig
{
    [JsonProperty("workspaceRoot")]
    public string WorkspaceRoot { get; set; } = string.Empty;

    [JsonProperty("allowedTools", ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> AllowedTools { get; set; } = new(TaskGateEvaluator.DefaultAllowedTools);

    [JsonProperty("allowWebSearch")]
    public bool AllowWebSearch { get; set; } = true;

    [JsonProperty("logPath")]
    public string? LogPath { get; set; }
}

public sealed record TaskGateDecision(string Decision, string? Reason = null)
{
    public const string AllowValue = "allow";
    public const string DenyValue = "deny";
    public const string ForceAskValue = "force_ask";

    public static TaskGateDecision Allow() => new(AllowValue, null);
    public static TaskGateDecision Deny(string reason) => new(DenyValue, reason);

    public string ToJsonLine()
    {
        var obj = new JObject { ["decision"] = Decision };
        if (!string.IsNullOrEmpty(Reason))
            obj["reason"] = Reason;
        return obj.ToString(Formatting.None);
    }
}

public sealed record TaskGateEvaluationResult(
    TaskGateDecision Decision,
    string ToolName,
    string? ConversationId,
    string? RootConversationId,
    string? Cwd,
    IReadOnlyList<string> ExtractedPaths,
    string TruncatedArgs)
{
    public string ToLogEntryJson(DateTimeOffset? timestamp = null)
    {
        var obj = new JObject
        {
            ["timestamp"] = (timestamp ?? DateTimeOffset.UtcNow).ToString("O"),
            ["tool"] = ToolName,
            ["decision"] = Decision.Decision,
            ["paths"] = new JArray(ExtractedPaths),
            ["args"] = TruncatedArgs
        };
        if (!string.IsNullOrEmpty(Decision.Reason))
            obj["reason"] = Decision.Reason;
        if (!string.IsNullOrEmpty(ConversationId))
            obj["conversationId"] = ConversationId;
        if (!string.IsNullOrEmpty(RootConversationId))
            obj["rootConversationId"] = RootConversationId;
        if (!string.IsNullOrEmpty(Cwd))
            obj["cwd"] = Cwd;
        return obj.ToString(Formatting.None);
    }
}

// Pure, fail-closed PreToolUse gate logic for read-only agent tasks (T1 §1).
// Kept free of file I/O so RegressionTests can exercise every rule directly.
public static class TaskGateEvaluator
{
    public const int MaxLoggedArgsLength = 200;
    public const string WebSearchToolName = "search_web";
    public const string ReadFileToolName = "read_file";

    public const string ReasonConfigMissing = "Serene: gate config missing or invalid";
    public const string ReasonInvalidInput = "Serene: invalid hook payload";
    public const string ReasonOutsideWorkspace = "Serene: outside the workspace";
    public const string ReasonProtectedFolder = "Serene: protected folder";
    public const string ReasonWebSearchDisabled = "Serene: web search is disabled";
    public const string ReasonToolNotAllowed = "Serene: tool not allowed";
    public const string ReasonMissingPath = "Serene: missing path argument";

    public static readonly string[] DefaultAllowedTools =
    {
        ReadFileToolName,
        "invoke_subagent",
        "send_message"
    };

    private static readonly HashSet<string> PathKeyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "path",
        "paths",
        "absolutepath",
        "absolutepaths",
        "targetfile",
        "targetfiles",
        "file",
        "files",
        "filepath",
        "filepaths",
        "directorypath",
        "directorypaths",
        "searchpath",
        "searchpaths",
        "searchdirectory",
        "searchdirectories",
        "cwd",
        "uri",
        "uris",
        "target",
        "targets",
        "source",
        "sources",
        "destination",
        "filename",
        "filenames",
        "directory",
        "directories",
        "folder",
        "folders",
        "workdir",
        "workingdirectory",
        "workingdirectories"
    };

    private static readonly HashSet<string> ProtectedSegmentNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".agents",
        ".git"
    };

    public static TaskGateConfig? TryParseConfig(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var reader = new JsonTextReader(new StringReader(json))
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = 64
            };
            var serializer = JsonSerializer.CreateDefault();
            var config = serializer.Deserialize<TaskGateConfig>(reader);
            if (config is null || string.IsNullOrWhiteSpace(config.WorkspaceRoot))
                return null;
            return config;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static TaskGateEvaluationResult Evaluate(string? stdinJson, TaskGateConfig? config)
    {
        try
        {
            return EvaluateCore(stdinJson, config);
        }
        catch (Exception ex)
        {
            return new TaskGateEvaluationResult(
                TaskGateDecision.Deny("Serene gate error: " + ex.GetType().Name),
                ToolName: string.Empty,
                ConversationId: null,
                RootConversationId: null,
                Cwd: null,
                ExtractedPaths: Array.Empty<string>(),
                TruncatedArgs: string.Empty);
        }
    }

    private static TaskGateEvaluationResult EvaluateCore(string? stdinJson, TaskGateConfig? config)
    {
        if (config is null || string.IsNullOrWhiteSpace(config.WorkspaceRoot))
        {
            return FailClosed(ReasonConfigMissing);
        }

        string normalizedWorkspace = NormalizeWorkspaceRoot(config.WorkspaceRoot);
        if (string.IsNullOrEmpty(normalizedWorkspace))
        {
            return FailClosed(ReasonConfigMissing);
        }

        if (string.IsNullOrWhiteSpace(stdinJson))
        {
            return FailClosed(ReasonInvalidInput);
        }

        JObject payload;
        try
        {
            using var reader = new JsonTextReader(new StringReader(stdinJson))
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = 64
            };
            var token = JToken.Load(reader);
            if (token is not JObject obj)
                return FailClosed(ReasonInvalidInput);
            payload = obj;
        }
        catch (JsonException)
        {
            return FailClosed(ReasonInvalidInput);
        }

        JObject? toolCall = payload["toolCall"] as JObject;
        string toolName = ReadString(toolCall?["name"])
            ?? ReadString(payload["tool_name"])
            ?? string.Empty;
        toolName = toolName.Trim();

        string? conversationId = ReadString(payload["conversationId"]) ?? ReadString(payload["conversation_id"]);
        string? rootConversationId = ReadString(payload["rootConversationId"]) ?? ReadString(payload["root_conversation_id"]);
        string? cwd = ReadString(payload["cwd"]);

        JToken? argsToken = ResolveArgsToken(payload, toolCall);
        string truncatedArgs = TruncateArgs(argsToken);
        var extractedPaths = new List<string>();

        if (argsToken is JValue { Type: JTokenType.String } argsStringValue)
        {
            string rawArgsString = ((string?)argsStringValue ?? string.Empty).Trim();
            if (rawArgsString.StartsWith('{') || rawArgsString.StartsWith('['))
            {
                try
                {
                    using var argsReader = new JsonTextReader(new StringReader(rawArgsString))
                    {
                        DateParseHandling = DateParseHandling.None,
                        MaxDepth = 64
                    };
                    argsToken = JToken.Load(argsReader);
                }
                catch (JsonException)
                {
                    return Result(TaskGateDecision.Deny(ReasonInvalidInput));
                }
            }
        }

        if (argsToken is not null)
        {
            CollectCandidatePaths(argsToken, extractedPaths);
        }

        if (string.IsNullOrEmpty(toolName))
        {
            return Result(TaskGateDecision.Deny(ReasonInvalidInput));
        }

        // Validate cwd if supplied and resolve relative candidate paths against it.
        string baseDirectory = normalizedWorkspace;
        if (!string.IsNullOrWhiteSpace(cwd))
        {
            if (!TryNormalizePath(cwd, normalizedWorkspace, out string normalizedCwd) ||
                !IsInsideWorkspace(normalizedCwd, normalizedWorkspace))
            {
                return Result(TaskGateDecision.Deny(ReasonOutsideWorkspace));
            }
            if (IsProtectedFolder(normalizedCwd, normalizedWorkspace))
            {
                return Result(TaskGateDecision.Deny(ReasonProtectedFolder));
            }
            if (ResolvesOutsideOrProtectedViaLink(normalizedCwd, normalizedWorkspace))
            {
                return Result(TaskGateDecision.Deny(ReasonOutsideWorkspace));
            }
            baseDirectory = normalizedCwd;
        }

        // Check every candidate path argument first: outside workspace or protected folder always denies.
        foreach (string rawPath in extractedPaths)
        {
            if (!TryNormalizePath(rawPath, baseDirectory, out string fullPath))
                return Result(TaskGateDecision.Deny(ReasonOutsideWorkspace));

            if (!IsInsideWorkspace(fullPath, normalizedWorkspace))
                return Result(TaskGateDecision.Deny(ReasonOutsideWorkspace));

            if (IsProtectedFolder(fullPath, normalizedWorkspace))
                return Result(TaskGateDecision.Deny(ReasonProtectedFolder));

            if (ResolvesOutsideOrProtectedViaLink(fullPath, normalizedWorkspace))
                return Result(TaskGateDecision.Deny(ReasonOutsideWorkspace));
        }

        // Allowlist check (T1 §1).
        if (string.Equals(toolName, WebSearchToolName, StringComparison.Ordinal))
        {
            return Result(config.AllowWebSearch
                ? TaskGateDecision.Allow()
                : TaskGateDecision.Deny(ReasonWebSearchDisabled));
        }

        var allowed = new HashSet<string>(
            config.AllowedTools ?? new List<string>(),
            StringComparer.Ordinal);
        if (!allowed.Contains(toolName))
        {
            return Result(TaskGateDecision.Deny(ReasonToolNotAllowed));
        }

        if (string.Equals(toolName, ReadFileToolName, StringComparison.Ordinal) && extractedPaths.Count == 0)
        {
            return Result(TaskGateDecision.Deny(ReasonMissingPath));
        }

        return Result(TaskGateDecision.Allow());

        TaskGateEvaluationResult Result(TaskGateDecision decision) => new(
            decision,
            toolName,
            conversationId,
            rootConversationId,
            cwd,
            extractedPaths,
            truncatedArgs);
    }

    public static string NormalizeWorkspaceRoot(string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
            return string.Empty;

        string full = Path.GetFullPath(workspaceRoot.Trim());
        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return full;
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool TryNormalizePath(string? rawPath, string normalizedWorkspaceRoot, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || string.IsNullOrWhiteSpace(normalizedWorkspaceRoot))
            return false;

        if (HasTrailingDotOrSpaceSegment(rawPath.Replace('/', Path.DirectorySeparatorChar)))
            return false;

        string candidate = rawPath.Trim();
        if (candidate.IndexOf('\0') >= 0)
            return false;

        // Handle file: URIs (e.g. file:///C:/path/to/file.txt).
        if (candidate.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) || !uri.IsFile)
                return false;
            candidate = uri.LocalPath;
        }

        string normalizedCandidate = candidate.Replace('/', Path.DirectorySeparatorChar);

        // Reject Windows device/extended prefixes, kernel object paths, and UNC paths (including //?/ after slash normalization).
        if (normalizedCandidate.StartsWith(@"\\", StringComparison.Ordinal) ||
            normalizedCandidate.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            return false;
        }

        // Strip leading slash ONLY before a rooted Windows drive letter (e.g. "\C:\foo" from file:///C:/foo).
        if (normalizedCandidate.Length >= 4 &&
            normalizedCandidate[0] == Path.DirectorySeparatorChar &&
            IsAsciiLetter(normalizedCandidate[1]) &&
            normalizedCandidate[2] == ':' &&
            normalizedCandidate[3] == Path.DirectorySeparatorChar)
        {
            normalizedCandidate = normalizedCandidate[1..];
        }

        // Reject drive-relative paths like "C:foo.txt" or "C:" (ambiguous per-process working directory).
        if (normalizedCandidate.Length >= 2 && IsAsciiLetter(normalizedCandidate[0]) && normalizedCandidate[1] == ':' &&
            (normalizedCandidate.Length == 2 || normalizedCandidate[2] != Path.DirectorySeparatorChar))
        {
            return false;
        }

        // On Windows, reject drive-less rooted paths like "\foo\bar" (ambiguous ambient drive).
        if (OperatingSystem.IsWindows() &&
            normalizedCandidate.Length >= 1 &&
            normalizedCandidate[0] == Path.DirectorySeparatorChar)
        {
            return false;
        }

        // Reject NTFS Alternate Data Stream colons (any ':' beyond the optional leading "X:" drive specifier).
        int colonSearchStart = (normalizedCandidate.Length >= 2 && IsAsciiLetter(normalizedCandidate[0]) && normalizedCandidate[1] == ':') ? 2 : 0;
        if (normalizedCandidate.IndexOf(':', colonSearchStart) >= 0)
        {
            return false;
        }

        // Reject segments ending with trailing dots or spaces (other than "." and ".."), which Windows normalizes away.
        if (HasTrailingDotOrSpaceSegment(normalizedCandidate))
        {
            return false;
        }

        try
        {
            fullPath = Path.IsPathRooted(normalizedCandidate)
                ? Path.GetFullPath(normalizedCandidate)
                : Path.GetFullPath(normalizedCandidate, normalizedWorkspaceRoot);

            if (HasTrailingDotOrSpaceSegment(fullPath))
                return false;

            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root) || !string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase))
            {
                fullPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static bool IsInsideWorkspace(string fullPath, string normalizedWorkspaceRoot)
    {
        if (string.IsNullOrEmpty(fullPath) || string.IsNullOrEmpty(normalizedWorkspaceRoot))
            return false;

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(fullPath, normalizedWorkspaceRoot, comparison))
            return true;

        string rootWithSep = normalizedWorkspaceRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedWorkspaceRoot
            : normalizedWorkspaceRoot + Path.DirectorySeparatorChar;

        return fullPath.StartsWith(rootWithSep, comparison);
    }

    public static bool IsProtectedFolder(string fullPath, string normalizedWorkspaceRoot)
    {
        if (HasProtectedSegment(fullPath, normalizedWorkspaceRoot))
            return true;

        if (OperatingSystem.IsWindows())
        {
            string? canonical = TryCanonicalizeLongestExistingPrefix(fullPath);
            if (canonical is not null && HasProtectedSegment(canonical, normalizedWorkspaceRoot))
                return true;
        }

        return false;
    }

    private static bool HasProtectedSegment(string fullPath, string normalizedWorkspaceRoot)
    {
        if (!IsInsideWorkspace(fullPath, normalizedWorkspaceRoot))
            return false;

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(fullPath, normalizedWorkspaceRoot, comparison))
            return false;

        string rootWithSep = normalizedWorkspaceRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedWorkspaceRoot
            : normalizedWorkspaceRoot + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootWithSep, comparison))
            return false;

        string relative = fullPath[rootWithSep.Length..];
        string[] segments = relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            string cleaned = segment.TrimEnd('.', ' ');
            int colon = cleaned.IndexOf(':');
            if (colon >= 0) cleaned = cleaned[..colon];
            if (ProtectedSegmentNames.Contains(cleaned))
                return true;
        }
        return false;
    }

    public static bool LooksLikePathValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string trimmed = value.Trim();
        if (trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            return true;
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            return true;
        if (trimmed.Length >= 2 && IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
            return true;
        if (trimmed.StartsWith("/", StringComparison.Ordinal) || trimmed.StartsWith(@"\", StringComparison.Ordinal))
            return true;
        if (trimmed.Contains("::", StringComparison.Ordinal))
            return true;
        if (string.Equals(trimmed, "..", StringComparison.Ordinal))
            return true;

        if (trimmed.IndexOfAny(new[] { '/', '\\' }) >= 0)
        {
            string[] segments = trimmed.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string seg in segments)
            {
                string cleaned = seg.TrimEnd('.', ' ');
                int colon = cleaned.IndexOf(':');
                if (colon >= 0) cleaned = cleaned[..colon];
                if (string.Equals(seg, "..", StringComparison.Ordinal) ||
                    ProtectedSegmentNames.Contains(cleaned))
                {
                    return true;
                }
            }
        }
        else
        {
            string cleaned = trimmed.TrimEnd('.', ' ');
            int colon = cleaned.IndexOf(':');
            if (colon >= 0) cleaned = cleaned[..colon];
            if (ProtectedSegmentNames.Contains(cleaned))
                return true;
        }
        return false;
    }

    private static JToken? ResolveArgsToken(JObject payload, JObject? toolCall)
    {
        if (toolCall is not null)
        {
            if (toolCall["args"] is { Type: not JTokenType.Null } tcArgs) return tcArgs;
            if (toolCall["arguments"] is { Type: not JTokenType.Null } tcArguments) return tcArguments;
            if (toolCall["input"] is { Type: not JTokenType.Null } tcInput) return tcInput;
        }
        if (payload["tool_input"] is { Type: not JTokenType.Null } pToolInput) return pToolInput;
        if (payload["args"] is { Type: not JTokenType.Null } pArgs) return pArgs;
        if (payload["arguments"] is { Type: not JTokenType.Null } pArguments) return pArguments;
        return null;
    }

    private static bool IsPathKeyName(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        string normalized = key.Replace("_", string.Empty, StringComparison.Ordinal)
                               .Replace("-", string.Empty, StringComparison.Ordinal);
        return PathKeyNames.Contains(normalized);
    }

    private static void CollectCandidatePaths(JToken token, List<string> target, bool parentIsPathKey = false)
    {
        if (token is JObject obj)
        {
            foreach (JProperty property in obj.Properties())
            {
                if (property.Value is null) continue;
                bool isPathKey = parentIsPathKey || IsPathKeyName(property.Name);
                if (property.Value.Type == JTokenType.String)
                {
                    string value = (string?)property.Value ?? string.Empty;
                    if (isPathKey || LooksLikePathValue(value))
                    {
                        target.Add(value);
                    }
                }
                else
                {
                    CollectCandidatePaths(property.Value, target, isPathKey);
                }
            }
        }
        else if (token is JArray array)
        {
            foreach (JToken item in array)
            {
                if (item.Type == JTokenType.String)
                {
                    string value = (string?)item ?? string.Empty;
                    if (parentIsPathKey || LooksLikePathValue(value))
                        target.Add(value);
                }
                else
                {
                    CollectCandidatePaths(item, target, parentIsPathKey);
                }
            }
        }
        else if (token.Type == JTokenType.String)
        {
            string value = (string?)token ?? string.Empty;
            if (parentIsPathKey || LooksLikePathValue(value))
                target.Add(value);
        }
    }

    private static bool ResolvesOutsideOrProtectedViaLink(string fullPath, string normalizedWorkspaceRoot)
    {
        // Walk from the target up to workspaceRoot: if any existing segment is a symlink/junction pointing outside,
        // or cannot be resolved cleanly (broken/inaccessible reparse point), fail closed.
        try
        {
            string? current = fullPath;
            StringComparison comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            while (!string.IsNullOrEmpty(current) && IsInsideWorkspace(current, normalizedWorkspaceRoot))
            {
                FileAttributes attrs;
                bool exists = true;
                try
                {
                    attrs = File.GetAttributes(current);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    exists = false;
                    attrs = default;
                }

                if (exists && (attrs & FileAttributes.ReparsePoint) != 0)
                {
                    bool isDir = (attrs & FileAttributes.Directory) != 0;
                    FileSystemInfo? resolved = isDir
                        ? Directory.ResolveLinkTarget(current, returnFinalTarget: true)
                        : File.ResolveLinkTarget(current, returnFinalTarget: true);
                    if (resolved is null)
                        return true;

                    string resolvedFull = NormalizeResolvedTarget(resolved.FullName);
                    if (!IsInsideWorkspace(resolvedFull, normalizedWorkspaceRoot) ||
                        IsProtectedFolder(resolvedFull, normalizedWorkspaceRoot))
                    {
                        return true;
                    }
                }

                if (string.Equals(current, normalizedWorkspaceRoot, comparison))
                    break;
                current = Path.GetDirectoryName(current);
            }
            return false;
        }
        catch
        {
            // Fail closed if symlink inspection fails unexpectedly (including broken/inaccessible targets).
            return true;
        }
    }

    private static string NormalizeResolvedTarget(string rawTarget)
    {
        string trimmed = rawTarget;
        if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal))
            trimmed = trimmed[4..];
        string full = Path.GetFullPath(trimmed);
        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return full;
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool HasTrailingDotOrSpaceSegment(string path)
    {
        string[] segments = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (string seg in segments)
        {
            if (seg is "." or "..") continue;
            if (seg.Length > 0 && (seg[^1] == ' ' || seg[^1] == '.'))
                return true;
        }
        return false;
    }

    private static string? TryCanonicalizeLongestExistingPrefix(string fullPath)
    {
        string? current = fullPath;
        var suffix = new Stack<string>();
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(current) || Directory.Exists(current))
            {
                string? canonical = TryGetLongPathName(current);
                if (canonical is null) return null;
                while (suffix.Count > 0)
                    canonical = Path.Combine(canonical, suffix.Pop());
                return canonical;
            }
            string name = Path.GetFileName(current);
            if (!string.IsNullOrEmpty(name))
                suffix.Push(name);
            string? parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.Ordinal))
                break;
            current = parent;
        }
        return null;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint GetLongPathNameW(string lpszShortPath, [System.Runtime.InteropServices.Out] char[] lpszLongPath, uint cchBuffer);

    private static string? TryGetLongPathName(string path)
    {
        if (!OperatingSystem.IsWindows()) return path;
        try
        {
            var buf = new char[1024];
            uint len = GetLongPathNameW(path, buf, (uint)buf.Length);
            if (len == 0) return path;
            if (len >= buf.Length)
            {
                buf = new char[len + 1];
                len = GetLongPathNameW(path, buf, (uint)buf.Length);
                if (len == 0 || len >= buf.Length) return path;
            }
            return new string(buf, 0, (int)len).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path;
        }
    }

    private static string TruncateArgs(JToken? argsToken)
    {
        if (argsToken is null || argsToken.Type == JTokenType.Null)
            return string.Empty;

        string raw = argsToken.ToString(Formatting.None);
        return raw.Length <= MaxLoggedArgsLength
            ? raw
            : raw[..MaxLoggedArgsLength];
    }

    private static string? ReadString(JToken? token) =>
        token is JValue { Type: JTokenType.String } val ? (string?)val : null;

    private static bool IsAsciiLetter(char c) =>
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

    private static TaskGateEvaluationResult FailClosed(string reason) => new(
        TaskGateDecision.Deny(reason),
        ToolName: string.Empty,
        ConversationId: null,
        RootConversationId: null,
        Cwd: null,
        ExtractedPaths: Array.Empty<string>(),
        TruncatedArgs: string.Empty);
}
