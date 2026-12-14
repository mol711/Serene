#nullable enable
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Holds all user-facing chat UI strings loaded from Strings/Chat.ja.json (B1 customization hook).
// Missing or broken entries safely fall back to built-in defaults so UI rendering never crashes.
internal sealed record ChatStrings
{
    public const string DefaultRelativePath = "Strings/Chat.ja.json";

    public static ChatStrings Default { get; } = new();

    public string SenderUser { get; init; } = "あなた";
    public string SenderAssistant { get; init; } = "もがな";
    public string SendButton { get; init; } = "送信";
    public string RetryButton { get; init; } = "再試行";
    public string RestartAgentButton { get; init; } = "AI を再起動";
    public string OpenSettingsButton { get; init; } = "設定を開く";
    public string DeveloperSectionTitle { get; init; } = "開発用";
    public string InputPlaceholder { get; init; } = "メッセージを入力（Enter で送信 / Shift+Enter で改行）";
    public string EmptyHistoryMessage { get; init; } = "メッセージを入力して会話を始めましょう。";
    public string ThinkingMessage { get; init; } = "考え中…";
    public string QueuedMessageBadge { get; init; } = "送信待ち";
    public string QueueFullNotice { get; init; } = "返事が来るまでお待ちください";

    public string StatusStarting { get; init; } = "AI を起動中…";
    public string StatusReady { get; init; } = "AI と接続中";
    public string StatusReconnecting { get; init; } = "AI が停止しています。再起動中…";
    public string StatusVersionMismatch { get; init; } = "AI の版が合いません。";
    public string StatusFailed { get; init; } = "AI を起動できません";
    public string StatusStopped { get; init; } = "AI は停止中";
    public string StatusPersonaSwitched { get; init; } = "{name} に切り替えました";
    public string StatusUsingTool { get; init; } = "道具を使っています…";
    public string ToolApprovalTitleTemplate { get; init; } = "{name} が道具を使おうとしています";
    public string ToolApprovalToolLabel { get; init; } = "道具";
    public string ToolApprovalArgumentsLabel { get; init; } = "引数";
    public string ToolApprovalArgumentsEmpty { get; init; } = "（引数なし）";
    public string ToolApprovalDenyButton { get; init; } = "許可しない";
    public string ToolApprovalAllowOnceButton { get; init; } = "今回だけ許可";
    public string ToolApprovalTimeoutHint { get; init; } = "60秒以内に選ばないと自動で許可しないになります";
    public string LogLocationTemplate { get; init; } = "ログの場所: {path}";

    public string ErrorAuthFailed { get; init; } =
        "AI に認証されませんでした。設定の『AI の接続』で、API キー（Gemini など）か、CLI のログイン（Claude / Codex / Antigravity）を確認してください。";
    public string ErrorQuotaExceeded { get; init; } =
        "利用枠の上限に達しました。しばらく時間をおいてから試してください。";
    public string ErrorRateLimited { get; init; } =
        "短時間に送信しすぎました。少し待ってから再試行してください。";
    public string ErrorBlockedBySafety { get; init; } =
        "安全フィルターで止められました。表現を変えてもう一度送ってみてください。";
    public string ErrorTimeout { get; init; } =
        "返事が時間内に届きませんでした。もう一度試してください。";
    public string ErrorNetwork { get; init; } =
        "接続先に届きませんでした。ネットワーク接続を確認して再試行してください。";
    public string ErrorProviderError { get; init; } =
        "AI サービス側でエラーが起きました。もう一度試してください。";
    public string ErrorSendFailed { get; init; } =
        "メッセージを送信できませんでした。もう一度試してください。";
    public string ErrorAgentUnavailable { get; init; } =
        "AI に接続できていません。接続を待ってから送信してください。";

    public string EmotionJoy { get; init; } = "うれしい";
    public string EmotionSadness { get; init; } = "かなしい";
    public string EmotionAnger { get; init; } = "おこっている";
    public string EmotionSurprise { get; init; } = "おどろき";
    public string EmotionCuriosity { get; init; } = "きょうみ";
    public string EmotionBoredom { get; init; } = "のんびり";

