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
    public string MainConversationTitle { get; init; } = "大きな会話";
    public string ToggleSidebarButton { get; init; } = "サイドバーの表示・非表示";
    public string MinimizeWindowButton { get; init; } = "最小化";
    public string CloseWindowButton { get; init; } = "閉じる";
    public string ProjectsHeading { get; init; } = "プロジェクト";
    public string NewSideConversationButton { get; init; } = "新しいサイドの会話";
    public string BackToMainButton { get; init; } = "大きな会話へ戻る";
    public string BranchFromMessage { get; init; } = "ここから分岐";
    public string CloseSideConversationButton { get; init; } = "サイドの会話を閉じる";
    public string SideConversationQuoteLabel { get; init; } = "分岐の元の発言";
    public string SideConversationQuotePrefix { get; init; } = "（大きな会話の、次の発言から分岐した会話です）";
    public string NewConversationDialogTitle { get; init; } = "サイドの会話を作る";
    public string NewConversationProjectLabel { get; init; } = "プロジェクト（新しい名前を入れると作ります）";
    public string NewConversationTitleLabel { get; init; } = "題名（空なら引用から付けます）";
    public string NewConversationCreateButton { get; init; } = "作る";
    public string NewConversationCancelButton { get; init; } = "やめる";
    public string DefaultProjectName { get; init; } = "プロジェクト 1";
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
    public string TaskApprovalTitleTemplate { get; init; } = "{name} が作業を始めようとしています";
    public string TaskApprovalSearchTitleTemplate { get; init; } = "{name} が Web を検索しようとしています";
    public string TaskApprovalSummaryLabel { get; init; } = "作業の内容";
    public string TaskApprovalSearchQueryLabel { get; init; } = "検索の言葉";
    public string TaskApprovalSearchQueryTemplate { get; init; } = "「{query}」を検索します";
    public string TaskApprovalWorkspaceLabel { get; init; } = "作業フォルダ";
    public string TaskApprovalAccessLabel { get; init; } = "権限";
    public string TaskApprovalAccessReadOnly { get; init; } = "読むだけ";
    public string TaskApprovalAccessWebSearch { get; init; } = "Web 検索のみ";
    public string TaskApprovalCancelButton { get; init; } = "やめる";
    public string TaskApprovalStartButton { get; init; } = "始める";
    public string TaskApprovalTimeoutHint { get; init; } = "60秒以内に選ばないと自動でやめるになります";
    public string TaskCancelButton { get; init; } = "中断";
    public string TaskProgressPreparing { get; init; } = "作業を準備しています…";
    public string TaskProgressStarting { get; init; } = "作業を開始しています…";
    public string VoiceMicButton { get; init; } = "話す";
    public string VoiceStopButton { get; init; } = "止める";
    public string VoiceMicTooltip { get; init; } = "押して話し、もう一度押すと送ります";
    public string VoiceStarting { get; init; } = "音声認識を準備しています…";
    public string VoiceListening { get; init; } = "聞いています…（もう一度押すと送ります）";
    public string VoiceTranscribing { get; init; } = "文字にしています…";
    public string VoiceNoSpeech { get; init; } = "声が聞き取れませんでした。もう一度話してください";
    public string VoiceNoMicrophone { get; init; } = "マイクが見つかりません";
    public string VoiceAsrMissing { get; init; } = "音声認識のファイルがありません（tools/voice/README.md の手順で取得してください）";
    public string VoiceAsrFailed { get; init; } = "音声認識を使えませんでした";
    public string VoiceTtsUnavailable { get; init; } = "読み上げできません。VOICEVOX を起動してください";
    public string VoiceTtsNoStyle { get; init; } = "読み上げの声が設定されていません（settings.json の voice.voicevoxStyleId）";
    public string VoiceTtsFailed { get; init; } = "読み上げに失敗しました";
    public string TaskProgressRunning { get; init; } = "作業を進めています…";
    public string TaskProgressReadingFileTemplate { get; init; } = "「{file}」を読んでいます…";
    public string TaskProgressReadingFileGeneric { get; init; } = "ファイルを読んでいます…";
    public string TaskProgressSearchingWeb { get; init; } = "Web を調べています…";
    public string TaskProgressResearching { get; init; } = "詳しく調べています…";
    public string TaskProgressDeniedOutside { get; init; } = "作業フォルダの外なので読めませんでした";
    public string TaskStatusCompleted { get; init; } = "作業が完了しました";
    public string TaskStatusCancelled { get; init; } = "作業を中断しました";
    public string TaskStatusTimeout { get; init; } = "作業が時間切れになりました（5分）";
    public string TaskStatusFailed { get; init; } = "作業に失敗しました";
    public string TaskErrorCliNotFound { get; init; } = "agy が見つかりません。Antigravity CLI がインストールされているか確認してください。";
    public string TaskErrorNotLoggedIn { get; init; } = "agy にログインしていません。ターミナルで「agy login」を実行してログインしてください。";
    public string TaskErrorGateUnavailable { get; init; } = "安全確認（門番）を開始できなかったため、作業を中止しました。";
    public string TaskErrorWorkspaceConflict { get; init; } = "作業フォルダに既存の .git または .agents があるため、作業を開始できませんでした。";
    public string TaskErrorProviderFailed { get; init; } = "作業の実行中にエラーが起きました。";
    public string TaskErrorInvalidSearchResult { get; init; } = "検索結果を正しく読み取れませんでした。";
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
                MainConversationTitle = ReadString(obj, "mainConversationTitle", Default.MainConversationTitle),
                ToggleSidebarButton = ReadString(obj, "toggleSidebarButton", Default.ToggleSidebarButton),
                MinimizeWindowButton = ReadString(obj, "minimizeWindowButton", Default.MinimizeWindowButton),
                CloseWindowButton = ReadString(obj, "closeWindowButton", Default.CloseWindowButton),
                ProjectsHeading = ReadString(obj, "projectsHeading", Default.ProjectsHeading),
                NewSideConversationButton = ReadString(obj, "newSideConversationButton", Default.NewSideConversationButton),
                BackToMainButton = ReadString(obj, "backToMainButton", Default.BackToMainButton),
                BranchFromMessage = ReadString(obj, "branchFromMessage", Default.BranchFromMessage),
                CloseSideConversationButton = ReadString(obj, "closeSideConversationButton", Default.CloseSideConversationButton),
                SideConversationQuoteLabel = ReadString(obj, "sideConversationQuoteLabel", Default.SideConversationQuoteLabel),
                SideConversationQuotePrefix = ReadString(obj, "sideConversationQuotePrefix", Default.SideConversationQuotePrefix),
                NewConversationDialogTitle = ReadString(obj, "newConversationDialogTitle", Default.NewConversationDialogTitle),
                NewConversationProjectLabel = ReadString(obj, "newConversationProjectLabel", Default.NewConversationProjectLabel),
                NewConversationTitleLabel = ReadString(obj, "newConversationTitleLabel", Default.NewConversationTitleLabel),
                NewConversationCreateButton = ReadString(obj, "newConversationCreateButton", Default.NewConversationCreateButton),
                NewConversationCancelButton = ReadString(obj, "newConversationCancelButton", Default.NewConversationCancelButton),
                DefaultProjectName = ReadString(obj, "defaultProjectName", Default.DefaultProjectName),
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
                TaskApprovalTitleTemplate = ReadString(obj, "taskApprovalTitleTemplate", Default.TaskApprovalTitleTemplate),
                TaskApprovalSearchTitleTemplate = ReadString(obj, "taskApprovalSearchTitleTemplate", Default.TaskApprovalSearchTitleTemplate),
                TaskApprovalSummaryLabel = ReadString(obj, "taskApprovalSummaryLabel", Default.TaskApprovalSummaryLabel),
                TaskApprovalSearchQueryLabel = ReadString(obj, "taskApprovalSearchQueryLabel", Default.TaskApprovalSearchQueryLabel),
                TaskApprovalSearchQueryTemplate = ReadString(obj, "taskApprovalSearchQueryTemplate", Default.TaskApprovalSearchQueryTemplate),
                TaskApprovalWorkspaceLabel = ReadString(obj, "taskApprovalWorkspaceLabel", Default.TaskApprovalWorkspaceLabel),
                TaskApprovalAccessLabel = ReadString(obj, "taskApprovalAccessLabel", Default.TaskApprovalAccessLabel),
                TaskApprovalAccessReadOnly = ReadString(obj, "taskApprovalAccessReadOnly", Default.TaskApprovalAccessReadOnly),
                TaskApprovalAccessWebSearch = ReadString(obj, "taskApprovalAccessWebSearch", Default.TaskApprovalAccessWebSearch),
                TaskApprovalCancelButton = ReadString(obj, "taskApprovalCancelButton", Default.TaskApprovalCancelButton),
                TaskApprovalStartButton = ReadString(obj, "taskApprovalStartButton", Default.TaskApprovalStartButton),
                TaskApprovalTimeoutHint = ReadString(obj, "taskApprovalTimeoutHint", Default.TaskApprovalTimeoutHint),
                TaskCancelButton = ReadString(obj, "taskCancelButton", Default.TaskCancelButton),
                TaskProgressPreparing = ReadString(obj, "taskProgressPreparing", Default.TaskProgressPreparing),
                TaskProgressStarting = ReadString(obj, "taskProgressStarting", Default.TaskProgressStarting),
                VoiceMicButton = ReadString(obj, "voiceMicButton", Default.VoiceMicButton),
                VoiceStopButton = ReadString(obj, "voiceStopButton", Default.VoiceStopButton),
                VoiceMicTooltip = ReadString(obj, "voiceMicTooltip", Default.VoiceMicTooltip),
                VoiceStarting = ReadString(obj, "voiceStarting", Default.VoiceStarting),
                VoiceListening = ReadString(obj, "voiceListening", Default.VoiceListening),
                VoiceTranscribing = ReadString(obj, "voiceTranscribing", Default.VoiceTranscribing),
                VoiceNoSpeech = ReadString(obj, "voiceNoSpeech", Default.VoiceNoSpeech),
                VoiceNoMicrophone = ReadString(obj, "voiceNoMicrophone", Default.VoiceNoMicrophone),
                VoiceAsrMissing = ReadString(obj, "voiceAsrMissing", Default.VoiceAsrMissing),
                VoiceAsrFailed = ReadString(obj, "voiceAsrFailed", Default.VoiceAsrFailed),
                VoiceTtsUnavailable = ReadString(obj, "voiceTtsUnavailable", Default.VoiceTtsUnavailable),
                VoiceTtsNoStyle = ReadString(obj, "voiceTtsNoStyle", Default.VoiceTtsNoStyle),
                VoiceTtsFailed = ReadString(obj, "voiceTtsFailed", Default.VoiceTtsFailed),
                TaskProgressRunning = ReadString(obj, "taskProgressRunning", Default.TaskProgressRunning),
                TaskProgressReadingFileTemplate = ReadString(obj, "taskProgressReadingFileTemplate", Default.TaskProgressReadingFileTemplate),
                TaskProgressReadingFileGeneric = ReadString(obj, "taskProgressReadingFileGeneric", Default.TaskProgressReadingFileGeneric),
                TaskProgressSearchingWeb = ReadString(obj, "taskProgressSearchingWeb", Default.TaskProgressSearchingWeb),
                TaskProgressResearching = ReadString(obj, "taskProgressResearching", Default.TaskProgressResearching),
                TaskProgressDeniedOutside = ReadString(obj, "taskProgressDeniedOutside", Default.TaskProgressDeniedOutside),
                TaskStatusCompleted = ReadString(obj, "taskStatusCompleted", Default.TaskStatusCompleted),
                TaskStatusCancelled = ReadString(obj, "taskStatusCancelled", Default.TaskStatusCancelled),
                TaskStatusTimeout = ReadString(obj, "taskStatusTimeout", Default.TaskStatusTimeout),
                TaskStatusFailed = ReadString(obj, "taskStatusFailed", Default.TaskStatusFailed),
                TaskErrorCliNotFound = ReadString(obj, "taskErrorCliNotFound", Default.TaskErrorCliNotFound),
                TaskErrorNotLoggedIn = ReadString(obj, "taskErrorNotLoggedIn", Default.TaskErrorNotLoggedIn),
                TaskErrorGateUnavailable = ReadString(obj, "taskErrorGateUnavailable", Default.TaskErrorGateUnavailable),
                TaskErrorWorkspaceConflict = ReadString(obj, "taskErrorWorkspaceConflict", Default.TaskErrorWorkspaceConflict),
                TaskErrorProviderFailed = ReadString(obj, "taskErrorProviderFailed", Default.TaskErrorProviderFailed),
                TaskErrorInvalidSearchResult = ReadString(obj, "taskErrorInvalidSearchResult", Default.TaskErrorInvalidSearchResult),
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

    public string FormatTaskApprovalTitle(string personaDisplayName)
    {
        string safeName = string.IsNullOrWhiteSpace(personaDisplayName) ? SenderAssistant : personaDisplayName;
        return TaskApprovalTitleTemplate.Contains("{name}", StringComparison.Ordinal)
            ? TaskApprovalTitleTemplate.Replace("{name}", safeName, StringComparison.Ordinal)
            : TaskApprovalTitleTemplate;
    }

    public string FormatSearchApprovalTitle(string personaDisplayName)
    {
        string safeName = string.IsNullOrWhiteSpace(personaDisplayName) ? SenderAssistant : personaDisplayName;
        return TaskApprovalSearchTitleTemplate.Contains("{name}", StringComparison.Ordinal)
            ? TaskApprovalSearchTitleTemplate.Replace("{name}", safeName, StringComparison.Ordinal)
            : TaskApprovalSearchTitleTemplate;
    }

    public string FormatSearchApprovalQuery(string query)
    {
        string safeQuery = string.IsNullOrWhiteSpace(query) ? string.Empty : query.Trim();
        return TaskApprovalSearchQueryTemplate.Contains("{query}", StringComparison.Ordinal)
            ? TaskApprovalSearchQueryTemplate.Replace("{query}", safeQuery, StringComparison.Ordinal)
            : safeQuery;
    }

    public string FormatTaskReadingFile(string fileName)
    {
        string safeFile = string.IsNullOrWhiteSpace(fileName) ? string.Empty : fileName.Trim();
        if (string.IsNullOrEmpty(safeFile))
            return TaskProgressReadingFileGeneric;
        return TaskProgressReadingFileTemplate.Contains("{file}", StringComparison.Ordinal)
            ? TaskProgressReadingFileTemplate.Replace("{file}", safeFile, StringComparison.Ordinal)
            : TaskProgressReadingFileGeneric;
    }

    public static string FormatTaskElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        return $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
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
