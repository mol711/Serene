#nullable enable
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using Serene.Agent.Core;
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal sealed record AiConnectionTestResult(
    bool Succeeded,
    bool FormatOk,
    long ElapsedMs,
    string? ErrorCode,
    string? ProviderCode,
    string Message);

// Runs a single short generation against draft or saved AI settings (A-6 connection test).
// UI-independent so it can be exercised headlessly in RegressionTests with a stub HttpMessageHandler.
internal static class AiConnectionTester
{
    private const string TestUserPrompt = "こんにちは。接続テストです。短くあいさつしてください。";

    public static async Task<AiConnectionTestResult> TestAsync(
        AiConnectionSettings draftSettings,
        string? apiKey,
        SettingsStrings? strings = null,
        HttpMessageHandler? messageHandler = null,
        ConcurrentDictionary<string, OpenAiResponseFormatMode>? openAiFormatCache = null,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        if (draftSettings is null) throw new ArgumentNullException(nameof(draftSettings));
        SettingsStrings s = strings ?? SettingsStrings.Default;

        bool isCli = AiProviderIds.IsCli(draftSettings.Provider);
        string effectiveEndpoint = ModelProviderFactory.ResolveEffectiveEndpoint(draftSettings);
        AiEndpointValidationResult? validation = isCli ? null : AiEndpointValidator.Validate(effectiveEndpoint);
        if (validation is { IsValid: false })
        {
            return new AiConnectionTestResult(
                Succeeded: false,
                FormatOk: false,
                ElapsedMs: 0,
                ErrorCode: ModelErrorCodes.ProviderError,
                ProviderCode: "invalid_endpoint",
                Message: FormatEndpointError(validation.ErrorKind, s));
        }

        int timeoutMs = ModelProviderFactory.ResolveEffectiveTimeoutMs(draftSettings);
        var payload = new ModelGeneratePayload
        {
            Messages = new List<ModelMessage>
            {
                new()
                {
                    Role = ModelRoles.System,
                    Text = LlmDialogueResponder.BuildSystemPrompt("test", new PersonaDocument { PersonaId = "test", Name = "Serene" }, worldState: null)
                },
                new()
                {
                    Role = ModelRoles.User,
                    Text = TestUserPrompt
                }
            },
            TimeoutMs = timeoutMs
        };

        var stopwatch = Stopwatch.StartNew();
        using IModelProvider provider = ModelProviderFactory.CreateForDraft(
            draftSettings,
            explicitApiKey: apiKey,
            messageHandler: messageHandler,
            openAiFormatCache: openAiFormatCache,
            log: log);

        ModelGenerateResultPayload result = await provider
            .GenerateAsync(payload, cancellationToken)
            .ConfigureAwait(false);
        stopwatch.Stop();

        if (result.Error is not null)
        {
            string failureMessage = FormatError(result.Error, s, draftSettings.Provider);
            return new AiConnectionTestResult(
                Succeeded: false,
                FormatOk: false,
                ElapsedMs: stopwatch.ElapsedMilliseconds,
                ErrorCode: result.Error.Code,
                ProviderCode: result.Error.ProviderCode,
                Message: failureMessage);
        }

        bool formatOk = IsStructuredReplyOk(result.Text);
        string template = formatOk ? s.AiTestSuccessFormatOkTemplate : s.AiTestSuccessFormatBrokenTemplate;
        string successMessage = template.Replace(
            "{elapsedMs}",
            stopwatch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);

        return new AiConnectionTestResult(
            Succeeded: true,
            FormatOk: formatOk,
            ElapsedMs: stopwatch.ElapsedMilliseconds,
            ErrorCode: null,
            ProviderCode: null,
            Message: successMessage);
    }

    // Uses LlmDialogueResponder.ParseDecision to check whether structured JSON with string 'reply' parsed cleanly.
    public static bool IsStructuredReplyOk(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return false;

        var parseWarnings = new List<string>();
        DialogueDecision decision = LlmDialogueResponder.ParseDecision(rawText, parseWarnings.Add);
        return parseWarnings.Count == 0 && !string.IsNullOrWhiteSpace(decision.ReplyText);
    }

    public static string FormatEndpointError(AiEndpointErrorKind errorKind, SettingsStrings? strings = null)
    {
        SettingsStrings s = strings ?? SettingsStrings.Default;
        return errorKind switch
        {
            AiEndpointErrorKind.CredentialsNotAllowed => s.AiErrorEndpointCredentialsNotAllowed,
            AiEndpointErrorKind.UnsupportedScheme => s.AiErrorEndpointUnsupportedScheme,
            AiEndpointErrorKind.InsecureHttpHost => s.AiErrorEndpointInsecureHttp,
            _ => s.AiErrorEndpointInvalidUrl
        };
    }

    public static string FormatError(ModelError error, SettingsStrings? strings = null, string? providerId = null)
    {
        SettingsStrings s = strings ?? SettingsStrings.Default;
        string code = (error.Code ?? string.Empty).Trim();
        string providerCode = (error.ProviderCode ?? string.Empty).Trim();

        if (AiProviderIds.IsCli(providerId))
        {
            CliAgentKind kind = string.Equals(AiProviderIds.Normalize(providerId), AiProviderIds.ClaudeCli, StringComparison.Ordinal)
                ? CliAgentKind.Claude
                : CliAgentKind.Codex;
            string cliName = CliModelProvider.ExecutableName(kind);
            if (string.Equals(providerCode, CliModelProvider.ProviderCodeNotFound, StringComparison.Ordinal))
                return s.AiTestFailedCliNotFound.Replace("{cli}", cliName, StringComparison.Ordinal);
            if (string.Equals(code, ModelErrorCodes.AuthFailed, StringComparison.Ordinal))
            {
                return s.AiTestFailedCliNotLoggedIn
                    .Replace("{cli}", cliName, StringComparison.Ordinal)
                    .Replace("{command}", CliModelProvider.LoginCommand(kind), StringComparison.Ordinal);
            }
        }

        return code switch
        {
            ModelErrorCodes.AuthFailed => s.AiTestFailedAuth,
            ModelErrorCodes.QuotaExceeded => s.AiTestFailedQuota,
            ModelErrorCodes.RateLimited => s.AiTestFailedRateLimit,
            ModelErrorCodes.BlockedBySafety => s.AiTestFailedSafety,
            ModelErrorCodes.Timeout => s.AiTestFailedTimeout,
            ModelErrorCodes.Network => s.AiTestFailedNetwork,
            ModelErrorCodes.Cancelled => s.AiTestFailedCancelled,
            ModelErrorCodes.ProviderError when string.Equals(providerCode, "model_not_found", StringComparison.OrdinalIgnoreCase) =>
                s.AiTestFailedModelNotFound,
            ModelErrorCodes.ProviderError when string.Equals(providerCode, "invalid_endpoint", StringComparison.OrdinalIgnoreCase) =>
                s.AiTestFailedInvalidEndpoint,
            _ => s.AiTestFailedProvider
        };
    }
}
