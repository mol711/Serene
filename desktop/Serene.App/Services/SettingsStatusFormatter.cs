#nullable enable
using System.Globalization;

namespace Serene.Desktop;

internal enum StatusTone
{
    Ok,
    Warning,
    Error,
    Neutral
}

internal sealed record RecentStatusError(DateTimeOffset Timestamp, string Message);

internal sealed record SettingsStatusInput(
    AgentSessionStatus AgentStatus,
    bool UnityConnected,
    string? UnityContractVersion,
    string AiProviderName,
    string AiModelName,
    bool LastGenerationFailed,
    int McpTotalCount,
    int McpRunningCount,
    string PersonaDisplayName,
    string? ModelId,
    RecentStatusError? LastError,
    string? ModelDisplayName = null);

internal sealed record StatusRowPresentation(string Text, StatusTone Tone);

internal sealed record SettingsStatusPresentation(
    StatusRowPresentation Agent,
    StatusRowPresentation Unity,
    StatusRowPresentation AiConnection,
    StatusRowPresentation McpServers,
    StatusRowPresentation PersonaAndModel,
    StatusRowPresentation LastError);

// UI-independent status formatting for Settings -> Status (S-1..S-6).
// Tested headlessly in RegressionTests without WPF dependencies.
internal static class SettingsStatusFormatter
{
    public const int MaxErrorMessageLength = 140;

    public static SettingsStatusPresentation Format(SettingsStatusInput input, SettingsStrings? strings = null)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        SettingsStrings s = strings ?? SettingsStrings.Default;

