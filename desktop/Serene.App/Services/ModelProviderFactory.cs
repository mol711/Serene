#nullable enable
using System.Collections.Concurrent;
using System.Net.Http;
using Serene.Agent.Core;

namespace Serene.Desktop;

internal sealed record ActiveAiDisplayInfo(
    string ProviderId,
    string ProviderDisplayName,
    string ModelName);

// Single factory for creating IModelProvider instances from saved settings or draft UI inputs (U2 §5).
internal static class ModelProviderFactory
{
    // CLI providers have no endpoint: an empty string.
    public static string GetDefaultEndpoint(string providerId) => AiProviderIds.Normalize(providerId) switch
    {
        AiProviderIds.OpenAiCompatible => OpenAiCompatibleModelProvider.DefaultEndpointUrl,
        AiProviderIds.ClaudeCli or AiProviderIds.CodexCli or AiProviderIds.AntigravityCli => string.Empty,
        _ => GeminiModelProvider.DefaultEndpointUrl
    };

    // CLI providers default to an empty model name, which means "the CLI's own default model".
    public static string GetDefaultModel(string providerId) => AiProviderIds.Normalize(providerId) switch
    {
        AiProviderIds.OpenAiCompatible => OpenAiCompatibleModelProvider.DefaultModel,
        AiProviderIds.ClaudeCli or AiProviderIds.CodexCli or AiProviderIds.AntigravityCli => string.Empty,
        _ => GeminiModelProvider.DefaultModel
    };

    public static string ResolveEffectiveEndpoint(AiConnectionSettings? settings)
    {
        string providerId = settings is null ? AiProviderIds.Gemini : AiProviderIds.Normalize(settings.Provider);
        if (AiProviderIds.IsCli(providerId))
            return string.Empty;
        string? configured = AiConnectionSettings.NormalizeOptionalText(settings?.Endpoint);
        return configured ?? GetDefaultEndpoint(providerId);
    }

    public static string ResolveEffectiveModel(AiConnectionSettings? settings)
    {
        if (settings is null)
            return GeminiModelProvider.ResolveModelFromEnvironment();

        string providerId = AiProviderIds.Normalize(settings.Provider);
        string? configured = AiConnectionSettings.NormalizeOptionalText(settings.Model);
        if (configured is not null)
            return configured;

        return GetDefaultModel(providerId);
    }

    public static int ResolveEffectiveTimeoutMs(AiConnectionSettings? settings)
    {
        if (settings is null)
            return LlmDialogueResponder.ResolveTimeoutMsFromEnvironment();

        return AiConnectionSettings.ClampTimeoutSeconds(settings.TimeoutSeconds) * 1000;
    }

    public static ActiveAiDisplayInfo ResolveDisplayInfo(AiConnectionSettings? settings, SettingsStrings? strings = null)
    {
        SettingsStrings s = strings ?? SettingsStrings.Default;
        string providerId = settings is null ? AiProviderIds.Gemini : AiProviderIds.Normalize(settings.Provider);
        string providerName = providerId switch
        {
            AiProviderIds.OpenAiCompatible => s.StatusAiProviderOpenAiCompatible,
            AiProviderIds.ClaudeCli => s.StatusAiProviderClaudeCli,
            AiProviderIds.CodexCli => s.StatusAiProviderCodexCli,
            AiProviderIds.AntigravityCli => s.StatusAiProviderAntigravityCli,
            _ => s.StatusAiProviderGemini
        };
        string modelName = ResolveEffectiveModel(settings);
        if (modelName.Length == 0)
            modelName = s.StatusAiModelCliDefault;
        return new ActiveAiDisplayInfo(providerId, providerName, modelName);
    }

