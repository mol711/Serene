#nullable enable
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;

namespace Serene.Desktop;

internal enum McpToolPolicy
{
    Ask,
    AllowForSession,
    Deny
}

internal enum McpServerRunState
{
    Stopped,
    Starting,
    Running,
    Error
}

internal sealed class McpServerConfig
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Command { get; set; } = string.Empty;
    public List<string> Args { get; set; } = new();
    public List<string> EnvNames { get; set; } = new();
    public bool Enabled { get; set; } = true;

    public McpServerConfig Clone() => new()
    {
        Id = Id,
        Name = Name,
        Command = Command,
        Args = new List<string>(Args ?? new List<string>()),
        EnvNames = new List<string>(EnvNames ?? new List<string>()),
        Enabled = Enabled
    };
}

internal sealed class McpSettings
{
    public List<McpServerConfig> Servers { get; set; } = new();
    public Dictionary<string, string> ToolPolicies { get; set; } = new(StringComparer.Ordinal);

    public McpSettings Clone()
    {
        var copy = new McpSettings
        {
            Servers = Servers.Select(s => s.Clone()).ToList(),
            ToolPolicies = new Dictionary<string, string>(ToolPolicies, StringComparer.Ordinal)
        };
        return copy;
    }
}

internal enum McpValidationErrorKind
{
    None,
    EmptyName,
    InvalidName,
    DuplicateName,
    EmptyCommand,
    ForbiddenCommandCharacters,
    ForbiddenArgumentCharacters,
    InvalidEnvName,
    DuplicateEnvName
}

internal readonly record struct McpValidationResult(
    bool IsValid,
    McpValidationErrorKind ErrorKind,
    string? Detail = null)
{
    public static McpValidationResult Ok() => new(true, McpValidationErrorKind.None, null);
    public static McpValidationResult Fail(McpValidationErrorKind kind, string? detail = null) =>
        new(false, kind, detail);
}

// Validates MCP server names, commands, arguments and environment variable names (U4 §1).
// Blocks characters that Windows cmd.exe /c can interpret (" % ! ^ & | < > and newlines)
// both before saving to settings.json and immediately before launching a server process.
internal static class McpCommandValidator
{
    public static readonly char[] ForbiddenChars =
    {
        '"', '%', '!', '^', '&', '|', '<', '>', '\r', '\n', '\0'
    };

    private static readonly Regex ServerNamePattern = new("^[A-Za-z0-9][A-Za-z0-9-]{0,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex EnvNamePattern = new("^[A-Za-z_][A-Za-z0-9_]{0,127}$", RegexOptions.CultureInvariant);
    private static readonly Regex ServerIdPattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);

    public static bool IsValidServerId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && ServerIdPattern.IsMatch(id.Trim());

    public static string GenerateServerId() => Guid.NewGuid().ToString("N")[..12];

    public static bool ContainsForbiddenCharacters(string? value) =>
        !string.IsNullOrEmpty(value) && value.IndexOfAny(ForbiddenChars) >= 0;

    public static McpValidationResult ValidateServerName(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
            return McpValidationResult.Fail(McpValidationErrorKind.EmptyName);

        if (!ServerNamePattern.IsMatch(trimmed))
            return McpValidationResult.Fail(McpValidationErrorKind.InvalidName, trimmed);

        return McpValidationResult.Ok();
    }

    public static McpValidationResult ValidateCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return McpValidationResult.Fail(McpValidationErrorKind.EmptyCommand);

        if (ContainsForbiddenCharacters(command))
            return McpValidationResult.Fail(McpValidationErrorKind.ForbiddenCommandCharacters);

