using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Desktop;
using Serene.Shared.Contract;
using Serene.TaskGate;

// K2 Character Web Search regression tests (Part 1: user-requested search):
// - Contract 1.6 types (delegate_task kind/query, task.finished search/origin, invalid_search_result)
// - WebSearchResultParser pure parsing & validation (code fences, prose, summary cap, source domain/URL rules, count)
// - Gate allowlist for search (search_web only; read_file denied even inside workspace)
// - AgentTaskRunner search mode (separate search-workspace, prompt, invalid_search_result, cancel, timeout, not_logged_in)
// - PersonaKnowledgeBase.ApplySearchResult (story note + web_search ledger + 30d review_due_at + kbUpdates still blocks story)
// - End-to-end Pipe A search flow (approve, deny, invalid result, omitted kind stays T1, KB recall across reload)
// - Optional live probe when SERENE_SEARCH_LIVE=1
[SupportedOSPlatform("windows")]
static class WebSearchTests
{
    private const string SampleRedirectUrl1 = "https://vertexaisearch.cloud.google.com/grounding-api-redirect/AUZIYQE0qHdzcXMzBzSug4h67GD_iTz5YXdd8NZPntHRdy-pRXBVurLsTgDD-z80Gdj4v5fWme-_hBIjjc00_N2WohuQhd_o2bAOEZAvkOu8UN_ji96nIIWrjO8fJaQpBrwNlw==";
    private const string SampleRedirectUrl2 = "https://vertexaisearch.cloud.google.com/grounding-api-redirect/AUZIYQFS8sZCG1GMTDY8jaDmBkiyhsHNKcdMO_BgVlYVk4QGcp_G3TVS2ObK8ELbqPhcfOxKUKIdBdZS345ZNqYrB8HsFgrQ4QWbtAL0pSsiIjywj9SHpwqGCKA0b-z6h9JzjqX670eGE9iHvST5d0Ea5CS-Ww==";

    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("k2 contract 1.6 search fields round trip and omitted kind stays T1 compatible", Sync(Contract16SearchTypes)),
        ("k2 search result parser handles fences, prose, summary truncation, domain/URL validation and source count", Sync(SearchResultParserRules)),
        ("k2 search gate config allows only search_web and denies read_file even inside workspace", SearchGateAllowsOnlySearchWeb),
        ("k2 search task runner uses search-workspace and handles ok, invalid_search_result, cancel, timeout and not_logged_in", SearchTaskRunnerModes),
        ("k2 KB ApplySearchResult writes provisional evidence-reviewed story and web_search ledger while kbUpdates still blocks story", Sync(KnowledgeBaseSearchStoryStorage)),
        ("k2 end-to-end Pipe A handles search approval, KB persistence, denial, invalid result and omitted-kind task", EndToEndPipeASearchFlow),
        ("k2 idle search settings, mogana searchTopics and scheduler enforce off-default, 30m idle, 3/day cap, busy guard and topic-only queries", IdleSearchSchedulerAndSettingsRules),
        ("k2 end-to-end Pipe A auto idle search writes KB story with no approval card, no work_at and no report reply", EndToEndPipeAIdleAutoSearch),
        ("k2 live search probe (only with SERENE_SEARCH_LIVE=1) runs real agy search and saves KB story", LiveSearchProbe),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(25);
        }
    }

    static async Task TemporaryAsync(Func<string, Task> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-k2-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static void Temporary(Action<string> action) => TemporaryAsync(dir => { action(dir); return Task.CompletedTask; }).GetAwaiter().GetResult();

    static string ResolveTaskGateExe()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, TaskGateExecutableResolver.ExecutableFileName);
        Check(File.Exists(exe), "Serene.TaskGate.exe must be copied to test output folder: " + exe);
        return exe;
    }

    sealed class DummyAcpAgent : IAsyncDisposable
    {
        private readonly AnonymousPipeServerStream clientToAgentServer;
        private readonly AnonymousPipeClientStream clientToAgentClient;
        private readonly AnonymousPipeServerStream agentToClientServer;
        private readonly AnonymousPipeClientStream agentToClientClient;
        private readonly StreamReader agentIn;
        private readonly StreamWriter agentOut;
        private readonly Func<DummyAcpAgent, JObject, CancellationToken, Task> onMessage;
        private readonly CancellationTokenSource cts = new();
        private readonly Task loopTask;
        private readonly SemaphoreSlim writeGate = new(1, 1);

        public bool WasKilled { get; private set; }
        public string SimulatedStderr { get; set; } = string.Empty;
        public int? SimulatedExitCode { get; set; }

        public DummyAcpAgent(Func<DummyAcpAgent, JObject, CancellationToken, Task> onMessage)
        {
            this.onMessage = onMessage;
            clientToAgentServer = new AnonymousPipeServerStream(PipeDirection.In);
            clientToAgentClient = new AnonymousPipeClientStream(PipeDirection.Out, clientToAgentServer.GetClientHandleAsString());
            agentToClientServer = new AnonymousPipeServerStream(PipeDirection.Out);
            agentToClientClient = new AnonymousPipeClientStream(PipeDirection.In, agentToClientServer.GetClientHandleAsString());

            agentIn = new StreamReader(clientToAgentServer, Encoding.UTF8);
            agentOut = new StreamWriter(agentToClientServer, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

            Transport = new StreamAcpTransport(
                clientToAgentClient,
                agentToClientClient,
                onClose: () => { WasKilled = true; cts.Cancel(); },
                stderrProvider: () => SimulatedStderr,
                exitCodeProvider: () => SimulatedExitCode);

            loopTask = Task.Run(RunLoopAsync);
        }

        public IAcpTransport Transport { get; }

        public async Task SendAsync(JObject message)
        {
            await writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await agentOut.WriteLineAsync(message.ToString(Formatting.None)).ConfigureAwait(false);
                await agentOut.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            finally { writeGate.Release(); }
        }

        public void CloseOutput()
        {
            try { agentOut.Dispose(); } catch { }
            try { agentToClientServer.Dispose(); } catch { }
        }

        private async Task RunLoopAsync()
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    string line = await agentIn.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    JObject msg = JObject.Parse(line);
                    _ = Task.Run(() => onMessage(this, msg, cts.Token));
                }
            }
            catch { }
        }

        public async ValueTask DisposeAsync()
        {
            cts.Cancel();
            await Transport.DisposeAsync().ConfigureAwait(false);
            try { agentIn.Dispose(); } catch { }
            try { agentOut.Dispose(); } catch { }
            try { clientToAgentServer.Dispose(); } catch { }
            try { agentToClientServer.Dispose(); } catch { }
            try { await loopTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
            cts.Dispose();
            writeGate.Dispose();
        }
    }

    sealed class FakeCliRunner : ICliProcessRunner
    {
        private readonly Func<CliRunRequest, CancellationToken, Task<CliRunResult>> handler;
        public readonly ConcurrentQueue<CliRunRequest> Requests = new();

        public FakeCliRunner(Func<CliRunRequest, CancellationToken, Task<CliRunResult>> handler) => this.handler = handler;

        public Task<CliRunResult> RunAsync(CliRunRequest request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request);
            return handler(request, cancellationToken);
        }
    }

    sealed class MinimalRuntimeBridge : IRuntimeCommandBridge
    {
        public bool IsConnected { get; set; } = true;
        public StatePayload State { get; set; } = new()
        {
            Character = new CharacterState
            {
                Action = CharacterActions.Idle,
                Expression = Expressions.Neutral,
                ControlledBy = ControlledBy.None,
                ModelId = "mogana",
                ObservedAt = 100
            },
            Room = new RoomState { Id = "cozy", ObservedAt = 100 }
        };
        public readonly ConcurrentQueue<(string Verb, CharacterCommandArgs Args)> Commands = new();
        public event Action<bool> ConnectionChanged { add { } remove { } }
        public event Action<StatePayload> StateSnapshotReceived { add { } remove { } }
        public event Action<StatePayload> StateChangedReceived { add { } remove { } }
        public event Action<CommandResultPayload> CommandResultReceived;

        public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs args, string decisionId = null,
            string correlationId = null, CancellationToken cancellationToken = default, string commandId = null)
        {
            string id = commandId ?? Envelope.NewId();
            Commands.Enqueue((verb, args));
            var accepted = new CommandResultPayload { CommandId = id, Status = ResultStatus.Accepted };
            var completed = new CommandResultPayload { CommandId = id, Status = ResultStatus.Completed };
            CommandResultReceived?.Invoke(accepted);
            CommandResultReceived?.Invoke(completed);
            return Task.FromResult(accepted);
        }

        public Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    sealed class ScriptedModelProvider : IModelProvider
    {
        private readonly Func<ModelGeneratePayload, int, string> respond;
        public int CallCount;
        public readonly ConcurrentQueue<IReadOnlyList<ModelMessage>> SeenMessages = new();

        public ScriptedModelProvider(Func<ModelGeneratePayload, int, string> respond) => this.respond = respond;

        public Task<ModelGenerateResultPayload> GenerateAsync(ModelGeneratePayload request, CancellationToken cancellationToken = default)
        {
            int n = Interlocked.Increment(ref CallCount);
            SeenMessages.Enqueue(request.Messages.ToList());
            return Task.FromResult(new ModelGenerateResultPayload { Text = respond(request, n) });
        }

        public void Dispose() { }
    }

    static string ReplyJson(string reply, string intentName = IntentNames.Express, string summary = null, string kind = null, string query = null)
    {
        var intent = new JObject { ["name"] = intentName };
        if (summary != null) intent["summary"] = summary;
        if (kind != null) intent["kind"] = kind;
        if (query != null) intent["query"] = query;
        return new JObject
        {
            ["reply"] = reply,
            ["emotion"] = new JObject
            {
                ["components"] = new JObject
                {
                    [EmotionComponents.Joy] = 0.8,
                    [EmotionComponents.Sadness] = 0.0,
                    [EmotionComponents.Anger] = 0.0,
                    [EmotionComponents.Surprise] = 0.1,
                    [EmotionComponents.Curiosity] = 0.6,
                    [EmotionComponents.Boredom] = 0.0
                },
                ["dominant"] = EmotionComponents.Joy,
                ["mood"] = new JObject { ["valence"] = 0.5, ["arousal"] = 0.5 }
            },
            ["intent"] = intent
        }.ToString(Formatting.None);
    }

    static void Contract16SearchTypes()
    {
        Check(ContractVersion.Major == 1 && ContractVersion.Minor == 10 && ContractVersion.Current == "1.10");
        Check(TaskKinds.IsKnown(TaskKinds.Task) && TaskKinds.IsKnown(TaskKinds.Search) && !TaskKinds.IsKnown("other"));
        Check(SearchOrigins.IsKnown(SearchOrigins.User) && SearchOrigins.IsKnown(SearchOrigins.Auto) && !SearchOrigins.IsKnown("other"));
        Check(TaskFailureReasons.InvalidSearchResult == "invalid_search_result");

        // Round-trip delegate_task with kind=search & query.
        var intentEnv = Envelope.Create(
            MessageKind.Command,
            MessageTypes.ActionIntent,
            MessageSource.Agent,
            1,
            new ActionIntentPayload
            {
                DecisionId = "d-search-1",
                ExpiresAt = 1796371213500,
                Intent = new ActionIntent
                {
                    Name = IntentNames.DelegateTask,
                    Summary = "香時計の仕組みを調べる",
                    Workspace = TaskWorkspaces.Default,
                    Kind = TaskKinds.Search,
                    Query = "香時計 仕組み"
                }
            },
            "c-k2");
        ActionIntentPayload readIntent = ContractJson.Decode(ContractJson.Encode(intentEnv)).ReadPayload<ActionIntentPayload>();
        Check(readIntent.Intent.Kind == TaskKinds.Search && readIntent.Intent.Query == "香時計 仕組み");

        // Round-trip task.finished with search payload.
        var finishedEnv = Envelope.Create(
            MessageKind.Event,
            MessageTypes.TaskFinished,
            MessageSource.System,
            2,
            new TaskFinishedPayload
            {
                TaskId = "t-search-1",
                Status = TaskFinishedStatus.Completed,
                Text = "香時計の要約",
                Search = new TaskSearchResult
                {
                    Query = "香時計 仕組み",
                    Summary = "お香が燃える速さで時刻を測る道具。",
                    Origin = SearchOrigins.User,
                    Sources = new List<TaskSearchSource>
                    {
                        new() { Label = "city.ome.tokyo.jp", Url = SampleRedirectUrl1 }
                    }
                }
            },
            "c-k2");
        TaskFinishedPayload readFinished = ContractJson.Decode(ContractJson.Encode(finishedEnv)).ReadPayload<TaskFinishedPayload>();
        Check(readFinished.Search != null &&
              readFinished.Search.Query == "香時計 仕組み" &&
              readFinished.Search.Origin == SearchOrigins.User &&
              readFinished.Search.Sources.Count == 1 &&
              readFinished.Search.Sources[0].Label == "city.ome.tokyo.jp" &&
              readFinished.Search.Sources[0].Url == SampleRedirectUrl1);

        // PermissionManager checks kind & query rules.
        var pm = new PermissionManager(clock: () => 1000, isTaskEnabled: () => true, isTaskRunning: () => false);
        ActionIntentPayload MakeIntent(string id, ActionIntent intent) => new()
        {
            DecisionId = id,
            ExpiresAt = 5000,
            Intent = intent
        };

        // Omitted kind behaves identically to T1.
        Check(pm.Evaluate(MakeIntent("d-1", new ActionIntent { Name = IntentNames.DelegateTask, Summary = "ファイルを読む" }), null).Outcome == PermissionOutcome.Allowed);
        // Search with valid query allowed.
        Check(pm.Evaluate(MakeIntent("d-2", new ActionIntent { Name = IntentNames.DelegateTask, Summary = "検索", Kind = TaskKinds.Search, Query = "香時計" }), null).Outcome == PermissionOutcome.Allowed);
        // Search missing query rejected.
        Check(pm.Evaluate(MakeIntent("d-3", new ActionIntent { Name = IntentNames.DelegateTask, Summary = "検索", Kind = TaskKinds.Search }), null).Outcome == PermissionOutcome.Rejected);
        // Search query > 100 chars rejected.
        Check(pm.Evaluate(MakeIntent("d-4", new ActionIntent { Name = IntentNames.DelegateTask, Summary = "検索", Kind = TaskKinds.Search, Query = new string('あ', 101) }), null).Outcome == PermissionOutcome.Rejected);
        // Unknown kind rejected.
        Check(pm.Evaluate(MakeIntent("d-5", new ActionIntent { Name = IntentNames.DelegateTask, Summary = "不明", Kind = "shell" }), null).Outcome == PermissionOutcome.Rejected);

        // DialogueOutputSchema exposes optional kind & query on intent.
        JObject schema = DialogueOutputSchema.CreateSchema();
        JObject intentProps = (JObject)schema["properties"]!["intent"]!["properties"]!;
        Check(intentProps["kind"] != null && intentProps["query"] != null);
    }

    static void SearchResultParserRules()
    {
        // Prompt delimits query as data and instructs single search_web call + JSON only.
        string prompt = WebSearchResultParser.BuildSearchPrompt("香時計 仕組み");
        Check(prompt.Contains("search_web") && prompt.Contains("1回だけ") && prompt.Contains("---\n香時計 仕組み\n---".Replace("\n", Environment.NewLine)));
        Check(prompt.Contains(WebSearchResultParser.RequiredRedirectUrlPrefix));

        // 1. Clean JSON parses.
        string cleanJson = new JObject
        {
            ["summary"] = "お香が燃える速さで時間を測る時計だよ。",
            ["sources"] = new JArray
            {
                new JObject { ["label"] = "city.ome.tokyo.jp", ["url"] = SampleRedirectUrl1 }
            }
        }.ToString(Formatting.None);
        Check(WebSearchResultParser.TryParse(cleanJson, "香時計 仕組み", SearchOrigins.User, out TaskSearchResult r1, out string err1), "clean JSON failed: " + err1);
        Check(r1.Summary == "お香が燃える速さで時間を測る時計だよ。" && r1.Sources.Count == 1 && r1.Origin == SearchOrigins.User);

        // 2. Code fence + surrounding prose stripped cleanly.
        string fencedWithProse = "調べました！以下が結果です。\n```json\n" + cleanJson + "\n```\n以上です。";
        Check(WebSearchResultParser.TryParse(fencedWithProse, "香時計", SearchOrigins.Auto, out TaskSearchResult r2, out string err2), "fenced JSON failed: " + err2);
        Check(r2.Origin == SearchOrigins.Auto && r2.Sources[0].Label == "city.ome.tokyo.jp");

        // 3. Raw JSON with surrounding prose stripped cleanly (including braces inside summary string).
        string proseWrapped = "結果はこちら: {\"summary\":\"式は {香} の通り。\",\"sources\":[{\"label\":\"baikundo.co.jp\",\"url\":\"" + SampleRedirectUrl1 + "\"}]} です。";
        Check(WebSearchResultParser.TryParse(proseWrapped, "香時計", SearchOrigins.User, out TaskSearchResult r3, out string err3), "prose JSON failed: " + err3);
        Check(r3.Summary == "式は {香} の通り。");

        // 4. Summary > 600 chars is truncated to 600 chars.
        string longSummaryJson = new JObject
        {
            ["summary"] = new string('香', 750),
            ["sources"] = new JArray { new JObject { ["label"] = "tcmit.org", ["url"] = SampleRedirectUrl1 } }
        }.ToString(Formatting.None);
        Check(WebSearchResultParser.TryParse(longSummaryJson, "香時計", SearchOrigins.User, out TaskSearchResult r4, out _));
        Check(r4.Summary.Length == WebSearchResultParser.MaxSummaryLength);

        // 5. Invalid sources dropped while valid ones survive; >9 valid sources capped at 9.
        var mixedSources = new JArray
        {
            new JObject { ["label"] = "UPPERCASE.COM", ["url"] = SampleRedirectUrl1 }, // invalid uppercase domain
            new JObject { ["label"] = "nodot", ["url"] = SampleRedirectUrl1 }, // invalid no dot
            new JObject { ["label"] = "-bad.example.com", ["url"] = SampleRedirectUrl1 }, // invalid leading hyphen
            new JObject { ["label"] = new string('a', 250) + ".com", ["url"] = SampleRedirectUrl1 }, // >253 chars
            new JObject { ["label"] = "example.com", ["url"] = "https://example.com/direct" }, // wrong redirect prefix
            new JObject { ["label"] = "example.com", ["url"] = WebSearchResultParser.RequiredRedirectUrlPrefix }, // empty redirect token
            new JObject { ["label"] = "example.com", ["url"] = WebSearchResultParser.RequiredRedirectUrlPrefix + "..." }, // placeholder copied from the prompt example
            new JObject { ["label"] = "example.com", ["url"] = WebSearchResultParser.RequiredRedirectUrlPrefix + "AUZIYQ/../../evil?x=1&y=2" }, // path or query characters
            new JObject { ["label"] = "example.com", ["url"] = WebSearchResultParser.RequiredRedirectUrlPrefix + new string('x', 2050) }, // >2048 chars
        };
        for (int i = 1; i <= 11; i++)
        {
            mixedSources.Add(new JObject
            {
                ["label"] = $"site-{i}.example.jp",
                ["url"] = WebSearchResultParser.RequiredRedirectUrlPrefix + "TOKEN_" + i + "_AbCdEfGhIjKlMnOpQrSt"
            });
        }
        string mixedJson = new JObject { ["summary"] = "有効な要約", ["sources"] = mixedSources }.ToString(Formatting.None);
        Check(WebSearchResultParser.TryParse(mixedJson, "香時計", SearchOrigins.User, out TaskSearchResult r5, out string err5), "mixed sources failed: " + err5);
        Check(r5.Sources.Count == WebSearchResultParser.MaxSources, $"Expected 9 sources, got {r5.Sources.Count}");
        Check(r5.Sources[0].Label == "site-1.example.jp" && r5.Sources[8].Label == "site-9.example.jp");

        // 6. Rejections: empty summary, 0 valid sources, multiple JSON objects, plain text, empty text.
        Check(!WebSearchResultParser.TryParse("", "香時計", SearchOrigins.User, out _, out _), "empty must fail");
        Check(!WebSearchResultParser.TryParse("JSON ではない普通の文章です。", "香時計", SearchOrigins.User, out _, out _), "prose only must fail");
        Check(!WebSearchResultParser.TryParse(cleanJson + "\n" + cleanJson, "香時計", SearchOrigins.User, out _, out _), "two JSON objects must fail");
        Check(!WebSearchResultParser.TryParse("""{"summary":"   ","sources":[{"label":"a.jp","url":"https://vertexaisearch.cloud.google.com/grounding-api-redirect/abc"}]}""",
            "香時計", SearchOrigins.User, out _, out _), "blank summary must fail");
        Check(!WebSearchResultParser.TryParse("""{"summary":"ok","sources":[{"label":"example.com","url":"https://example.com/not-redirect"}]}""",
            "香時計", SearchOrigins.User, out _, out _), "0 valid sources must fail");
    }

    static Task SearchGateAllowsOnlySearchWeb() => TemporaryAsync(async dir =>
    {
        string searchWs = Path.Combine(dir, "search-workspace");
        Directory.CreateDirectory(searchWs);
        string insideFile = Path.Combine(searchWs, "inside.txt");
        File.WriteAllText(insideFile, "secret", new UTF8Encoding(false));

        string gateExe = ResolveTaskGateExe();
        string agentsDir = Path.Combine(searchWs, ".agents");
        string logPath = Path.Combine(dir, "tasks", "t-search-gate", "gate.log");
        AgentTaskRunner.WriteGateConfiguration(agentsDir, gateExe, searchWs, logPath, AgentTaskRunner.SearchOnlyAllowedGateTools);

        // Verify serene-gate.json lists only search_web.
        JObject gateJson = JObject.Parse(File.ReadAllText(Path.Combine(agentsDir, "serene-gate.json"), Encoding.UTF8));
        List<string> allowed = gateJson["allowedTools"]!.Select(t => (string)t).ToList();
        Check(allowed.Count == 1 && allowed[0] == "search_web", "serene-gate.json must allow only search_web");

        string ToolPayload(string name, JObject args) => new JObject
        {
            ["toolCall"] = new JObject { ["name"] = name, ["args"] = args },
            ["cwd"] = searchWs
        }.ToString(Formatting.None);

        var cfg = TaskGateEvaluator.TryParseConfig(gateJson.ToString());
        Check(cfg != null);

        // Pure evaluator: search_web allowed; read_file (even inside workspace!), invoke_subagent, send_message, write_file, run_command denied.
        Check(TaskGateEvaluator.Evaluate(ToolPayload("search_web", new JObject { ["query"] = "香時計" }), cfg).Decision.Decision == "allow");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = insideFile }), cfg).Decision.Decision == "deny", "read_file inside search-workspace must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("invoke_subagent", new JObject { ["Prompt"] = "x" }), cfg).Decision.Decision == "deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("send_message", new JObject { ["Message"] = "x" }), cfg).Decision.Decision == "deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("write_file", new JObject { ["Path"] = insideFile }), cfg).Decision.Decision == "deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("run_command", new JObject { ["CommandLine"] = "dir" }), cfg).Decision.Decision == "deny");

        // Real Serene.TaskGate.exe matches evaluator.
        var proc = new CliProcessRunner();
        CliRunResult allowSearch = await proc.RunAsync(new CliRunRequest(
            gateExe, new[] { searchWs }, ToolPayload("search_web", new JObject { ["query"] = "香時計" }), searchWs, Array.Empty<string>(), null), CancellationToken.None);
        Check(allowSearch.ExitCode == 0 && (string)JObject.Parse(allowSearch.StandardOutput.Trim())["decision"] == "allow", "real exe must allow search_web");

        CliRunResult denyRead = await proc.RunAsync(new CliRunRequest(
            gateExe, new[] { searchWs }, ToolPayload("read_file", new JObject { ["Path"] = insideFile }), searchWs, Array.Empty<string>(), null), CancellationToken.None);
        Check(denyRead.ExitCode == 0 && (string)JObject.Parse(denyRead.StandardOutput.Trim())["decision"] == "deny", "real exe must deny read_file");
    });

    static Task SearchTaskRunnerModes() => TemporaryAsync(async dir =>
    {
        string gateExe = ResolveTaskGateExe();

        // 1. Happy path: uses search-workspace, builds search prompt, parses valid JSON, cleans up.
        {
            string caseDir = Path.Combine(dir, "case-ok");
            Directory.CreateDirectory(Path.Combine(caseDir, "workspace"));
            File.WriteAllText(Path.Combine(caseDir, "workspace", "private-user-file.txt"), "do not list in search prompt");

            string capturedCwd = null;
            string capturedPrompt = null;
            string sessionId = "11111111-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
            string validSearchReply = "```json\n" + new JObject
            {
                ["summary"] = "香時計はお香の燃える速さで時を測る伝統的な道具です。",
                ["sources"] = new JArray
                {
                    new JObject { ["label"] = "city.ome.tokyo.jp", ["url"] = SampleRedirectUrl1 },
                    new JObject { ["label"] = "baikundo.co.jp", ["url"] = SampleRedirectUrl2 }
                }
            }.ToString(Formatting.None) + "\n```";

            await using var dummy = new DummyAcpAgent(async (agent, msg, ct) =>
            {
                string m = (string)msg["method"];
                if (m == "initialize")
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["protocolVersion"] = 1 } });
                else if (m == "session/new")
                {
                    capturedCwd = (string)msg["params"]?["cwd"];
                    // Verify gate config inside search-workspace while running.
                    string gateCfgPath = Path.Combine(capturedCwd!, ".agents", "serene-gate.json");
                    Check(File.Exists(gateCfgPath), "serene-gate.json must exist in search-workspace during run");
                    JObject gateCfg = JObject.Parse(File.ReadAllText(gateCfgPath, Encoding.UTF8));
                    List<string> tools = gateCfg["allowedTools"]!.Select(t => (string)t).ToList();
                    Check(tools.Count == 1 && tools[0] == "search_web", "search runner gate must allow only search_web");
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["sessionId"] = sessionId } });
                }
                else if (m == "session/prompt")
                {
                    capturedPrompt = (string)msg["params"]?["prompt"]?[0]?["text"];
                    await agent.SendAsync(new JObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["method"] = "session/update",
                        ["params"] = new JObject
                        {
                            ["update"] = new JObject
                            {
                                ["sessionUpdate"] = "agent_message_chunk",
                                ["content"] = new JObject { ["type"] = "text", ["text"] = validSearchReply }
                            }
                        }
                    });
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["stopReason"] = "end_turn" } });
                }
            });

            var cliRunner = new FakeCliRunner((req, ct) =>
                string.Equals(req.FileName, gateExe, StringComparison.OrdinalIgnoreCase)
                    ? new CliProcessRunner().RunAsync(req, ct)
                    : Task.FromResult(new CliRunResult(0, "Deleted", "", null)));

            var runner = new AgentTaskRunner(
                () => new TaskSettings { Enabled = true },
                caseDir,
                processRunner: cliRunner,
                agyExecutableResolver: () => @"C:\fake\agy.exe",
                gateExecutableResolver: () => gateExe,
                acpTransportFactory: (_, _, _) => Task.FromResult(dummy.Transport));

            AgentTaskRunResult res = await runner.RunAsync(
                "search-ok-1",
                "香時計について調べる",
                CancellationToken.None,
                kind: TaskKinds.Search,
                query: "香時計 仕組み",
                origin: SearchOrigins.User);

            string expectedSearchWs = TaskSettings.GetDefaultSearchWorkspacePath(caseDir);
            Check(res.Status == TaskFinishedStatus.Completed && res.Search != null, "search must succeed: " + res.Status + "/" + res.Reason);
            Check(string.Equals(capturedCwd, expectedSearchWs, StringComparison.OrdinalIgnoreCase), "must use search-workspace, got " + capturedCwd);
            Check(capturedPrompt.Contains("香時計 仕組み") && !capturedPrompt.Contains("private-user-file.txt"), "search prompt must not list user workspace files");
            Check(res.Search.Sources.Count == 2 && res.Search.Origin == SearchOrigins.User);
            Check(!Directory.Exists(Path.Combine(expectedSearchWs, ".agents")) && !Directory.Exists(Path.Combine(expectedSearchWs, ".git")));
            Check(cliRunner.Requests.Any(r => r.Arguments.Count == 4 && r.Arguments[0] == "conversations" && r.Arguments[3] == sessionId), "must clean up ACP conversation");
        }

        // 2. Invalid search result (non-JSON prose) -> failed + invalid_search_result.
        {
            string caseDir = Path.Combine(dir, "case-invalid");
            await using var dummy = new DummyAcpAgent(async (agent, msg, ct) =>
            {
                string m = (string)msg["method"];
                if (m == "initialize")
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["protocolVersion"] = 1 } });
                else if (m == "session/new")
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["sessionId"] = "22222222-aaaa-aaaa-aaaa-aaaaaaaaaaaa" } });
                else if (m == "session/prompt")
                {
                    await agent.SendAsync(new JObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["method"] = "session/update",
                        ["params"] = new JObject
                        {
                            ["update"] = new JObject
                            {
                                ["sessionUpdate"] = "agent_message_chunk",
                                ["content"] = new JObject { ["type"] = "text", ["text"] = "ごめん、JSON じゃなくて文章で返しちゃった。" }
                            }
                        }
                    });
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["stopReason"] = "end_turn" } });
                }
            });

            var cliRunner = new FakeCliRunner((req, ct) =>
                string.Equals(req.FileName, gateExe, StringComparison.OrdinalIgnoreCase)
                    ? new CliProcessRunner().RunAsync(req, ct)
                    : Task.FromResult(new CliRunResult(0, "", "", null)));

            var runner = new AgentTaskRunner(
                () => new TaskSettings { Enabled = true },
                caseDir,
                processRunner: cliRunner,
                agyExecutableResolver: () => @"C:\fake\agy.exe",
                gateExecutableResolver: () => gateExe,
                acpTransportFactory: (_, _, _) => Task.FromResult(dummy.Transport));

            AgentTaskRunResult res = await runner.RunAsync("search-bad-1", "検索", CancellationToken.None, kind: TaskKinds.Search, query: "香時計");
            Check(res.Status == TaskFinishedStatus.Failed && res.Reason == TaskFailureReasons.InvalidSearchResult && res.Search == null);
        }

        // 3. Cancel & Timeout & NotLoggedIn.
        {
            string caseDir = Path.Combine(dir, "case-timeout");
            await using var dummy = new DummyAcpAgent(async (agent, msg, ct) =>
            {
                string m = (string)msg["method"];
                if (m == "initialize")
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["protocolVersion"] = 1 } });
                else if (m == "session/new")
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["sessionId"] = "33333333-aaaa-aaaa-aaaa-aaaaaaaaaaaa" } });
            });

            var cliRunner = new FakeCliRunner((req, ct) =>
                string.Equals(req.FileName, gateExe, StringComparison.OrdinalIgnoreCase)
                    ? new CliProcessRunner().RunAsync(req, ct)
                    : Task.FromResult(new CliRunResult(0, "", "", null)));

            var runner = new AgentTaskRunner(
                () => new TaskSettings { Enabled = true },
                caseDir,
                processRunner: cliRunner,
                agyExecutableResolver: () => @"C:\fake\agy.exe",
                gateExecutableResolver: () => gateExe,
                acpTransportFactory: (_, _, _) => Task.FromResult(dummy.Transport),
                taskTimeout: TimeSpan.FromMilliseconds(200),
                cancelGracePeriod: TimeSpan.FromMilliseconds(150));

            AgentTaskRunResult res = await runner.RunAsync("search-to-1", "検索", CancellationToken.None, kind: TaskKinds.Search, query: "香時計");
            Check(res.Status == TaskFinishedStatus.Timeout && dummy.WasKilled);
        }

        {
            string caseDir = Path.Combine(dir, "case-auth");
            await using var dummy = new DummyAcpAgent(async (agent, msg, ct) =>
            {
                string m = (string)msg["method"];
                if (m == "initialize")
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["protocolVersion"] = 1 } });
                else if (m == "session/new")
                {
                    agent.SimulatedStderr = "Please login first (unauthenticated)";
                    agent.SimulatedExitCode = 1;
                    agent.CloseOutput();
                }
            });

            var cliRunner = new FakeCliRunner((req, ct) =>
                string.Equals(req.FileName, gateExe, StringComparison.OrdinalIgnoreCase)
                    ? new CliProcessRunner().RunAsync(req, ct)
                    : Task.FromResult(new CliRunResult(0, "", "", null)));

            var runner = new AgentTaskRunner(
                () => new TaskSettings { Enabled = true },
                caseDir,
                processRunner: cliRunner,
                agyExecutableResolver: () => @"C:\fake\agy.exe",
                gateExecutableResolver: () => gateExe,
                acpTransportFactory: (_, _, _) => Task.FromResult(dummy.Transport));

            AgentTaskRunResult res = await runner.RunAsync("search-auth-1", "検索", CancellationToken.None, kind: TaskKinds.Search, query: "香時計");
            Check(res.Status == TaskFinishedStatus.Failed && res.Reason == TaskFailureReasons.NotLoggedIn);
        }
    });

    static void KnowledgeBaseSearchStoryStorage() => Temporary(dir =>
    {
        var now = new DateTimeOffset(2026, 12, 14, 19, 30, 0, TimeSpan.FromHours(9));
        var kb = PersonaKnowledgeBase.Load(dir, () => now);

        // AI kbUpdates still cannot create story notes.
        int blocked = kb.ApplyUpdates(new[] { new KbUpdate("story", Text: "作り話") }, "msg-1", "調べて");
        Check(blocked == 0 && kb.GetSnapshot().IsEmpty);

        // ApplySearchResult writes story note + web_search ledger entries.
        var search = new TaskSearchResult
        {
            Query = "香時計 仕組み",
            Summary = "お香が燃える速さが一定であることを利用して時間を測る伝統的な道具です。",
            Origin = SearchOrigins.User,
            Sources = new List<TaskSearchSource>
            {
                new() { Label = "city.ome.tokyo.jp", Url = SampleRedirectUrl1 },
                new() { Label = "baikundo.co.jp", Url = SampleRedirectUrl2 }
            }
        };

        string noteId = kb.ApplySearchResult(search);
        Check(noteId == "story-20261214-0001", "unexpected noteId: " + noteId);
        Check(File.Exists(Path.Combine(kb.NotesDirectory, noteId + ".md")));
        Check(File.Exists(kb.SourcesPath));

        // Reload from disk and verify every K2 front matter + ledger requirement.
        var reloaded = PersonaKnowledgeBase.Load(dir, () => now);
        KbSnapshot snap = reloaded.GetSnapshot();
        Check(snap.Notes.Count == 1);
        KbNote note = snap.Notes[0];
        Check(note.Kind == KbKinds.Story);
        Check(note.Status == KbStatuses.Provisional, "story status must be 暫定採用");
        Check(note.VerificationStatus == KbVerificationStatuses.EvidenceReviewed, "story verification must be 根拠確認済み");
        Check(note.CreatedAt == "2026-12-14" && note.UpdatedAt == "2026-12-14" && note.EvidenceReviewedAt == "2026-12-14");
        Check(note.LastVerifiedAt == null, "story must never be 対象確認済み (last_verified_at must be null)");
        Check(note.ReviewDueAt == "2027-01-13", "review_due_at must be 30 days later, got " + note.ReviewDueAt);
        Check(note.Sources.Count == 2);
        Check(note.Body.Contains("city.ome.tokyo.jp") && note.Body.Contains("baikundo.co.jp"));

        JObject sourcesJson = JObject.Parse(File.ReadAllText(kb.SourcesPath, Encoding.UTF8));
        JArray sourcesArr = (JArray)sourcesJson["sources"]!;
        Check(sourcesArr.Count == 2);
        Check((string)sourcesArr[0]!["type"] == KbSourceTypes.WebSearch &&
              (string)sourcesArr[0]!["title"] == "city.ome.tokyo.jp" &&
              (string)sourcesArr[0]!["url"] == SampleRedirectUrl1 &&
              (string)sourcesArr[0]!["query"] == "香時計 仕組み");

        // Appears in prompt today, excluded after 30 days.
        string promptToday = KnowledgeBaseValidator.FormatPromptSection(snap, new DateOnly(2026, 12, 14));
        Check(promptToday != null && promptToday.Contains("調べた話") && promptToday.Contains("city.ome.tokyo.jp") && promptToday.Contains("確かではない"));
        string promptExpired = KnowledgeBaseValidator.FormatPromptSection(snap, new DateOnly(2027, 1, 14));
        Check(promptExpired == null, "expired story must not appear in prompt");
    });

    static Task EndToEndPipeASearchFlow() => TemporaryAsync(async dir =>
    {
        string gateExe = ResolveTaskGateExe();
        string nextAcpResponse = null;
        string lastCapturedCwd = null;
        var createdAgents = new ConcurrentBag<DummyAcpAgent>();

        Task<IAcpTransport> CreateDummyTransportAsync(string exe, string ws, CancellationToken ct)
        {
            var dummy = new DummyAcpAgent(async (agent, msg, agentCt) =>
            {
                string m = (string)msg["method"];
                if (m == "initialize")
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["protocolVersion"] = 1 } });
                else if (m == "session/new")
                {
                    lastCapturedCwd = (string)msg["params"]?["cwd"];
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["sessionId"] = Guid.NewGuid().ToString() } });
                }
                else if (m == "session/prompt")
                {
                    await agent.SendAsync(new JObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["method"] = "session/update",
                        ["params"] = new JObject
                        {
                            ["update"] = new JObject
                            {
                                ["sessionUpdate"] = "agent_message_chunk",
                                ["content"] = new JObject { ["type"] = "text", ["text"] = nextAcpResponse ?? "" }
                            }
                        }
                    });
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["stopReason"] = "end_turn" } });
                }
            });
            createdAgents.Add(dummy);
            return Task.FromResult(dummy.Transport);
        }

        var cliRunner = new FakeCliRunner((req, ct) =>
            string.Equals(req.FileName, gateExe, StringComparison.OrdinalIgnoreCase)
                ? new CliProcessRunner().RunAsync(req, ct)
                : Task.FromResult(new CliRunResult(0, "", "", null)));

        var runner = new AgentTaskRunner(
            () => new TaskSettings { Enabled = true },
            dir,
            processRunner: cliRunner,
            agyExecutableResolver: () => @"C:\fake\agy.exe",
            gateExecutableResolver: () => gateExe,
            acpTransportFactory: CreateDummyTransportAsync);

        using var taskManager = new AgentTaskManager(runner, () => new TaskSettings { Enabled = true });
        var approvalCards = new ConcurrentQueue<AgentTaskApprovalCardRequest>();
        bool approveNext = true;
        taskManager.TaskApprovalRequested += card =>
        {
            approvalCards.Enqueue(card);
            taskManager.CompleteTaskApproval(card.RequestId, approved: approveNext);
        };

        var scriptedProvider = new ScriptedModelProvider((req, n) => n switch
        {
            1 => ReplyJson("調べてくるね！", IntentNames.DelegateTask, summary: "香時計の仕組みを調べる", kind: TaskKinds.Search, query: "香時計 仕組み"),
            2 => ReplyJson("調べてくるね。", IntentNames.DelegateTask, summary: "お香を調べる", kind: TaskKinds.Search, query: "お香 歴史"),
            3 => ReplyJson("了解、調べなかったよ。", IntentNames.Express),
            4 => ReplyJson("調べてみるね。", IntentNames.DelegateTask, summary: "壊れた検索テスト", kind: TaskKinds.Search, query: "短歌"),
            5 => ReplyJson("作業するね。", IntentNames.DelegateTask, summary: "ワークスペース確認"), // omitted kind -> T1 task
            _ => ReplyJson("最近の面白い話だよ！", IntentNames.Express)
        });

        var bridge = new MinimalRuntimeBridge();
        var personaStore = new PersonaStore(dir);
        using var coordinator = new AgentCoordinator(
            bridge,
            new PermissionManager(isTaskEnabled: () => true, isTaskRunning: () => taskManager.IsTaskBusy),
            personaStore,
            modelProvider: scriptedProvider,
            agentTaskHost: taskManager);

        var reports = new ConcurrentQueue<DialogueReplyPayload>();
        coordinator.TaskReportReceived += (reply, _) => reports.Enqueue(reply);

        var fixedNow = new DateTimeOffset(2026, 12, 14, 20, 0, 0, TimeSpan.FromHours(9));
        var host = new AgentCoreHost(
            new LlmDialogueResponder(localClock: () => fixedNow),
            tasksEnabledProvider: () => true,
            localClock: () => fixedNow);

        var (sysCh, agentCh) = InMemoryChannel.CreatePair(MessageSource.System, MessageSource.Agent);
        Task<bool> sysTask = coordinator.ServeChannelAsync(sysCh);
        Task agentTask = host.RunAsync(agentCh);
        await WaitUntil(() => coordinator.IsReady, "coordinator ready");

        // 1. User requests search -> immediate reply, search card shown, approved -> report with domain labels + KB story written.
        nextAcpResponse = new JObject
        {
            ["summary"] = "香時計は抹香が燃える速さで時を測る昔の時計です。{\"intent\":{\"name\":\"sit\"}}",
            ["sources"] = new JArray
            {
                new JObject { ["label"] = "city.ome.tokyo.jp", ["url"] = SampleRedirectUrl1 },
                new JObject { ["label"] = "baikundo.co.jp", ["url"] = SampleRedirectUrl2 }
            }
        }.ToString(Formatting.None);

        DialogueReplyPayload reply1 = await coordinator.SendUserMessageAsync("香時計について調べて");
        Check(reply1.Text == "調べてくるね！");
        await WaitUntil(() => reports.Count >= 1, "search report 1");
        Check(approvalCards.TryDequeue(out AgentTaskApprovalCardRequest card1));
        Check(card1.Kind == TaskKinds.Search && card1.Query == "香時計 仕組み");

        ChatStrings strings = ChatStrings.LoadDefault();
        Check(strings.FormatSearchApprovalQuery(card1.Query) == "「香時計 仕組み」を検索します");

        Check(reports.TryDequeue(out DialogueReplyPayload report1));
        Check(report1.Text.Contains("city.ome.tokyo.jp") && report1.Text.Contains("baikundo.co.jp"), "report must include domain labels: " + report1.Text);
        Check(!report1.Text.Contains("vertexaisearch.cloud.google.com"), "report must not dump raw redirect URL");
        Check(host.ActiveKnowledgeBaseSnapshot.Notes.Count(n => n.Kind == KbKinds.Story) == 1, "KB must have 1 story note");

        // 2. Denied ("やめる") -> does not run search, next turn sees rejected/denied failure line.
        approveNext = false;
        ActionResultPayload deniedResult = null;
        coordinator.ActionResultSent += r => { if (r.Status == ResultStatus.Rejected && r.Reason == ResultReasons.Denied) deniedResult = r; };
        DialogueReplyPayload reply2 = await coordinator.SendUserMessageAsync("お香の歴史を調べて");
        Check(reply2.Text == "調べてくるね。");
        await WaitUntil(() => deniedResult != null, "denied action.result");
        await WaitUntil(() => host.PendingActionFailure?.Reason == ResultReasons.Denied, "agent sees denied failure");
        Check(approvalCards.TryDequeue(out AgentTaskApprovalCardRequest card2) && card2.Query == "お香 歴史");

        DialogueReplyPayload reply3 = await coordinator.SendUserMessageAsync("やっぱりいいや");
        Check(reply3.Text == "了解、調べなかったよ。");
        IReadOnlyList<ModelMessage> turn3Messages = scriptedProvider.SeenMessages.Last();
        Check(turn3Messages[0].Text.Contains("reason: denied"), "next prompt after denial must include denied context");
        Check(turn3Messages[0].Text.Contains("調べた話") && turn3Messages[0].Text.Contains("city.ome.tokyo.jp"), "KB story must be in system prompt");

        // 3. Invalid search result -> failed (invalid_search_result), KB count unchanged, dialogue continues.
        approveNext = true;
        nextAcpResponse = "JSON なしの壊れた返答";
        DialogueReplyPayload reply4 = await coordinator.SendUserMessageAsync("短歌を調べて");
        Check(reply4.Text == "調べてみるね。");
        await WaitUntil(() => reports.Count >= 1, "invalid search report");
        Check(reports.TryDequeue(out DialogueReplyPayload report4));
        Check(report4.Text == TaskReportFormatter.FailedInvalidSearchResultText);
        Check(host.ActiveKnowledgeBaseSnapshot.Notes.Count(n => n.Kind == KbKinds.Story) == 1, "invalid search result must not write to KB");

        // 4. Omitted kind still behaves as T1 task (uses regular workspace, not search-workspace).
        nextAcpResponse = "ワークスペースを確認したよ。";
        DialogueReplyPayload reply5 = await coordinator.SendUserMessageAsync("作業フォルダを確認して");
        Check(reply5.Text == "作業するね。");
        await WaitUntil(() => reports.Count >= 1, "T1 task report");
        Check(reports.TryDequeue(out DialogueReplyPayload report5));
        Check(report5.Text == "ワークスペースを確認したよ。");
        Check(string.Equals(lastCapturedCwd, TaskSettings.GetDefaultWorkspacePath(dir), StringComparison.OrdinalIgnoreCase),
            "omitted kind must use T1 workspace, got " + lastCapturedCwd);

        // 5. Dialogue still works cleanly after all cases.
        DialogueReplyPayload reply6 = await coordinator.SendUserMessageAsync("最近何か面白い話あった？");
        Check(reply6.Text == "最近の面白い話だよ！");

        await agentCh.DisposeAsync();
        await sysCh.DisposeAsync();
        await Task.WhenAll(sysTask, agentTask);
        foreach (DummyAcpAgent a in createdAgents)
            await a.DisposeAsync();
    });

    static Task IdleSearchSchedulerAndSettingsRules() => TemporaryAsync(async dir =>
    {
        // 1. Settings default OFF and round trip preserving other keys.
        var store = new SettingsStore(dir);
        TaskSettings defaults = store.LoadTaskSettings();
        Check(!defaults.IdleSearchEnabled, "IdleSearchEnabled must default to false");

        store.SaveTaskSettings(new TaskSettings { Enabled = true, IdleSearchEnabled = true, Cli = TaskCliIds.Antigravity });
        TaskSettings loaded = store.LoadTaskSettings();
        Check(loaded.Enabled && loaded.IdleSearchEnabled);

        SettingsStrings settingsStrings = SettingsStrings.LoadDefault();
        Check(settingsStrings.TasksIdleSearchCheck == "留守の間に話題を集める");

        // 2. Bundled Mogana persona.json has the 6 required searchTopics.
        var personaStore = new PersonaStore(dir);
        personaStore.EnsurePersonaDirectory("mogana");
        PersonaDocument mogana = personaStore.LoadPersonaDocument("mogana");
        IReadOnlyList<string> moganaTopics = PersonaDocument.GetValidSearchTopics(mogana);
        string[] expectedMoganaTopics = { "刺繍", "お香", "香時計", "短歌", "和楽器", "和食" };
        Check(moganaTopics.SequenceEqual(expectedMoganaTopics),
            "Mogana searchTopics mismatch: " + string.Join(",", moganaTopics));

        // 3. Topic validation: drops empty, control chars, >30 chars; deduplicates; caps at 20.
        var rawTopics = new List<string> { "", "  ", "改行\nあり", new string('あ', 31), "重複", "重複" };
        for (int i = 1; i <= 25; i++) rawTopics.Add($"話題{i}");
        IReadOnlyList<string> validated = PersonaDocument.GetValidSearchTopics(new PersonaDocument { SearchTopics = rawTopics });
        Check(validated.Count == PersonaDocument.MaxSearchTopics, $"Expected 20 topics, got {validated.Count}");
        Check(validated[0] == "重複" && validated[1] == "話題1");
        Check(validated.All(t => t.Length <= PersonaDocument.MaxSearchTopicLength));

        // 4. Scheduler rules with injectable clock and idle duration.
        DateTimeOffset now = new(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(9));
        TaskSettings currentSettings = new() { Enabled = true, IdleSearchEnabled = false };
        bool canStart = true;
        IReadOnlyList<string> topics = new[] { "刺繍", "お香", "香時計", "短歌" };
        var executedQueries = new List<string>();

        using var scheduler = new IdleSearchScheduler(
            taskSettingsProvider: () => currentSettings,
            canStartProvider: () => canStart,
            topicsProvider: () => topics,
            executeSearchAsync: (q, _) => { executedQueries.Add(q); return Task.FromResult(true); },
            clock: () => now);

        // Disabled -> never runs even after 40 minutes.
        now = now.AddMinutes(40);
        Check(!await scheduler.TryRunOnceAsync(), "must not run when IdleSearchEnabled is false");
        Check(executedQueries.Count == 0);

        // Enable setting, record user input -> <30 min does not run.
        currentSettings = currentSettings with { IdleSearchEnabled = true };
        scheduler.RecordUserInput();
        now = now.AddMinutes(29);
        Check(!await scheduler.TryRunOnceAsync(), "must not run before 30 minutes of idle");

        // At 30 min, busy guard blocks start.
        now = now.AddMinutes(1);
        canStart = false;
        Check(!await scheduler.TryRunOnceAsync(), "must not run while busy (running task or waiting for reply)");

        // Empty topics blocks start.
        canStart = true;
        topics = Array.Empty<string>();
        Check(!await scheduler.TryRunOnceAsync(), "must not run when searchTopics is empty");

        // With valid topics, runs up to 3 times per day, 4th call blocked.
        topics = new[] { "刺繍", "お香", "香時計", "短歌" };
        Check(await scheduler.TryRunOnceAsync());
        Check(await scheduler.TryRunOnceAsync());
        Check(await scheduler.TryRunOnceAsync());
        Check(!await scheduler.TryRunOnceAsync(), "4th idle search on same day must be blocked");
        Check(scheduler.DailyCount == 3);
        Check(executedQueries.SequenceEqual(new[] { "刺繍", "お香", "香時計" }));

        // Next calendar day resets daily limit and continues topic rotation.
        now = now.AddDays(1);
        Check(scheduler.DailyCount == 0);
        Check(await scheduler.TryRunOnceAsync(), "new calendar day must reset daily limit");
        Check(executedQueries.SequenceEqual(new[] { "刺繍", "お香", "香時計", "短歌" }));

        // Explicit idleDurationProvider override is also honored.
        TimeSpan injectedIdle = TimeSpan.FromMinutes(10);
        var injectedQueries = new List<string>();
        using var injectedScheduler = new IdleSearchScheduler(
            taskSettingsProvider: () => currentSettings,
            canStartProvider: () => true,
            topicsProvider: () => new[] { "和楽器" },
            executeSearchAsync: (q, _) => { injectedQueries.Add(q); return Task.FromResult(true); },
            clock: () => now,
            idleDurationProvider: () => injectedIdle);
        Check(!await injectedScheduler.TryRunOnceAsync());
        injectedIdle = TimeSpan.FromMinutes(35);
        Check(await injectedScheduler.TryRunOnceAsync() && injectedQueries.SequenceEqual(new[] { "和楽器" }));
    });

    static Task EndToEndPipeAIdleAutoSearch() => TemporaryAsync(async dir =>
    {
        string gateExe = ResolveTaskGateExe();
        string nextAcpResponse = null;
        var capturedPrompts = new ConcurrentQueue<string>();
        var createdAgents = new ConcurrentBag<DummyAcpAgent>();

        Task<IAcpTransport> CreateDummyTransportAsync(string exe, string ws, CancellationToken ct)
        {
            var dummy = new DummyAcpAgent(async (agent, msg, agentCt) =>
            {
                string m = (string)msg["method"];
                if (m == "initialize")
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["protocolVersion"] = 1 } });
                else if (m == "session/new")
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["sessionId"] = Guid.NewGuid().ToString() } });
                else if (m == "session/prompt")
                {
                    capturedPrompts.Enqueue((string)msg["params"]?["prompt"]?[0]?["text"] ?? string.Empty);
                    await agent.SendAsync(new JObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["method"] = "session/update",
                        ["params"] = new JObject
                        {
                            ["update"] = new JObject
                            {
                                ["sessionUpdate"] = "agent_message_chunk",
                                ["content"] = new JObject { ["type"] = "text", ["text"] = nextAcpResponse ?? "" }
                            }
                        }
                    });
                    await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["stopReason"] = "end_turn" } });
                }
            });
            createdAgents.Add(dummy);
            return Task.FromResult(dummy.Transport);
        }

        var cliRunner = new FakeCliRunner((req, ct) =>
            string.Equals(req.FileName, gateExe, StringComparison.OrdinalIgnoreCase)
                ? new CliProcessRunner().RunAsync(req, ct)
                : Task.FromResult(new CliRunResult(0, "", "", null)));

        var settings = new TaskSettings { Enabled = false, IdleSearchEnabled = true };
        var runner = new AgentTaskRunner(
            () => settings,
            dir,
            processRunner: cliRunner,
            agyExecutableResolver: () => @"C:\fake\agy.exe",
            gateExecutableResolver: () => gateExe,
            acpTransportFactory: CreateDummyTransportAsync);

        using var taskManager = new AgentTaskManager(runner, () => settings);
        int approvalCardCount = 0;
        taskManager.TaskApprovalRequested += _ => Interlocked.Increment(ref approvalCardCount);

        var scriptedProvider = new ScriptedModelProvider((req, n) => n switch
        {
            1 => ReplyJson("覚えたよ！", IntentNames.Express),
            _ => ReplyJson("実はお香について面白い話を見つけたよ！", IntentNames.Express)
        });

        var bridge = new MinimalRuntimeBridge();
        var personaStore = new PersonaStore(dir);
        personaStore.EnsurePersonaDirectory("mogana");
        using var coordinator = new AgentCoordinator(
            bridge,
            new PermissionManager(isTaskEnabled: () => settings.Enabled, isTaskRunning: () => taskManager.IsTaskBusy),
            personaStore,
            modelProvider: scriptedProvider,
            agentTaskHost: taskManager);

        int reportCount = 0;
        coordinator.TaskReportReceived += (_, _) => Interlocked.Increment(ref reportCount);

        var fixedNow = new DateTimeOffset(2026, 12, 14, 21, 0, 0, TimeSpan.FromHours(9));
        var host = new AgentCoreHost(
            new LlmDialogueResponder(localClock: () => fixedNow),
            tasksEnabledProvider: () => settings.Enabled,
            localClock: () => fixedNow);

        var seenFinished = new ConcurrentQueue<TaskFinishedPayload>();
        host.TaskFinishedReceived += p => seenFinished.Enqueue(p);

        var (sysCh, agentCh) = InMemoryChannel.CreatePair(MessageSource.System, MessageSource.Agent);
        Task<bool> sysTask = coordinator.ServeChannelAsync(sysCh);
        Task agentTask = host.RunAsync(agentCh);
        await WaitUntil(() => coordinator.IsReady, "coordinator ready");

        // Seed a user_fact and user utterance that MUST NEVER leak into auto search query.
        const string privateUserSecretFact = "利用者の秘密の合言葉XYZ";
        await coordinator.SendUserMessageAsync(privateUserSecretFact);
        string moganaDir = personaStore.EnsurePersonaDirectory("mogana");
        var seedKb = PersonaKnowledgeBase.Load(moganaDir, () => fixedNow);
        seedKb.ApplyUpdates(new[] { new KbUpdate(KbUpdateOps.RememberUserFact, Text: privateUserSecretFact) }, "seed-1", privateUserSecretFact);

        // 1. Trigger idle search through IdleSearchScheduler + AgentCoordinator.
        nextAcpResponse = new JObject
        {
            ["summary"] = "日本の刺繍には日本刺繍や刺し子など多彩な技法があります。",
            ["sources"] = new JArray
            {
                new JObject { ["label"] = "embroidery.example.jp", ["url"] = SampleRedirectUrl1 }
            }
        }.ToString(Formatting.None);

        DateTimeOffset schedulerNow = fixedNow;
        using var scheduler = new IdleSearchScheduler(
            taskSettingsProvider: () => settings,
            canStartProvider: () => coordinator.IsReady && !coordinator.HasPendingDialogue && !taskManager.IsTaskBusy,
            topicsProvider: () => PersonaDocument.GetValidSearchTopics(personaStore.LoadPersonaDocument(coordinator.CurrentPersonaId)),
            executeSearchAsync: (topic, ct) => coordinator.TryExecuteAutoSearchAsync(topic, ct),
            clock: () => schedulerNow);

        schedulerNow = schedulerNow.AddMinutes(31);
        Check(await scheduler.TryRunOnceAsync(), "auto idle search must execute");

        await WaitUntil(() => host.ActiveKnowledgeBaseSnapshot.Notes.Any(n => n.Kind == KbKinds.Story), "auto story saved to KB");
        await Task.Delay(150);

        Check(approvalCardCount == 0, "auto idle search must never show approval card");
        Check(reportCount == 0, "auto idle search must never send a report reply");
        Check(!bridge.Commands.Any(c => c.Verb == CommandVerbs.ActionWorkAt || c.Verb == CommandVerbs.ActionIdle),
            "auto idle search must never send action.work_at or action.idle to Unity");
        Check(seenFinished.TryDequeue(out TaskFinishedPayload fin1) && fin1.Search?.Origin == SearchOrigins.Auto);
        Check(capturedPrompts.TryDequeue(out string prompt1));
        Check(prompt1.Contains("刺繍") && !prompt1.Contains(privateUserSecretFact),
            "auto search query must come only from searchTopics and never include user messages or user_fact");

        // 2. Failed auto search also must NOT produce a report reply.
        nextAcpResponse = "JSON ではない失敗返答";
        Check(await scheduler.TryRunOnceAsync());
        await WaitUntil(() => seenFinished.Count >= 1, "failed auto search task.finished");
        await Task.Delay(150);
        Check(reportCount == 0, "failed auto idle search must not send report reply");

        // 3. On next user turn, KB prompt includes the auto-collected story!
        DialogueReplyPayload nextReply = await coordinator.SendUserMessageAsync("最近何か面白い話あった？");
        Check(nextReply.Text.Contains("面白い話"));
        IReadOnlyList<ModelMessage> lastTurnMsgs = scriptedProvider.SeenMessages.Last();
        Check(lastTurnMsgs[0].Text.Contains("調べた話") && lastTurnMsgs[0].Text.Contains("embroidery.example.jp"),
            "next user turn must see auto-collected story in KB prompt");

        await agentCh.DisposeAsync();
        await sysCh.DisposeAsync();
        await Task.WhenAll(sysTask, agentTask);
        foreach (DummyAcpAgent a in createdAgents)
            await a.DisposeAsync();
    });

    // Optional live probe against real `agy acp` and `Serene.TaskGate.exe` (skipped unless SERENE_SEARCH_LIVE=1).
    static Task LiveSearchProbe()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("SERENE_SEARCH_LIVE"), "1", StringComparison.Ordinal))
            return Task.CompletedTask;

        return TemporaryAsync(async dir =>
        {
            var runner = new AgentTaskRunner(
                () => new TaskSettings { Enabled = true },
                dir,
                gateExecutableResolver: ResolveTaskGateExe,
                taskTimeout: TimeSpan.FromMinutes(3));

            AgentTaskRunResult res = await runner.RunAsync(
                "live-k2-search",
                "香時計の仕組みを調べる",
                CancellationToken.None,
                kind: TaskKinds.Search,
                query: "香時計 仕組み",
                origin: SearchOrigins.User);

            Console.WriteLine($"LIVE k2: status={res.Status} reason={res.Reason ?? ""} sources={res.Search?.Sources?.Count ?? 0}");
            Check(res.Status == TaskFinishedStatus.Completed && res.Search != null && res.Search.Sources.Count >= 1,
                "live search must complete with valid search result: " + res.Status + "/" + res.Reason);

            var kb = PersonaKnowledgeBase.Load(Path.Combine(dir, "persona-mogana"));
            string noteId = kb.ApplySearchResult(res.Search);
            Check(!string.IsNullOrEmpty(noteId), "live search result must write to KB");

            var reloaded = PersonaKnowledgeBase.Load(Path.Combine(dir, "persona-mogana"));
            Check(reloaded.GetSnapshot().Notes.Any(n => n.NoteId == noteId && n.Kind == KbKinds.Story));
        });
    }
}