        return new SettingsStatusPresentation(
            Agent: FormatAgent(input.AgentStatus, s),
            Unity: FormatUnity(input.UnityConnected, input.UnityContractVersion, s),
            AiConnection: FormatAiConnection(input.AiProviderName, input.AiModelName, input.LastGenerationFailed, s),
            McpServers: FormatMcpServers(input.McpTotalCount, input.McpRunningCount, s),
            PersonaAndModel: FormatPersonaAndModel(input.PersonaDisplayName, input.ModelId, s, input.ModelDisplayName),
            LastError: FormatLastError(input.LastError, s));
    }

    public static StatusRowPresentation FormatAgent(AgentSessionStatus status, SettingsStrings? strings = null)
    {
        SettingsStrings s = strings ?? SettingsStrings.Default;
        return status switch
        {
            AgentSessionStatus.Ready => new StatusRowPresentation(s.StatusAgentConnected, StatusTone.Ok),
            AgentSessionStatus.Starting => new StatusRowPresentation(s.StatusAgentStarting, StatusTone.Warning),
            AgentSessionStatus.Reconnecting => new StatusRowPresentation(s.StatusAgentReconnecting, StatusTone.Warning),
            AgentSessionStatus.Failed => new StatusRowPresentation(s.StatusAgentFailed, StatusTone.Error),
            AgentSessionStatus.VersionMismatch => new StatusRowPresentation(s.StatusAgentVersionMismatch, StatusTone.Error),
            AgentSessionStatus.Stopped => new StatusRowPresentation(s.StatusAgentStopped, StatusTone.Error),
            _ => new StatusRowPresentation(s.StatusAgentStopped, StatusTone.Error)
        };
    }

    public static StatusRowPresentation FormatUnity(bool connected, string? contractVersion, SettingsStrings? strings = null)
    {
        SettingsStrings s = strings ?? SettingsStrings.Default;
        if (!connected)
            return new StatusRowPresentation(s.StatusUnityStopped, StatusTone.Neutral);

        string trimmedVersion = (contractVersion ?? string.Empty).Trim();
        string text = string.IsNullOrEmpty(trimmedVersion)
            ? s.StatusUnityConnected
            : s.StatusUnityConnectedWithVersion.Replace("{version}", trimmedVersion, StringComparison.Ordinal);

        return new StatusRowPresentation(text, StatusTone.Ok);
    }

    public static StatusRowPresentation FormatAiConnection(
        string? providerName,
        string? modelName,
        bool lastGenerationFailed,
        SettingsStrings? strings = null)
    {
        SettingsStrings s = strings ?? SettingsStrings.Default;
        string provider = string.IsNullOrWhiteSpace(providerName) ? s.StatusAiProviderGemini : providerName.Trim();
        string model = string.IsNullOrWhiteSpace(modelName) ? GeminiModelProvider.DefaultModel : modelName.Trim();

        string template = lastGenerationFailed ? s.StatusAiConnectionErrorTemplate : s.StatusAiConnectionTemplate;
        string text = template
            .Replace("{provider}", provider, StringComparison.Ordinal)
            .Replace("{model}", model, StringComparison.Ordinal);

        return new StatusRowPresentation(text, lastGenerationFailed ? StatusTone.Error : StatusTone.Ok);
    }

    public static StatusRowPresentation FormatMcpServers(int totalCount, int runningCount, SettingsStrings? strings = null)
    {
        SettingsStrings s = strings ?? SettingsStrings.Default;
        if (totalCount <= 0)
            return new StatusRowPresentation(s.StatusMcpNotConfigured, StatusTone.Neutral);

        int clampedRunning = Math.Clamp(runningCount, 0, totalCount);
        string text = s.StatusMcpCountTemplate
            .Replace("{total}", totalCount.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{running}", clampedRunning.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        StatusTone tone = clampedRunning < totalCount ? StatusTone.Warning : StatusTone.Ok;
        return new StatusRowPresentation(text, tone);
    }

    public static StatusRowPresentation FormatPersonaAndModel(
        string? personaDisplayName,
        string? modelId,
        SettingsStrings? strings = null,
        string? modelDisplayName = null)
    {
        SettingsStrings s = strings ?? SettingsStrings.Default;
        string persona = string.IsNullOrWhiteSpace(personaDisplayName) ? ChatStrings.Default.SenderAssistant : personaDisplayName.Trim();
        string model = !string.IsNullOrWhiteSpace(modelDisplayName)
            ? modelDisplayName.Trim()
            : s.ResolveModelDisplayName(modelId);

        string text = s.StatusPersonaModelTemplate
            .Replace("{persona}", persona, StringComparison.Ordinal)
            .Replace("{model}", model, StringComparison.Ordinal);

        return new StatusRowPresentation(text, StatusTone.Neutral);
    }

    public static StatusRowPresentation FormatLastError(RecentStatusError? lastError, SettingsStrings? strings = null)
    {
        SettingsStrings s = strings ?? SettingsStrings.Default;
        if (lastError is null || string.IsNullOrWhiteSpace(lastError.Message))
            return new StatusRowPresentation(s.StatusLastErrorNone, StatusTone.Neutral);

        string timeText = lastError.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        string text = s.StatusLastErrorTemplate
            .Replace("{time}", timeText, StringComparison.Ordinal)
            .Replace("{message}", lastError.Message.Trim(), StringComparison.Ordinal);

        return new StatusRowPresentation(text, StatusTone.Error);
    }

    // Strips secrets (such as API keys) and collapses whitespace so S-6 stays short and safe to display.
    public static string SanitizeErrorMessage(string? message, params string?[] secrets)
    {
        if (string.IsNullOrWhiteSpace(message))
            return string.Empty;

        string sanitized = message;
        if (secrets is not null)
        {
            foreach (string? secret in secrets)
            {
                if (!string.IsNullOrWhiteSpace(secret))
                    sanitized = GeminiModelProvider.RedactSecret(sanitized, secret);
            }
        }

        string singleLine = sanitized
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Trim();

        if (singleLine.Length > MaxErrorMessageLength)
            singleLine = singleLine[..(MaxErrorMessageLength - 1)] + "…";

        return singleLine;
    }
}
