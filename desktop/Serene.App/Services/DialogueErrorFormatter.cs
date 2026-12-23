#nullable enable
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Resolved UI presentation for a dialogue error: classification code, localized user message, and retry availability.
internal sealed record DialogueErrorPresentation(string Code, string Message, bool CanRetry);

// Maps message-contract §5.6 error classifications to ChatStrings messages and retry availability (A7).
internal static class DialogueErrorFormatter
{
    public static bool IsRetryable(string? code) => code is
        ModelErrorCodes.Timeout or
        ModelErrorCodes.Network or
        ModelErrorCodes.RateLimited or
        ModelErrorCodes.ProviderError;

    // Returns null when the error should not be shown to the user (cancelled per message-contract §5.6).
    public static DialogueErrorPresentation? Resolve(ErrorPayload? error, ChatStrings? strings = null)
    {
        ChatStrings s = strings ?? ChatStrings.Default;
        string code = (error?.Code ?? string.Empty).Trim();

        return code switch
        {
            ModelErrorCodes.AuthFailed =>
                new DialogueErrorPresentation(ModelErrorCodes.AuthFailed, s.ErrorAuthFailed, CanRetry: false),
            ModelErrorCodes.QuotaExceeded =>
                new DialogueErrorPresentation(ModelErrorCodes.QuotaExceeded, s.ErrorQuotaExceeded, CanRetry: false),
            ModelErrorCodes.RateLimited =>
                new DialogueErrorPresentation(ModelErrorCodes.RateLimited, s.ErrorRateLimited, CanRetry: true),
            ModelErrorCodes.BlockedBySafety =>
                new DialogueErrorPresentation(ModelErrorCodes.BlockedBySafety, s.ErrorBlockedBySafety, CanRetry: false),
            ModelErrorCodes.Timeout =>
                new DialogueErrorPresentation(ModelErrorCodes.Timeout, s.ErrorTimeout, CanRetry: true),
            ModelErrorCodes.Network =>
                new DialogueErrorPresentation(ModelErrorCodes.Network, s.ErrorNetwork, CanRetry: true),
            ModelErrorCodes.Cancelled => null,
            ModelErrorCodes.ProviderError =>
                new DialogueErrorPresentation(ModelErrorCodes.ProviderError, s.ErrorProviderError, CanRetry: true),
            _ => new DialogueErrorPresentation(
                code,
                s.ErrorSendFailed,
                CanRetry: true)
        };
    }

    public static DialogueErrorPresentation ResolveTimeout(ChatStrings? strings = null)
    {
        ChatStrings s = strings ?? ChatStrings.Default;
        return new DialogueErrorPresentation(ModelErrorCodes.Timeout, s.ErrorTimeout, CanRetry: true);
    }

    public static DialogueErrorPresentation ResolveSendFailure(ChatStrings? strings = null)
    {
        ChatStrings s = strings ?? ChatStrings.Default;
        return new DialogueErrorPresentation(string.Empty, s.ErrorSendFailed, CanRetry: true);
    }

    public static DialogueErrorPresentation ResolveAgentUnavailable(ChatStrings? strings = null)
    {
        ChatStrings s = strings ?? ChatStrings.Default;
        return new DialogueErrorPresentation(string.Empty, s.ErrorAgentUnavailable, CanRetry: false);
    }

    // Backwards-compatible single-line formatting including the classification code (used by A5 tests and logs).
    public static string? Format(ErrorPayload? error, ChatStrings? strings = null)
    {
        DialogueErrorPresentation? presentation = Resolve(error, strings);
        if (presentation is null) return null;
        return string.IsNullOrEmpty(presentation.Code)
            ? presentation.Message
            : $"[{presentation.Code}] {presentation.Message}";
    }

    public static string FormatTimeout(ChatStrings? strings = null)
    {
        DialogueErrorPresentation presentation = ResolveTimeout(strings);
        return $"[{presentation.Code}] {presentation.Message}";
    }
}
