#nullable enable
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Formats message-contract §5.6 error classifications for the chat UI so the user sees what happened and whether retry is possible.
internal static class DialogueErrorFormatter
{
    // Returns null when the error should not be shown to the user (cancelled per message-contract §5.6).
    public static string? Format(ErrorPayload? error)
    {
        string code = error?.Code ?? string.Empty;
        return code switch
        {
            ModelErrorCodes.AuthFailed =>
                $"[{ModelErrorCodes.AuthFailed}] API キーが未設定か無効です。環境変数 {GeminiModelProvider.ApiKeyEnvironmentVariable} を確認してください。",
            ModelErrorCodes.QuotaExceeded =>
                $"[{ModelErrorCodes.QuotaExceeded}] 利用枠の上限に達しました。時間をおいて再試行してください。",
            ModelErrorCodes.RateLimited =>
                $"[{ModelErrorCodes.RateLimited}] 短時間に呼び出しすぎました。少し待ってから再送できます。",
            ModelErrorCodes.BlockedBySafety =>
                $"[{ModelErrorCodes.BlockedBySafety}] 安全フィルターで止められました。言い換えて再送できます。",
            ModelErrorCodes.Timeout =>
                $"[{ModelErrorCodes.Timeout}] 応答がタイムアウトしました。もう一度送信できます。",
            ModelErrorCodes.Network =>
                $"[{ModelErrorCodes.Network}] 接続先に届きませんでした。ネットワーク接続を確認して再送できます。",
            ModelErrorCodes.Cancelled => null,
            ModelErrorCodes.ProviderError =>
                $"[{ModelErrorCodes.ProviderError}] 接続先でエラーが起きました。もう一度送信できます。",
            _ => string.IsNullOrWhiteSpace(code)
                ? "送信できませんでした。もう一度送信できます。"
                : $"[{code}] 送信できませんでした: {error?.Message}"
        };
    }

    public static string FormatTimeout() =>
        $"[{ModelErrorCodes.Timeout}] AI からの返事がタイムアウトしました。もう一度送信できます。";
}
