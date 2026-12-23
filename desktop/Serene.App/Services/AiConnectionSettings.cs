#nullable enable
namespace Serene.Desktop;

internal static class AiProviderIds
{
    public const string Gemini = "gemini";
    public const string OpenAiCompatible = "openai-compatible";
    // Locally installed, signed-in coding CLIs (no API key; uses the Claude / ChatGPT subscription sign-in).
    public const string ClaudeCli = "claude-cli";
    public const string CodexCli = "codex-cli";
    public const string AntigravityCli = "antigravity-cli";

    public static bool IsKnown(string? providerId) =>
        string.Equals(providerId, Gemini, StringComparison.Ordinal) ||
        string.Equals(providerId, OpenAiCompatible, StringComparison.Ordinal) ||
        string.Equals(providerId, ClaudeCli, StringComparison.Ordinal) ||
        string.Equals(providerId, CodexCli, StringComparison.Ordinal) ||
        string.Equals(providerId, AntigravityCli, StringComparison.Ordinal);

    // CLI providers have no endpoint and no API key.
    public static bool IsCli(string? providerId)
    {
        string normalized = Normalize(providerId);
        return string.Equals(normalized, ClaudeCli, StringComparison.Ordinal) ||
               string.Equals(normalized, CodexCli, StringComparison.Ordinal) ||
               string.Equals(normalized, AntigravityCli, StringComparison.Ordinal);
    }

    // Which CLI a CLI provider id drives (callers check IsCli first).
    public static CliAgentKind ToCliKind(string? providerId) => Normalize(providerId) switch
    {
        ClaudeCli => CliAgentKind.Claude,
        AntigravityCli => CliAgentKind.Antigravity,
        _ => CliAgentKind.Codex
    };

    public static bool UsesApiKey(string? providerId) => !IsCli(providerId);

    public static string Normalize(string? providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
            return Gemini;

        string trimmed = providerId.Trim().ToLowerInvariant();
        return trimmed switch
        {
            Gemini => Gemini,
            OpenAiCompatible => OpenAiCompatible,
            ClaudeCli => ClaudeCli,
            CodexCli => CodexCli,
            AntigravityCli => AntigravityCli,
            _ => Gemini
        };
    }
}

// Non-secret AI connection settings stored in settings.json under the "ai" object (U2).
// Secrets (API keys) are never stored here; they live exclusively in SecretsStore (secrets.dat).
internal sealed record AiConnectionSettings
{
    public const int DefaultTimeoutSeconds = 30;
    public const int MinTimeoutSeconds = 1;
    public const int MaxTimeoutSeconds = 600;

    public string Provider { get; init; } = AiProviderIds.Gemini;
    public string? Endpoint { get; init; }
    public string? Model { get; init; }
    public int TimeoutSeconds { get; init; } = DefaultTimeoutSeconds;

    public static AiConnectionSettings DefaultGemini { get; } = new();

    public static int ClampTimeoutSeconds(int seconds) =>
        seconds < MinTimeoutSeconds
            ? MinTimeoutSeconds
            : seconds > MaxTimeoutSeconds
                ? MaxTimeoutSeconds
                : seconds;

    public static string? NormalizeOptionalText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return value.Trim();
    }
}
