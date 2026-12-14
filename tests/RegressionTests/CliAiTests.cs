#nullable enable
using System.Runtime.Versioning;
using Serene.Desktop;
using Serene.Shared.Contract;

// CLI providers (claude-cli / codex-cli / antigravity-cli): AI through a locally installed, signed-in CLI instead of an API key.
// Uses a fake ICliProcessRunner only — never starts claude, codex or agy.
[SupportedOSPlatform("windows")]
static class CliAiTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("cli claude provider passes the system prompt as a file, disables tools, removes API key variables and returns the result text", ClaudeRequestAndSuccess),
        ("cli claude provider classifies 'Not logged in' as auth_failed and the tester tells the login command", ClaudeNotLoggedIn),
        ("cli codex provider puts instructions first, runs read-only, and reads the last-message file", CodexRequestAndSuccess),
        ("cli codex provider classifies sign-in, usage-limit and unknown failures", Sync(CodexErrorClassification)),
        ("cli provider reports cli_not_found when the executable is missing, times out and cancels", MissingTimeoutAndCancel),
        ("cli multi-turn history becomes a labelled transcript; a single turn is passed as is", Sync(PromptTranscript)),
        ("cli provider ids round-trip through settings.json, have no endpoint and show the CLI default model", Sync(SettingsAndDisplay)),
        ("cli antigravity provider sends one stream-json user event in plan mode, returns the response and deletes only its own conversation", AntigravityRequestSuccessAndCleanup),
        ("cli antigravity provider classifies sign-in, quota, print timeout and unknown failures", Sync(AntigravityErrorClassification)),
        ("cli live probe (only with SERENE_CLI_LIVE=claude-cli, codex-cli or antigravity-cli) answers the real connection test", LiveProbe),
    };

    const string AgyConversationId = "59d4f620-1455-40ce-96d0-cd0ea26aa731";

    static string AgyOutput(string resultJson) =>
        "{\"event\":\"init\",\"conversation_id\":\"" + AgyConversationId + "\",\"init\":{\"permission_mode\":\"request-review\"}}\n" +
        "{\"event\":\"result\",\"result\":" + resultJson + "}\n";

    static async Task AntigravityRequestSuccessAndCleanup()
    {
        var requests = new List<CliRunRequest>();
        var runner = new FakeRunner((req, _) =>
        {
            requests.Add(req);
            return Task.FromResult(req.Arguments[0] == "conversations"
                ? new CliRunResult(0, "Deleted 1 conversation(s)", "", null)
                : new CliRunResult(0, AgyOutput("{\"conversation_id\":\"" + AgyConversationId + "\",\"status\":\"SUCCESS\",\"response\":\"{\\\"reply\\\":\\\"にゃ\\\"}\\n\"}"), "", null));
        });
        using var provider = Provider(CliAgentKind.Antigravity, runner, model: "gemini-4-neon-high");
        ModelGenerateResultPayload result = await provider.GenerateAsync(Request(timeoutMs: 45000));

        Check(result.Text == "{\"reply\":\"にゃ\"}", "agy response must be returned trimmed: " + result.Text);
        Check(requests.Count == 2, "a generate call and one cleanup call are expected");
        List<string> args = requests[0].Arguments.ToList();
        Check(args[^1] == "-p=", "print mode must take the prompt from stdin");
        Check(args[args.IndexOf("--input-format") + 1] == "stream-json" && args[args.IndexOf("--output-format") + 1] == "stream-json", "stream-json in and out");
        Check(args[args.IndexOf("--mode") + 1] == "plan", "agy must run in plan mode");
        Check(args[args.IndexOf("--print-timeout") + 1] == "45s", "print timeout follows the timeout");
        Check(args[args.IndexOf("--model") + 1] == "gemini-4-neon-high", "model must be passed");
        var line = Newtonsoft.Json.Linq.JObject.Parse(requests[0].StandardInput.Trim());
        string content = (string?)line["message"]?["content"] ?? string.Empty;
        Check((string?)line["event"] == "user" && content.IndexOf("SYSTEM-RULES", StringComparison.Ordinal) < content.IndexOf("こんにちは", StringComparison.Ordinal),
            "stdin must be one user event with the instructions before the user's words");
        Check(requests[0].RemovedEnvironmentVariables.Contains("GEMINI_API_KEY"), "Gemini key variables must be removed so the sign-in is used");
        Check(requests[1].Arguments.SequenceEqual(new[] { "conversations", "clean", "--yes", AgyConversationId }),
            "cleanup must delete exactly the conversation this call made: " + string.Join(' ', requests[1].Arguments));
    }

    static void AntigravityErrorClassification()
    {
        ModelGenerateResultPayload notSignedIn = CliModelProvider.ParseAntigravityResult(new CliRunResult(1,
            AgyOutput("{\"status\":\"ERROR\",\"response\":\"\",\"error\":\"Please sign in: run agy login\",\"finished_reason\":\"error\"}"), "", null));
        Check(notSignedIn.Error?.Code == ModelErrorCodes.AuthFailed, "agy sign-in failure must be auth_failed");
        string message = AiConnectionTester.FormatError(notSignedIn.Error!, SettingsStrings.Default, AiProviderIds.AntigravityCli);
        Check(message.Contains("agy login"), "tester message must tell 'agy login': " + message);

        ModelGenerateResultPayload quota = CliModelProvider.ParseAntigravityResult(new CliRunResult(1,
            AgyOutput("{\"status\":\"ERROR\",\"error\":\"429 RESOURCE_EXHAUSTED\",\"finished_reason\":\"error\"}"), "", null));
        Check(quota.Error?.Code == ModelErrorCodes.QuotaExceeded, "RESOURCE_EXHAUSTED must be quota_exceeded");

        ModelGenerateResultPayload cut = CliModelProvider.ParseAntigravityResult(new CliRunResult(0,
            AgyOutput("{\"status\":\"SUCCESS\",\"response\":\"{\\\"rep\",\"finished_reason\":\"print_timeout\"}"), "", null));
        Check(cut.Error?.Code == ModelErrorCodes.Timeout, "a partial answer cut by the print timeout must be timeout");

        ModelGenerateResultPayload broken = CliModelProvider.ParseAntigravityResult(new CliRunResult(2, "", "Error: something odd", null));
        Check(broken.Error?.ProviderCode == "exit_2", "no result line falls back to stderr and the exit code");

        Check(CliModelProvider.FindAntigravityConversationId("{\"event\":\"init\",\"conversation_id\":\"../../etc\"}") is null,
            "only GUID conversation ids may be passed to the cleanup command");
    }

    // Runs the real connection test through the installed CLI. Skipped unless SERENE_CLI_LIVE names a CLI provider.
    static async Task LiveProbe()
    {
        string? providerId = Environment.GetEnvironmentVariable("SERENE_CLI_LIVE");
        if (string.IsNullOrWhiteSpace(providerId)) return;
        Check(AiProviderIds.IsCli(providerId), "SERENE_CLI_LIVE must be claude-cli or codex-cli");

        var settings = new AiConnectionSettings
        {
            Provider = AiProviderIds.Normalize(providerId),
            Model = Environment.GetEnvironmentVariable("SERENE_CLI_LIVE_MODEL"),
            TimeoutSeconds = 120
        };
        AiConnectionTestResult result = await AiConnectionTester.TestAsync(settings, apiKey: null, log: Console.WriteLine);
        Console.WriteLine($"LIVE {settings.Provider}: succeeded={result.Succeeded} formatOk={result.FormatOk} elapsedMs={result.ElapsedMs} code={result.ErrorCode} providerCode={result.ProviderCode} message={result.Message}");
        Check(result.Succeeded && result.FormatOk, "live connection test must succeed with a well-formed reply");
    }

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    sealed class FakeRunner : ICliProcessRunner
    {
        private readonly Func<CliRunRequest, CancellationToken, Task<CliRunResult>> handler;
        public CliRunRequest? Last;
        public string? SystemPromptFileText;

        public FakeRunner(Func<CliRunRequest, CancellationToken, Task<CliRunResult>> handler) => this.handler = handler;

        public FakeRunner(CliRunResult result) : this((_, _) => Task.FromResult(result)) { }

        public Task<CliRunResult> RunAsync(CliRunRequest request, CancellationToken cancellationToken)
        {
            Last = request;
            int index = request.Arguments.ToList().IndexOf("--system-prompt-file");
            if (index >= 0) SystemPromptFileText = File.ReadAllText(request.Arguments[index + 1]);
            return handler(request, cancellationToken);
        }
    }

    static ModelGeneratePayload Request(int timeoutMs = 5000) => new()
    {
        Messages = new List<ModelMessage>
        {
            new() { Role = ModelRoles.System, Text = "SYSTEM-RULES" },
            new() { Role = ModelRoles.User, Text = "こんにちは" }
        },
        TimeoutMs = timeoutMs
    };

    static CliModelProvider Provider(CliAgentKind kind, ICliProcessRunner runner, string? model = null) =>
        new(kind, modelProvider: () => model, runner: runner, executableResolver: () => @"C:\fake\cli.exe");

    static async Task ClaudeRequestAndSuccess()
    {
        var runner = new FakeRunner(new CliRunResult(0,
            "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"{\\\"reply\\\":\\\"やあ\\\"}\"}",
            string.Empty, null));
        using var provider = Provider(CliAgentKind.Claude, runner, model: "haiku");
        ModelGenerateResultPayload result = await provider.GenerateAsync(Request());

        Check(result.Error is null, "success must not carry an error");
        Check(result.Text == "{\"reply\":\"やあ\"}", "result text must be returned as is: " + result.Text);
        CliRunRequest req = runner.Last!;
        List<string> args = req.Arguments.ToList();
        Check(args[0] == "-p" && args.Contains("--no-session-persistence"), "claude must run in print mode without saving the session");
        int tools = args.IndexOf("--tools");
        Check(tools >= 0 && args[tools + 1] == string.Empty, "claude must run with no tools");
        Check(args.Contains("--strict-mcp-config"), "claude must not load the user's MCP servers");
        Check(args[args.IndexOf("--model") + 1] == "haiku", "model must be passed");
        Check(runner.SystemPromptFileText == "SYSTEM-RULES", "system prompt must be written to the prompt file");
        Check(req.StandardInput == "こんにちは", "a single user turn goes to stdin as is");
        Check(req.RemovedEnvironmentVariables.Contains("ANTHROPIC_API_KEY"), "API key variables must be removed so the sign-in is used");
        Check(!Directory.Exists(req.WorkingDirectory), "the per-call work folder must be removed");
    }

    static async Task ClaudeNotLoggedIn()
    {
        var runner = new FakeRunner(new CliRunResult(1,
            "{\"type\":\"result\",\"is_error\":true,\"api_error\":\"no_credential\",\"result\":\"Not logged in · Please run /login\"}",
            string.Empty, null));
        using var provider = Provider(CliAgentKind.Claude, runner);
        ModelGenerateResultPayload result = await provider.GenerateAsync(Request());

        Check(result.Error?.Code == ModelErrorCodes.AuthFailed, "no_credential must be auth_failed");
        Check(result.Error?.ProviderCode == CliModelProvider.ProviderCodeNotLoggedIn, "providerCode must be not_logged_in");
        string message = AiConnectionTester.FormatError(result.Error!, SettingsStrings.Default, AiProviderIds.ClaudeCli);
        Check(message.Contains("claude auth login"), "tester message must tell the login command: " + message);
        Check(!runner.Last!.Arguments.Contains("--model"), "no --model when the model name is empty");
    }

    static async Task CodexRequestAndSuccess()
    {
        var runner = new FakeRunner(new CliRunResult(0, "noise", "progress", "{\"reply\":\"にゃ\"}\n"));
        using var provider = Provider(CliAgentKind.Codex, runner);
        ModelGenerateResultPayload result = await provider.GenerateAsync(Request());

        Check(result.Text == "{\"reply\":\"にゃ\"}", "codex must answer from the last-message file: " + result.Text);
        CliRunRequest req = runner.Last!;
        List<string> args = req.Arguments.ToList();
        Check(args[0] == "exec" && args[^1] == "-", "codex exec must read the prompt from stdin");
        Check(args[args.IndexOf("--sandbox") + 1] == "read-only", "codex must run in the read-only sandbox");
        Check(args.Contains("--ephemeral") && args.Contains("--skip-git-repo-check"), "codex must not keep sessions or need a git repo");
        Check(req.LastMessagePath is not null && args[args.IndexOf("-o") + 1] == req.LastMessagePath, "-o must point at the last-message file");
        Check(req.StandardInput.IndexOf("SYSTEM-RULES", StringComparison.Ordinal) < req.StandardInput.IndexOf("こんにちは", StringComparison.Ordinal),
            "instructions must come before the user's words");
        Check(req.RemovedEnvironmentVariables.Contains("OPENAI_API_KEY"), "OpenAI key variables must be removed so the ChatGPT sign-in is used");
    }

    static void CodexErrorClassification()
    {
        ModelGenerateResultPayload notLoggedIn = CliModelProvider.ParseCodexResult(new CliRunResult(1, "", "Error: Not logged in. Run `codex login`.", null));
        Check(notLoggedIn.Error?.Code == ModelErrorCodes.AuthFailed, "codex sign-in failure must be auth_failed");
        string message = AiConnectionTester.FormatError(notLoggedIn.Error!, SettingsStrings.Default, AiProviderIds.CodexCli);
        Check(message.Contains("codex login"), "tester message must tell 'codex login': " + message);

        ModelGenerateResultPayload limit = CliModelProvider.ParseCodexResult(new CliRunResult(1, "", "You've hit your usage limit.", null));
        Check(limit.Error?.Code == ModelErrorCodes.QuotaExceeded, "usage limit must be quota_exceeded");

        ModelGenerateResultPayload other = CliModelProvider.ParseCodexResult(new CliRunResult(3, "", "something odd", null));
        Check(other.Error?.Code == ModelErrorCodes.ProviderError && other.Error.ProviderCode == "exit_3", "unknown failures must be provider_error with the exit code");

        ModelGenerateResultPayload empty = CliModelProvider.ParseCodexResult(new CliRunResult(0, "", "", "  "));
        Check(empty.Error?.ProviderCode == "empty_output", "an empty last message must be empty_output");
    }

    static async Task MissingTimeoutAndCancel()
    {
        using (var missing = new CliModelProvider(CliAgentKind.Codex, runner: new FakeRunner(new CliRunResult(0, "", "", "x")), executableResolver: () => null))
        {
            ModelGenerateResultPayload result = await missing.GenerateAsync(Request());
            Check(result.Error?.ProviderCode == CliModelProvider.ProviderCodeNotFound, "missing CLI must be cli_not_found");
            string message = AiConnectionTester.FormatError(result.Error!, SettingsStrings.Default, AiProviderIds.CodexCli);
            Check(message.Contains("codex"), "message must name the CLI: " + message);
        }

        var hanging = new FakeRunner(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return new CliRunResult(0, "", "", null); });
        using (var provider = Provider(CliAgentKind.Claude, hanging))
        {
            ModelGenerateResultPayload timedOut = await provider.GenerateAsync(Request(timeoutMs: 100));
            Check(timedOut.Error?.Code == ModelErrorCodes.Timeout, "a CLI that does not answer in time must be timeout");

            using var cts = new CancellationTokenSource(50);
            ModelGenerateResultPayload cancelled = await provider.GenerateAsync(Request(timeoutMs: 5000), cts.Token);
            Check(cancelled.Error?.Code == ModelErrorCodes.Cancelled, "caller cancellation must be cancelled");
        }

        using (var badModel = Provider(CliAgentKind.Claude, new FakeRunner(new CliRunResult(0, "", "", null)), model: "haiku & calc"))
        {
            ModelGenerateResultPayload result = await badModel.GenerateAsync(Request());
            Check(result.Error?.ProviderCode == CliModelProvider.ProviderCodeInvalidModel, "model names with shell characters must be refused");
        }
    }

    static void PromptTranscript()
    {
        var messages = new List<ModelMessage>
        {
            new() { Role = ModelRoles.System, Text = "S" },
            new() { Role = ModelRoles.User, Text = "U1" },
            new() { Role = ModelRoles.Assistant, Text = "A1" },
            new() { Role = ModelRoles.User, Text = "U2" }
        };
        (string? system, string? conversation) = CliModelProvider.BuildPrompt(messages);
        Check(system == "S", "leading system text must be separated");
        Check(conversation is not null && conversation.Contains("［ユーザー］\nU1") && conversation.Contains("［あなた］\nA1") && conversation.EndsWith("［ユーザー］\nU2", StringComparison.Ordinal),
            "history must be a labelled transcript ending with the last user turn: " + conversation);

        (_, string? none) = CliModelProvider.BuildPrompt(new List<ModelMessage> { new() { Role = ModelRoles.System, Text = "only" } });
        Check(none is null, "system-only input has nothing to answer");
    }

    static void SettingsAndDisplay()
    {
        Check(AiProviderIds.IsKnown(AiProviderIds.ClaudeCli) && AiProviderIds.IsKnown(AiProviderIds.CodexCli), "CLI ids must be known");
        Check(AiProviderIds.Normalize(" Codex-CLI ") == AiProviderIds.CodexCli, "ids are normalized case-insensitively");
        Check(AiProviderIds.IsCli(AiProviderIds.ClaudeCli) && !AiProviderIds.IsCli(AiProviderIds.Gemini), "IsCli must tell CLI providers apart");

        string dir = Path.Combine(Path.GetTempPath(), "serene-cli-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new SettingsStore(dir);
            store.SaveAiSettings(new AiConnectionSettings { Provider = AiProviderIds.CodexCli, TimeoutSeconds = 90 });
            AiConnectionSettings? loaded = store.LoadAiSettings();
            Check(loaded?.Provider == AiProviderIds.CodexCli && loaded.TimeoutSeconds == 90, "codex-cli must round-trip through settings.json");
            Check(ModelProviderFactory.ResolveEffectiveEndpoint(loaded) == string.Empty, "CLI providers have no endpoint");

            ActiveAiDisplayInfo info = ModelProviderFactory.ResolveDisplayInfo(loaded);
            Check(info.ProviderDisplayName == SettingsStrings.Default.StatusAiProviderCodexCli, "display name must be the Codex CLI label");
            Check(info.ModelName == SettingsStrings.Default.StatusAiModelCliDefault, "an empty model shows as the CLI default");

            using IModelProvider provider = ModelProviderFactory.CreateFromSettings(loaded, new SecretsStore(dir));
            Check(provider is CliModelProvider, "factory must create the CLI provider");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
