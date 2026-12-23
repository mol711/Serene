using System.Text;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Desktop;
using Serene.Shared.Contract;

// A7 headless regression tests: §5.6 error classification & retry availability,
// B1 strings file loading & fallback, §8 status text formatting, and §5.4 read-only history loading.
static class ChatUiTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("chat strings shipped JSON loads cleanly and single-key override isolates change", Sync(ShippedStringsAndSingleKeyOverride)),
        ("chat strings falls back safely on missing, partial and corrupt files", Sync(StringsFallbacksAndStatusFormatting)),
        ("chat error formatter maps all 8 §5.6 codes with exact retry flags and custom wording", Sync(ErrorClassificationAndRetryFlags)),
        ("chat history loader reads recent alternating turns read-only from conversations.json", Sync(HistoryLoadingAndReadOnlyGuarantee)),
        ("settings store resolves personaId (absent, invalid, valid) and preserves unknown keys on SaveImagePath", Sync(SettingsPersonaIdAndPreserveUnknownKeys)),
        ("default persona provisions mogana persona.json and assistant name resolves persona.json then strings", Sync(DefaultPersonaMoganaAndAssistantDisplayName)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void Temporary(Action<string> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-chatui-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static void ShippedStringsAndSingleKeyOverride()
    {
        string shippedPath = Path.Combine(AppContext.BaseDirectory, "Strings", "Chat.ja.json");
        Check(File.Exists(shippedPath), "Shipped Strings/Chat.ja.json must be copied to output: " + shippedPath);

        // Verify every key in the shipped JSON is known and non-empty.
        string raw = File.ReadAllText(shippedPath, Encoding.UTF8);
        JObject json = JObject.Parse(raw);
        string[] expectedKeys =
        {
            "senderUser", "senderAssistant", "sendButton", "retryButton", "restartAgentButton", "openSettingsButton",
            "developerSectionTitle", "inputPlaceholder", "emptyHistoryMessage", "thinkingMessage",
            "queuedMessageBadge", "queueFullNotice",
            "statusStarting", "statusReady", "statusReconnecting", "statusVersionMismatch",
            "statusFailed", "statusStopped", "statusPersonaSwitched", "statusUsingTool",
            "toolApprovalTitleTemplate", "toolApprovalToolLabel", "toolApprovalArgumentsLabel",
            "toolApprovalArgumentsEmpty", "toolApprovalDenyButton", "toolApprovalAllowOnceButton",
            "toolApprovalTimeoutHint",
            "taskApprovalTitleTemplate", "taskApprovalSearchTitleTemplate", "taskApprovalSummaryLabel",
            "taskApprovalSearchQueryLabel", "taskApprovalSearchQueryTemplate", "taskApprovalWorkspaceLabel",
            "taskApprovalAccessLabel", "taskApprovalAccessReadOnly", "taskApprovalAccessWebSearch", "taskApprovalCancelButton",
            "taskApprovalStartButton", "taskApprovalTimeoutHint", "taskCancelButton",
            "taskProgressPreparing", "taskProgressStarting", "taskProgressRunning",
            "taskProgressReadingFileTemplate", "taskProgressReadingFileGeneric",
            "taskProgressSearchingWeb", "taskProgressResearching", "taskProgressDeniedOutside",
            "taskStatusCompleted", "taskStatusCancelled", "taskStatusTimeout", "taskStatusFailed",
            "taskErrorCliNotFound", "taskErrorNotLoggedIn", "taskErrorGateUnavailable",
            "taskErrorWorkspaceConflict", "taskErrorProviderFailed", "taskErrorInvalidSearchResult",
            "logLocationTemplate",
            "errorAuthFailed", "errorQuotaExceeded", "errorRateLimited", "errorBlockedBySafety",
            "errorTimeout", "errorNetwork", "errorProviderError", "errorSendFailed", "errorAgentUnavailable",
            "emotionJoy", "emotionSadness", "emotionAnger", "emotionSurprise", "emotionCuriosity", "emotionBoredom",
            "voiceMicButton", "voiceStopButton", "voiceMicTooltip", "voiceStarting", "voiceListening", "voiceTranscribing",
            "voiceNoSpeech", "voiceNoMicrophone", "voiceAsrMissing", "voiceAsrFailed", "voiceTtsUnavailable", "voiceTtsNoStyle", "voiceTtsFailed",
            "mainConversationTitle", "toggleSidebarButton", "minimizeWindowButton", "closeWindowButton",
            "projectsHeading", "newSideConversationButton", "backToMainButton", "branchFromMessage",
            "closeSideConversationButton", "sideConversationQuoteLabel", "sideConversationQuotePrefix",
            "newConversationDialogTitle", "newConversationProjectLabel", "newConversationTitleLabel",
            "newConversationCreateButton", "newConversationCancelButton", "defaultProjectName"
        };
        Check(json.Properties().Count() == expectedKeys.Length,
            $"Expected {expectedKeys.Length} keys in Chat.ja.json, got {json.Properties().Count()}");
        foreach (string key in expectedKeys)
        {
            JToken token = json[key];
            Check(token != null && token.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string)token),
                $"Key '{key}' missing or empty in Chat.ja.json");
        }

        var warnings = new List<string>();
        ChatStrings loaded = ChatStrings.LoadDefault(log: warnings.Add);
        Check(warnings.Count == 0, "Loading shipped Chat.ja.json should produce no warnings: " + string.Join("; ", warnings));
        Check(loaded == ChatStrings.Default, "Shipped Chat.ja.json values must match built-in defaults");

        // Changing 1 line in Chat.ja.json changes only that string and leaves all others unchanged.
        Temporary(dir =>
        {
            string customPath = Path.Combine(dir, "Chat.ja.json");
            var modified = (JObject)json.DeepClone();
            modified["sendButton"] = "おくる";
            File.WriteAllText(customPath, modified.ToString(), new UTF8Encoding(false));

            ChatStrings overridden = ChatStrings.LoadFromFile(customPath);
            Check(overridden.SendButton == "おくる");
            Check(overridden == (ChatStrings.Default with { SendButton = "おくる" }),
                "Changing sendButton must not alter any other string");
        });
    }

    static void StringsFallbacksAndStatusFormatting() => Temporary(dir =>
    {
        var logs = new List<string>();

        // Missing file -> defaults without throwing.
        ChatStrings missing = ChatStrings.LoadFromFile(Path.Combine(dir, "nonexistent.json"), logs.Add);
        Check(missing == ChatStrings.Default && logs.Count == 1);

        // Broken JSON -> defaults without throwing.
        string brokenPath = Path.Combine(dir, "broken.json");
        File.WriteAllText(brokenPath, "{not valid json", Encoding.UTF8);
        ChatStrings broken = ChatStrings.LoadFromFile(brokenPath, logs.Add);
        Check(broken == ChatStrings.Default);

        // Non-object JSON -> defaults.
        Check(ChatStrings.LoadFromJson("[1, 2, 3]") == ChatStrings.Default);

        // Partial JSON and blank values -> only non-empty string keys override.
        ChatStrings partial = ChatStrings.LoadFromJson("""
            {
              "thinkingMessage": "お返事を考えています…",
              "sendButton": "   ",
              "retryButton": null,
              "unknownFutureKey": "ignored"
            }
            """);
        Check(partial.ThinkingMessage == "お返事を考えています…");
        Check(partial.SendButton == ChatStrings.Default.SendButton);
        Check(partial.RetryButton == ChatStrings.Default.RetryButton);

        // §8 required Agent lifecycle texts & log location formatting.
        Check(ChatStrings.Default.FormatAgentStatus(AgentSessionStatus.Reconnecting) == "AI が停止しています。再起動中…");
        Check(ChatStrings.Default.FormatAgentStatus(AgentSessionStatus.Failed) == "AI を起動できません");
        Check(ChatStrings.Default.FormatAgentStatus(AgentSessionStatus.VersionMismatch) == "AI の版が合いません。");
        Check(ChatStrings.Default.FormatLogLocation(@"C:\Logs\session.log") == @"ログの場所: C:\Logs\session.log");
        Check(ChatStrings.Default.FormatPersonaSwitched("シノ") == "シノ に切り替えました");

        // §5.5 emotion labels.
        foreach (string component in new[]
        {
            EmotionComponents.Joy, EmotionComponents.Sadness, EmotionComponents.Anger,
            EmotionComponents.Surprise, EmotionComponents.Curiosity, EmotionComponents.Boredom
        })
        {
            Check(!string.IsNullOrWhiteSpace(ChatStrings.Default.GetEmotionLabel(component)), "Missing emotion label: " + component);
        }
        Check(ChatStrings.Default.GetEmotionLabel(null) == null);
        Check(ChatStrings.Default.GetEmotionLabel("unknown_emotion") == null);
    });

    static void ErrorClassificationAndRetryFlags()
    {
        ChatStrings custom = ChatStrings.Default with
        {
            ErrorAuthFailed = "CUSTOM_AUTH",
            ErrorQuotaExceeded = "CUSTOM_QUOTA",
            ErrorRateLimited = "CUSTOM_RATE",
            ErrorBlockedBySafety = "CUSTOM_SAFETY",
            ErrorTimeout = "CUSTOM_TIMEOUT",
            ErrorNetwork = "CUSTOM_NETWORK",
            ErrorProviderError = "CUSTOM_PROVIDER",
            ErrorSendFailed = "CUSTOM_SEND_FAILED",
            ErrorAgentUnavailable = "CUSTOM_UNAVAILABLE"
        };

        var cases = new (string Code, string ExpectedMessage, bool ExpectedCanRetry)[]
        {
            (ModelErrorCodes.AuthFailed, "CUSTOM_AUTH", false),
            (ModelErrorCodes.QuotaExceeded, "CUSTOM_QUOTA", false),
            (ModelErrorCodes.RateLimited, "CUSTOM_RATE", true),
            (ModelErrorCodes.BlockedBySafety, "CUSTOM_SAFETY", false),
            (ModelErrorCodes.Timeout, "CUSTOM_TIMEOUT", true),
            (ModelErrorCodes.Network, "CUSTOM_NETWORK", true),
            (ModelErrorCodes.ProviderError, "CUSTOM_PROVIDER", true),
        };

        foreach (var c in cases)
        {
            DialogueErrorPresentation p = DialogueErrorFormatter.Resolve(new ErrorPayload { Code = c.Code, Message = "raw" }, custom);
            Check(p != null, "Expected presentation for " + c.Code);
            Check(p.Code == c.Code, $"Expected code {c.Code}, got {p.Code}");
            Check(p.Message == c.ExpectedMessage, $"Expected message '{c.ExpectedMessage}', got '{p.Message}'");
            Check(p.CanRetry == c.ExpectedCanRetry, $"Retry flag mismatch for {c.Code}: expected {c.ExpectedCanRetry}, got {p.CanRetry}");
            Check(DialogueErrorFormatter.IsRetryable(c.Code) == c.ExpectedCanRetry, $"IsRetryable mismatch for {c.Code}");

            string formatted = DialogueErrorFormatter.Format(new ErrorPayload { Code = c.Code }, custom);
            Check(formatted == $"[{c.Code}] {c.ExpectedMessage}");
        }

        // cancelled must not be displayed (§5.6).
        Check(DialogueErrorFormatter.Resolve(new ErrorPayload { Code = ModelErrorCodes.Cancelled }, custom) == null);
        Check(DialogueErrorFormatter.Format(new ErrorPayload { Code = ModelErrorCodes.Cancelled }, custom) == null);
        Check(!DialogueErrorFormatter.IsRetryable(ModelErrorCodes.Cancelled));

        // Helper presentations.
        DialogueErrorPresentation timeout = DialogueErrorFormatter.ResolveTimeout(custom);
        Check(timeout.Code == ModelErrorCodes.Timeout && timeout.Message == "CUSTOM_TIMEOUT" && timeout.CanRetry);

        DialogueErrorPresentation sendFail = DialogueErrorFormatter.ResolveSendFailure(custom);
        Check(sendFail.Code == string.Empty && sendFail.Message == "CUSTOM_SEND_FAILED" && sendFail.CanRetry);

        DialogueErrorPresentation unavailable = DialogueErrorFormatter.ResolveAgentUnavailable(custom);
        Check(unavailable.Code == string.Empty && unavailable.Message == "CUSTOM_UNAVAILABLE" && !unavailable.CanRetry);

        // Unknown / empty error payload -> retryable fallback without throwing.
        DialogueErrorPresentation empty = DialogueErrorFormatter.Resolve(null, custom);
        Check(empty != null && empty.Message == "CUSTOM_SEND_FAILED" && empty.CanRetry);
    }

    static void HistoryLoadingAndReadOnlyGuarantee() => Temporary(dir =>
    {
        var personaStore = new PersonaStore(dir);

        // 1. Missing conversations.json -> empty list.
        Check(ChatHistoryLoader.LoadRecentMessages(personaStore).Count == 0);

        // 2. Corrupt conversations.json -> empty list without throwing.
        string personaDir = personaStore.EnsurePersonaDirectory();
        string convPath = Path.Combine(personaDir, "conversations.json");
        File.WriteAllText(convPath, "{corrupt json", Encoding.UTF8);
        Check(ChatHistoryLoader.LoadRecentMessages(personaStore).Count == 0);
        File.Delete(convPath);

        // 3. Real conversations.json saved by Agent Core's ConversationStore -> recent alternating messages.
        var agentStore = new ConversationStore(personaDir, PersonaStore.DefaultPersonaId);
        agentStore.SaveTurn("m-1", "main", "1つ目の発言", new DialogueReplyPayload
        {
            ConversationId = "main",
            Text = "1つ目の返事",
            Emotion = new Emotion { Dominant = EmotionComponents.Joy }
        }, 1000);
        agentStore.SaveTurn("m-other", "side", "別会話の発言", new DialogueReplyPayload
        {
            ConversationId = "side",
            Text = "別会話の返事"
        }, 1500);
        agentStore.SaveTurn("m-2", "main", "2つ目の発言", new DialogueReplyPayload
        {
            ConversationId = "main",
            Text = "2つ目の返事",
            Emotion = new Emotion { Dominant = EmotionComponents.Curiosity }
        }, 2000);
        agentStore.SaveTurn("m-3", "main", "3つ目の発言", new DialogueReplyPayload
        {
            ConversationId = "main",
            Text = "3つ目の返事",
            Emotion = new Emotion { Dominant = EmotionComponents.Boredom }
        }, 3000);

        byte[] bytesBefore = File.ReadAllBytes(convPath);

        // Default load: all 3 turns of "main" -> 6 alternating items, excluding "side".
        IReadOnlyList<ChatHistoryItem> allMain = ChatHistoryLoader.LoadRecentMessages(personaStore, conversationId: "main");
        Check(allMain.Count == 6, $"Expected 6 messages, got {allMain.Count}");
        Check(allMain[0] is { Role: ChatMessageRole.User, Text: "1つ目の発言", EmotionDominant: null });
        Check(allMain[1] is { Role: ChatMessageRole.Assistant, Text: "1つ目の返事", EmotionDominant: EmotionComponents.Joy });
        Check(allMain[2] is { Role: ChatMessageRole.User, Text: "2つ目の発言" });
        Check(allMain[3] is { Role: ChatMessageRole.Assistant, Text: "2つ目の返事", EmotionDominant: EmotionComponents.Curiosity });
        Check(allMain[4] is { Role: ChatMessageRole.User, Text: "3つ目の発言" });
        Check(allMain[5] is { Role: ChatMessageRole.Assistant, Text: "3つ目の返事", EmotionDominant: EmotionComponents.Boredom });

        // maxTurns cap: most recent 2 turns (m-2 and m-3) in chronological order.
        IReadOnlyList<ChatHistoryItem> recent2 = ChatHistoryLoader.LoadRecentMessages(personaStore, conversationId: "main", maxTurns: 2);
        Check(recent2.Count == 4);
        Check(recent2[0].Text == "2つ目の発言" && recent2[1].Text == "2つ目の返事");
        Check(recent2[2].Text == "3つ目の発言" && recent2[3].Text == "3つ目の返事");

        // Malformed entries skipped safely.
        var mixedEntries = new List<ConversationEntry>
        {
            null,
            new() { MessageId = "bad-1", ConversationId = "main", UserText = "   ", Reply = new DialogueReplyPayload { Text = "ok" } },
            new() { MessageId = "bad-2", ConversationId = "main", UserText = "hi", Reply = null },
            new() { MessageId = "ok-1", ConversationId = "main", UserText = "有効", Reply = new DialogueReplyPayload { Text = "返事" } }
        };
        IReadOnlyList<ChatHistoryItem> filtered = ChatHistoryLoader.BuildDisplayMessages(mixedEntries);
        Check(filtered.Count == 2 && filtered[0].Text == "有効" && filtered[1].Text == "返事");

        // Read-only guarantee (§5.4): conversations.json bytes must be untouched.
        byte[] bytesAfter = File.ReadAllBytes(convPath);
        Check(bytesBefore.SequenceEqual(bytesAfter), "ChatHistoryLoader must not modify conversations.json");
    });

    static void SettingsPersonaIdAndPreserveUnknownKeys() => Temporary(dir =>
    {
        var store = new SettingsStore(dir);
        string settingsPath = Path.Combine(dir, "settings.json");
        var logs = new List<string>();

        // 1. Missing settings.json -> default "mogana" without warning log.
        Check(store.LoadPersonaId(logs.Add) == PersonaStore.DefaultPersonaId);
        Check(PersonaStore.DefaultPersonaId == "mogana");
        Check(logs.Count == 0);

        // 2. settings.json without personaId -> default "mogana" without warning log.
        File.WriteAllText(settingsPath, """{"ImagePath":"C:/pictures/sample.png"}""", new UTF8Encoding(false));
        Check(store.LoadPersonaId(logs.Add) == "mogana");
        Check(logs.Count == 0);

        // 3. Valid personaId -> returned as configured.
        File.WriteAllText(settingsPath, """{"personaId":"shino"}""", new UTF8Encoding(false));
        Check(store.LoadPersonaId(logs.Add) == "shino");
        Check(logs.Count == 0);

        File.WriteAllText(settingsPath, """{"personaId":"custom-partner_01"}""", new UTF8Encoding(false));
        Check(store.LoadPersonaId(logs.Add) == "custom-partner_01");
        Check(logs.Count == 0);

        // 4. Invalid personaId values -> fallback to "mogana" and log a warning.
        string[] invalidJsons =
        {
            """{"personaId":""}""",
            """{"personaId":"   "}""",
            """{"personaId":"../escape"}""",
            """{"personaId":"a/b"}""",
            """{"personaId":"a\\b"}""",
            """{"personaId":"C:bad"}""",
            """{"personaId":"."}""",
            """{"personaId":123}""",
            "{corrupt json"
        };
        foreach (string invalidJson in invalidJsons)
        {
            logs.Clear();
            File.WriteAllText(settingsPath, invalidJson, new UTF8Encoding(false));
            Check(store.LoadPersonaId(logs.Add) == "mogana", "Invalid JSON should fall back to mogana: " + invalidJson);
            Check(logs.Count > 0, "Invalid personaId must log a warning: " + invalidJson);
        }

        // 5. SaveImagePath preserves personaId and unknown properties in settings.json.
        File.WriteAllText(settingsPath, """
            {
              "personaId": "shino",
              "unknownFlag": true,
              "nested": { "keep": "value", "count": 42 }
            }
            """, new UTF8Encoding(false));

        store.SaveImagePath("C:/pictures/テスト.png");
        Check(store.LoadImagePath() == "C:/pictures/テスト.png");
        Check(store.LoadPersonaId() == "shino", "SaveImagePath must preserve personaId");

        JObject saved = JObject.Parse(File.ReadAllText(settingsPath, Encoding.UTF8));
        Check((string)saved["ImagePath"] == "C:/pictures/テスト.png");
        Check((string)saved["personaId"] == "shino");
        Check((bool)saved["unknownFlag"] == true, "SaveImagePath must preserve unknown primitive keys");
        Check((string)saved["nested"]["keep"] == "value" && (int)saved["nested"]["count"] == 42,
            "SaveImagePath must preserve unknown nested objects");
    });

    static void DefaultPersonaMoganaAndAssistantDisplayName() => Temporary(dir =>
    {
        // 1. Default persona provisions bundled mogana/persona.json with name "もがな" and the Mogana persona description.
        var store = new PersonaStore(dir);
        string moganaDir = store.EnsurePersonaDirectory();
        Check(Path.GetFileName(moganaDir) == "mogana");
        string moganaFile = Path.Combine(moganaDir, "persona.json");
        Check(File.Exists(moganaFile), "mogana/persona.json must be provisioned");

        JObject moganaJson = JObject.Parse(File.ReadAllText(moganaFile, Encoding.UTF8));
        Check((string)moganaJson["personaId"] == "mogana");
        Check((string)moganaJson["name"] == "もがな");
        Check(((string)moganaJson["description"]).StartsWith("居場所をくれた利用者に恩返しがしたい", StringComparison.Ordinal));
        Check(moganaJson["searchTopics"] is JArray { Count: > 0 }, "mogana persona must ship searchTopics");

        // 2. Bundled shino sample still exists and provisions cleanly when selected.
        string shinoDir = store.EnsurePersonaDirectory("shino");
        JObject shinoJson = JObject.Parse(File.ReadAllText(Path.Combine(shinoDir, "persona.json"), Encoding.UTF8));
        Check((string)shinoJson["personaId"] == "shino" && (string)shinoJson["name"] == "シノ");

        // 3. Custom personaId not in bundled assets copies default mogana persona.json so team can edit it.
        string customDir = store.EnsurePersonaDirectory("luna");
        JObject lunaSeed = JObject.Parse(File.ReadAllText(Path.Combine(customDir, "persona.json"), Encoding.UTF8));
        Check((string)lunaSeed["name"] == "もがな");

        // 4. Built-in fallback (when bundled directory is empty) also uses mogana / もがな.
        string emptyBundleDir = Path.Combine(dir, "empty-bundle");
        Directory.CreateDirectory(emptyBundleDir);
        string fallbackRoot = Path.Combine(dir, "fallback-settings");
        var fallbackStore = new PersonaStore(fallbackRoot, emptyBundleDir);
        string fallbackDir = fallbackStore.EnsurePersonaDirectory();
        JObject fallbackJson = JObject.Parse(File.ReadAllText(Path.Combine(fallbackDir, "persona.json"), Encoding.UTF8));
        Check((string)fallbackJson["personaId"] == "mogana" && (string)fallbackJson["name"] == "もがな");

        // 5. Assistant display name precedence: persona.json "name" -> strings file senderAssistant.
        ChatStrings customStrings = ChatStrings.Default with { SenderAssistant = "フォールバック名" };
        Check(ChatStrings.Default.SenderAssistant == "もがな");

        // Uses persona.json name when present (even if strings file has another fallback).
        Check(store.ResolveAssistantDisplayName("mogana", customStrings) == "もがな");
        Check(store.ResolveAssistantDisplayName("shino", customStrings) == "シノ");

        File.WriteAllText(Path.Combine(customDir, "persona.json"), """{"version":1,"personaId":"luna","name":"ルナ"}""", new UTF8Encoding(false));
        Check(store.ResolveAssistantDisplayName("luna", customStrings) == "ルナ");

        // Empty / whitespace / missing "name" falls back to strings file senderAssistant.
        File.WriteAllText(Path.Combine(customDir, "persona.json"), """{"version":1,"personaId":"luna","name":"   "}""", new UTF8Encoding(false));
        Check(store.ResolveAssistantDisplayName("luna", customStrings) == "フォールバック名");

        File.WriteAllText(Path.Combine(customDir, "persona.json"), """{"version":1,"personaId":"luna"}""", new UTF8Encoding(false));
        Check(store.ResolveAssistantDisplayName("luna", customStrings) == "フォールバック名");

        // Corrupt or missing persona.json falls back to strings file senderAssistant.
        File.WriteAllText(Path.Combine(customDir, "persona.json"), "{broken", new UTF8Encoding(false));
        Check(store.ResolveAssistantDisplayName("luna", customStrings) == "フォールバック名");

        Check(store.ResolveAssistantDisplayName("not-yet-created", customStrings) == "フォールバック名");
    });
}