    // Creates an IModelProvider from saved settings.json ("ai" section, or null when absent) and SecretsStore.
    public static IModelProvider CreateFromSettings(
        AiConnectionSettings? settings,
        SecretsStore secretsStore,
        HttpMessageHandler? messageHandler = null,
        ConcurrentDictionary<string, OpenAiResponseFormatMode>? openAiFormatCache = null,
        Action<string>? log = null)
    {
        if (secretsStore is null) throw new ArgumentNullException(nameof(secretsStore));

        if (settings is null)
        {
            // Legacy compatibility: when "ai" is absent from settings.json, use Gemini with env vars
            // (while still honoring a key saved in secrets.dat if present).
            return WithRetry(new GeminiModelProvider(
                messageHandler: messageHandler,
                apiKeyProvider: () => secretsStore.ResolveApiKey(AiProviderIds.Gemini, log).Value,
                modelProvider: GeminiModelProvider.ResolveModelFromEnvironment,
                defaultTimeoutMsProvider: LlmDialogueResponder.ResolveTimeoutMsFromEnvironment,
                endpointUrl: GeminiModelProvider.DefaultEndpointUrl,
                log: log), LlmDialogueResponder.ResolveTimeoutMsFromEnvironment, log);
        }

        string providerId = AiProviderIds.Normalize(settings.Provider);
        string effectiveEndpoint = ResolveEffectiveEndpoint(settings);
        string effectiveModel = ResolveEffectiveModel(settings);
        int timeoutMs = ResolveEffectiveTimeoutMs(settings);

        IModelProvider provider = CreateCore(
            providerId: providerId,
            endpointUrl: effectiveEndpoint,
            modelName: effectiveModel,
            apiKeyProvider: () => secretsStore.ResolveApiKey(providerId, log).Value,
            defaultTimeoutMs: timeoutMs,
            messageHandler: messageHandler,
            openAiFormatCache: openAiFormatCache,
            log: log);
        // The CLI providers have no HTTP status to retry on.
        return AiProviderIds.IsCli(providerId) ? provider : WithRetry(provider, () => timeoutMs, log);
    }

    // Chat replies retry a busy service (429 rate limit, 503) within the same timeout (RetryingModelProvider).
    // The connection test (CreateForDraft) does not, so it shows the service's first answer.
    private static IModelProvider WithRetry(IModelProvider provider, Func<int> defaultTimeoutMs, Action<string>? log) =>
        new RetryingModelProvider(provider, defaultTimeoutMs, log);

    // Creates a temporary IModelProvider for unsaved draft values (e.g., A-6 connection test).
    public static IModelProvider CreateForDraft(
        AiConnectionSettings draftSettings,
        string? explicitApiKey,
        HttpMessageHandler? messageHandler = null,
        ConcurrentDictionary<string, OpenAiResponseFormatMode>? openAiFormatCache = null,
        Action<string>? log = null)
    {
        if (draftSettings is null) throw new ArgumentNullException(nameof(draftSettings));

        string providerId = AiProviderIds.Normalize(draftSettings.Provider);
        string effectiveEndpoint = ResolveEffectiveEndpoint(draftSettings);
        string effectiveModel = ResolveEffectiveModel(draftSettings);
        int timeoutMs = ResolveEffectiveTimeoutMs(draftSettings);
        string? keyCopy = string.IsNullOrWhiteSpace(explicitApiKey) ? null : explicitApiKey.Trim();

        return CreateCore(
            providerId: providerId,
            endpointUrl: effectiveEndpoint,
            modelName: effectiveModel,
            apiKeyProvider: () => keyCopy,
            defaultTimeoutMs: timeoutMs,
            messageHandler: messageHandler,
            openAiFormatCache: openAiFormatCache,
            log: log);
    }

    private static IModelProvider CreateCore(
        string providerId,
        string endpointUrl,
        string? modelName,
        Func<string?> apiKeyProvider,
        int defaultTimeoutMs,
        HttpMessageHandler? messageHandler,
        ConcurrentDictionary<string, OpenAiResponseFormatMode>? openAiFormatCache,
        Action<string>? log)
    {
        if (AiProviderIds.IsCli(providerId))
        {
            return new CliModelProvider(
                AiProviderIds.ToCliKind(providerId),
                modelProvider: () => modelName,
                defaultTimeoutMsProvider: () => defaultTimeoutMs,
                log: log);
        }

        if (string.Equals(providerId, AiProviderIds.OpenAiCompatible, StringComparison.Ordinal))
        {
            return new OpenAiCompatibleModelProvider(
                endpointUrl: endpointUrl,
                apiKeyProvider: apiKeyProvider,
                modelProvider: () => modelName,
                messageHandler: messageHandler,
                defaultTimeoutMsProvider: () => defaultTimeoutMs,
                formatModeCache: openAiFormatCache,
                log: log);
        }

        return new GeminiModelProvider(
            messageHandler: messageHandler,
            apiKeyProvider: apiKeyProvider,
            modelProvider: () => modelName ?? GeminiModelProvider.DefaultModel,
            defaultTimeoutMsProvider: () => defaultTimeoutMs,
            endpointUrl: endpointUrl,
            log: log);
    }
}