    public static ChatStrings LoadDefault(string? baseDirectory = null, Action<string>? log = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        string path = Path.Combine(root, "Strings", "Chat.ja.json");
        return LoadFromFile(path, log);
    }

    public static ChatStrings LoadFromFile(string path, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            log?.Invoke($"Chat strings file not found; using defaults ({Path.GetFileName(path)}).");
            return Default;
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return LoadFromJson(json, log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Could not read chat strings file; using defaults ({ex.GetType().Name}).");
            return Default;
        }
    }

    public static ChatStrings LoadFromJson(string? json, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;

        try
        {
            var token = JToken.Parse(json);
            if (token is not JObject obj)
            {
                log?.Invoke("Chat strings JSON root is not an object; using defaults.");
                return Default;
            }

            return new ChatStrings
            {
                SenderUser = ReadString(obj, "senderUser", Default.SenderUser),
                SenderAssistant = ReadString(obj, "senderAssistant", Default.SenderAssistant),
                SendButton = ReadString(obj, "sendButton", Default.SendButton),
                RetryButton = ReadString(obj, "retryButton", Default.RetryButton),
                RestartAgentButton = ReadString(obj, "restartAgentButton", Default.RestartAgentButton),
                OpenSettingsButton = ReadString(obj, "openSettingsButton", Default.OpenSettingsButton),
                DeveloperSectionTitle = ReadString(obj, "developerSectionTitle", Default.DeveloperSectionTitle),
                InputPlaceholder = ReadString(obj, "inputPlaceholder", Default.InputPlaceholder),
                EmptyHistoryMessage = ReadString(obj, "emptyHistoryMessage", Default.EmptyHistoryMessage),
                ThinkingMessage = ReadString(obj, "thinkingMessage", Default.ThinkingMessage),
                QueuedMessageBadge = ReadString(obj, "queuedMessageBadge", Default.QueuedMessageBadge),
                QueueFullNotice = ReadString(obj, "queueFullNotice", Default.QueueFullNotice),
                StatusStarting = ReadString(obj, "statusStarting", Default.StatusStarting),
                StatusReady = ReadString(obj, "statusReady", Default.StatusReady),
                StatusReconnecting = ReadString(obj, "statusReconnecting", Default.StatusReconnecting),
                StatusVersionMismatch = ReadString(obj, "statusVersionMismatch", Default.StatusVersionMismatch),
                StatusFailed = ReadString(obj, "statusFailed", Default.StatusFailed),
                StatusStopped = ReadString(obj, "statusStopped", Default.StatusStopped),
                StatusPersonaSwitched = ReadString(obj, "statusPersonaSwitched", Default.StatusPersonaSwitched),
                StatusUsingTool = ReadString(obj, "statusUsingTool", Default.StatusUsingTool),
                ToolApprovalTitleTemplate = ReadString(obj, "toolApprovalTitleTemplate", Default.ToolApprovalTitleTemplate),
                ToolApprovalToolLabel = ReadString(obj, "toolApprovalToolLabel", Default.ToolApprovalToolLabel),
                ToolApprovalArgumentsLabel = ReadString(obj, "toolApprovalArgumentsLabel", Default.ToolApprovalArgumentsLabel),
                ToolApprovalArgumentsEmpty = ReadString(obj, "toolApprovalArgumentsEmpty", Default.ToolApprovalArgumentsEmpty),
                ToolApprovalDenyButton = ReadString(obj, "toolApprovalDenyButton", Default.ToolApprovalDenyButton),
                ToolApprovalAllowOnceButton = ReadString(obj, "toolApprovalAllowOnceButton", Default.ToolApprovalAllowOnceButton),
                ToolApprovalTimeoutHint = ReadString(obj, "toolApprovalTimeoutHint", Default.ToolApprovalTimeoutHint),
                LogLocationTemplate = ReadString(obj, "logLocationTemplate", Default.LogLocationTemplate),
                ErrorAuthFailed = ReadString(obj, "errorAuthFailed", Default.ErrorAuthFailed),
                ErrorQuotaExceeded = ReadString(obj, "errorQuotaExceeded", Default.ErrorQuotaExceeded),
                ErrorRateLimited = ReadString(obj, "errorRateLimited", Default.ErrorRateLimited),
                ErrorBlockedBySafety = ReadString(obj, "errorBlockedBySafety", Default.ErrorBlockedBySafety),
                ErrorTimeout = ReadString(obj, "errorTimeout", Default.ErrorTimeout),
                ErrorNetwork = ReadString(obj, "errorNetwork", Default.ErrorNetwork),
                ErrorProviderError = ReadString(obj, "errorProviderError", Default.ErrorProviderError),
                ErrorSendFailed = ReadString(obj, "errorSendFailed", Default.ErrorSendFailed),
                ErrorAgentUnavailable = ReadString(obj, "errorAgentUnavailable", Default.ErrorAgentUnavailable),
                EmotionJoy = ReadString(obj, "emotionJoy", Default.EmotionJoy),
                EmotionSadness = ReadString(obj, "emotionSadness", Default.EmotionSadness),
                EmotionAnger = ReadString(obj, "emotionAnger", Default.EmotionAnger),
                EmotionSurprise = ReadString(obj, "emotionSurprise", Default.EmotionSurprise),
                EmotionCuriosity = ReadString(obj, "emotionCuriosity", Default.EmotionCuriosity),
                EmotionBoredom = ReadString(obj, "emotionBoredom", Default.EmotionBoredom)
            };
        }
        catch (JsonException ex)
        {
            log?.Invoke($"Invalid chat strings JSON; using defaults ({ex.Message}).");
            return Default;
        }
    }