        return McpValidationResult.Ok();
    }

    public static McpValidationResult ValidateArguments(IEnumerable<string>? args)
    {
        if (args is null)
            return McpValidationResult.Ok();

        foreach (string arg in args)
        {
            if (arg is null || ContainsForbiddenCharacters(arg))
                return McpValidationResult.Fail(McpValidationErrorKind.ForbiddenArgumentCharacters);
        }

        return McpValidationResult.Ok();
    }

    public static McpValidationResult ValidateEnvNames(IEnumerable<string>? envNames)
    {
        if (envNames is null)
            return McpValidationResult.Ok();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in envNames)
        {
            string trimmed = (raw ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed) || !EnvNamePattern.IsMatch(trimmed))
                return McpValidationResult.Fail(McpValidationErrorKind.InvalidEnvName, raw);

            if (!seen.Add(trimmed))
                return McpValidationResult.Fail(McpValidationErrorKind.DuplicateEnvName, trimmed);
        }

        return McpValidationResult.Ok();
    }

    public static McpValidationResult ValidateServerConfig(
        McpServerConfig? config,
        IEnumerable<McpServerConfig>? existingServers = null)
    {
        if (config is null)
            return McpValidationResult.Fail(McpValidationErrorKind.EmptyName);

        McpValidationResult nameCheck = ValidateServerName(config.Name);
        if (!nameCheck.IsValid) return nameCheck;

        if (existingServers is not null)
        {
            string targetName = config.Name.Trim();
            foreach (McpServerConfig other in existingServers)
            {
                if (other is null) continue;
                if (!string.IsNullOrEmpty(config.Id) &&
                    string.Equals(other.Id, config.Id, StringComparison.Ordinal))
                {
                    continue;
                }
                if (string.Equals((other.Name ?? string.Empty).Trim(), targetName, StringComparison.OrdinalIgnoreCase))
                    return McpValidationResult.Fail(McpValidationErrorKind.DuplicateName, targetName);
            }
        }

        McpValidationResult cmdCheck = ValidateCommand(config.Command);
        if (!cmdCheck.IsValid) return cmdCheck;

        McpValidationResult argsCheck = ValidateArguments(config.Args);
        if (!argsCheck.IsValid) return argsCheck;

        McpValidationResult envCheck = ValidateEnvNames(config.EnvNames);
        if (!envCheck.IsValid) return envCheck;

        return McpValidationResult.Ok();
    }

    public static string FormatCommandLinePreview(string command, IReadOnlyList<string>? args)
    {
        var parts = new List<string>();
        string trimmedCommand = (command ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(trimmedCommand))
            parts.Add(trimmedCommand);

        if (args is not null)
        {
            foreach (string arg in args)
            {
                if (arg is null) continue;
                parts.Add(arg);
            }
        }

        return string.Join(" ", parts);
    }

    public static string FormatCommandSummary(string command, IReadOnlyList<string>? args, int maxLength = 72)
    {
        string full = FormatCommandLinePreview(command, args);
        if (full.Length <= maxLength)
            return full;
        return full[..(maxLength - 1)] + "…";
    }
}

internal static class McpPolicyValues
{
    public const string Ask = "ask";
    public const string Deny = "deny";

    public static bool TryParseSaved(string? raw, out McpToolPolicy policy)
    {
        string normalized = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized == Ask)
        {
            policy = McpToolPolicy.Ask;
            return true;
        }
        if (normalized == Deny)
        {
            policy = McpToolPolicy.Deny;
            return true;
        }

        policy = McpToolPolicy.Deny;
        return false;
    }

    public static string? ToSavedString(McpToolPolicy policy) => policy switch
    {
        McpToolPolicy.Ask => Ask,
        McpToolPolicy.Deny => Deny,
        _ => null // AllowForSession is never persisted (U4 §2).
    };
}

// Formats MCP CallToolResult into plain text truncated to 4,000 characters (message-contract §5.7, U4).
internal static class McpToolResultFormatter
{
    public const int MaxResultTextLength = 4000;
    public const string TruncatedSuffix = "\n...(省略: 4,000文字を超えたため途中で切りました)";

    public static string ExtractText(CallToolResult? result)
    {
        if (result?.Content is null || result.Content.Count == 0)
            return string.Empty;

        var parts = new List<string>();
        foreach (ContentBlock block in result.Content)
        {
            if (block is TextContentBlock textBlock && !string.IsNullOrEmpty(textBlock.Text))
            {
                parts.Add(textBlock.Text);
            }
        }

        return Truncate(string.Join("\n", parts));
    }

    public static string Truncate(string? text, int maxLength = MaxResultTextLength)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        if (maxLength <= 0)
            return string.Empty;

        if (text.Length <= maxLength)
            return text;

        if (maxLength <= TruncatedSuffix.Length)
            return text[..maxLength];

        int keep = maxLength - TruncatedSuffix.Length;
        return text[..keep] + TruncatedSuffix;
    }

    public static string FormatArgumentsForApproval(string? argumentsJson, int maxLength = 500)
    {
        string trimmed = (argumentsJson ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed == "{}")
            return string.Empty;

        string display = trimmed;
        try
        {
            var token = Newtonsoft.Json.Linq.JToken.Parse(trimmed);
            display = token.ToString(Newtonsoft.Json.Formatting.Indented);
        }
        catch (Newtonsoft.Json.JsonException)
        {
            // Keep raw text as-is if not valid JSON.
        }

        if (display.Length <= maxLength)
            return display;

        return display[..(maxLength - 1)] + "…";
    }
}
