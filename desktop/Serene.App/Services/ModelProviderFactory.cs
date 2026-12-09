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
    public static string GetDefaultEndpoint(string providerId) =>
        string.Equals(AiProviderIds.Normalize(providerId), AiProviderIds.OpenAiCompatible, StringComparison.Ordinal)
            ? OpenAiCompatibleModelProvider.DefaultEndpointUrl
            : GeminiModelProvider.DefaultEndpointUrl;

    public static string GetDefaultModel(string providerId) =>
        string.Equals(AiProviderIds.Normalize(providerId), AiProviderIds.OpenAiCompatible, StringComparison.Ordinal)
            ? OpenAiCompatibleModelProvider.DefaultModel
            : GeminiModelProvider.DefaultModel;

    public static string ResolveEffectiveEndpoint(AiConnectionSettings? settings)
    {
        string providerId = settings is null ? AiProviderIds.Gemini : AiProviderIds.Normalize(settings.Provider);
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
        string providerName = string.Equals(providerId, AiProviderIds.OpenAiCompatible, StringComparison.Ordinal)
            ? s.StatusAiProviderOpenAiCompatible
            : s.StatusAiProviderGemini;
        string modelName = ResolveEffectiveModel(settings);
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
            return new GeminiModelProvider(
                messageHandler: messageHandler,
                apiKeyProvider: () => secretsStore.ResolveApiKey(AiProviderIds.Gemini, log).Value,
                modelProvider: GeminiModelProvider.ResolveModelFromEnvironment,
                defaultTimeoutMsProvider: LlmDialogueResponder.ResolveTimeoutMsFromEnvironment,
                endpointUrl: GeminiModelProvider.DefaultEndpointUrl,
                log: log);
        }

        string providerId = AiProviderIds.Normalize(settings.Provider);
        string effectiveEndpoint = ResolveEffectiveEndpoint(settings);
        string effectiveModel = ResolveEffectiveModel(settings);
        int timeoutMs = ResolveEffectiveTimeoutMs(settings);

        return CreateCore(
            providerId: providerId,
            endpointUrl: effectiveEndpoint,
            modelName: effectiveModel,
            apiKeyProvider: () => secretsStore.ResolveApiKey(providerId, log).Value,
            defaultTimeoutMs: timeoutMs,
            messageHandler: messageHandler,
            openAiFormatCache: openAiFormatCache,
            log: log);
    }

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