    public string FormatAgentStatus(AgentSessionStatus status) => status switch
    {
        AgentSessionStatus.Starting => StatusStarting,
        AgentSessionStatus.Ready => StatusReady,
        AgentSessionStatus.Reconnecting => StatusReconnecting,
        AgentSessionStatus.VersionMismatch => StatusVersionMismatch,
        AgentSessionStatus.Failed => StatusFailed,
        AgentSessionStatus.Stopped => StatusStopped,
        _ => StatusStopped
    };

    public string FormatLogLocation(string logPath)
    {
        string safePath = logPath ?? string.Empty;
        return LogLocationTemplate.Contains("{path}", StringComparison.Ordinal)
            ? LogLocationTemplate.Replace("{path}", safePath, StringComparison.Ordinal)
            : $"{LogLocationTemplate} {safePath}".Trim();
    }

    public string FormatPersonaSwitched(string assistantName)
    {
        string safeName = string.IsNullOrWhiteSpace(assistantName) ? SenderAssistant : assistantName;
        return StatusPersonaSwitched.Contains("{name}", StringComparison.Ordinal)
            ? StatusPersonaSwitched.Replace("{name}", safeName, StringComparison.Ordinal)
            : StatusPersonaSwitched;
    }

    public string FormatToolApprovalTitle(string personaDisplayName)
    {
        string safeName = string.IsNullOrWhiteSpace(personaDisplayName) ? SenderAssistant : personaDisplayName;
        return ToolApprovalTitleTemplate.Contains("{name}", StringComparison.Ordinal)
            ? ToolApprovalTitleTemplate.Replace("{name}", safeName, StringComparison.Ordinal)
            : ToolApprovalTitleTemplate;
    }

    public string? GetEmotionLabel(string? dominant) => dominant switch
    {
        EmotionComponents.Joy => EmotionJoy,
        EmotionComponents.Sadness => EmotionSadness,
        EmotionComponents.Anger => EmotionAnger,
        EmotionComponents.Surprise => EmotionSurprise,
        EmotionComponents.Curiosity => EmotionCuriosity,
        EmotionComponents.Boredom => EmotionBoredom,
        _ => null
    };

    private static string ReadString(JObject obj, string key, string fallback)
    {
        if (obj.TryGetValue(key, StringComparison.Ordinal, out JToken? token) &&
            token.Type == JTokenType.String)
        {
            string? value = (string?)token;
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return fallback;
    }
}
