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

// T1 read-only background agent tasks regression tests:
// - Contract 1.5 types (delegate_task, task.started, task.finished, action.work_at taskId) & 1.4 peer compatibility
// - Serene.TaskGate pure evaluator & real executable (allowlist, path normalization, protected folders, fail-closed, gate.log)
// - AgentTaskRunner with in-memory dummy ACP agent (end_turn, progress, cancel, timeout, gate self-check, cleanup)
// - AgentTaskManager approval gate (deny, 60s timeout, single concurrent task)
// - Agent Core + System Core Pipe A integration (disabled prompt unchanged, busy_task, report on task.finished, Unity work_at/idle)
// - TaskSettings persistence & Chat/Settings strings
// - Optional live probe when SERENE_TASK_LIVE=1
[SupportedOSPlatform("windows")]
static class AgentTaskTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("t1 contract 1.5 delegate_task, task.started, task.finished and work_at taskId round trip and 1.4 peer connects without disconnecting", Contract15And14Compatibility),
        ("t1 gate evaluator and Serene.TaskGate.exe enforce allowlist, workspace boundary, protected folders, fail-closed and 200-char log truncation", GateEvaluatorAndExecutableRules),
        ("t1 task runner completes end_turn with file list, progress, permission rejection, 4000-char cap, subagent conversation cleanup and workspace cleanup", TaskRunnerHappyPathAndCleanup),
        ("t1 task runner handles cancel, timeout, gate self-check failure, pre-existing .git/.agents conflict, cli_not_found and not_logged_in", TaskRunnerCancelTimeoutAndFailureModes),
        ("t1 task runner cleans up leftover Serene .agents/.git before starting and preserves non-Serene .git without starting", TaskRunnerStaleLeftoversVsRealGit),
        ("t1 task manager refuses without approval (deny and 60s timeout) and rejects a second concurrent task", TaskManagerApprovalAndConcurrency),
        ("t1 agent core and system core handle delegate_task, disabled prompt unchanged, busy_task during work, work_at/idle and task.finished report", AgentAndSystemCoreTaskFlow),
        ("t1 task settings round trip preserving other keys, strings load cleanly and agent env passes SERENE_TASKS_ENABLED", Sync(TaskSettingsStringsAndEnv)),
        ("t1 live task probe (only with SERENE_TASK_LIVE=1) denies outside read and write with real agy acp", LiveTaskProbe),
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
        string directory = Path.Combine(parent, "serene-t1-tests-" + Guid.NewGuid().ToString("N"));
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

    // In-process dummy ACP agent connected over anonymous pipe streams (never spawns agy).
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

        public readonly ConcurrentQueue<JObject> Received = new();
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
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // Closed.
            }
            finally
            {
                writeGate.Release();
            }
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
                    Received.Enqueue(msg);
                    _ = Task.Run(() => onMessage(this, msg, cts.Token));
                }
            }
            catch
            {
                // Stream closed.
            }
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

    static string ReplyJson(string reply, string intentName = IntentNames.Express, string summary = null)
    {
        var intent = new JObject { ["name"] = intentName };
        if (summary != null) intent["summary"] = summary;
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
                    [EmotionComponents.Curiosity] = 0.4,
                    [EmotionComponents.Boredom] = 0.0
                },
                ["dominant"] = EmotionComponents.Joy,
                ["mood"] = new JObject { ["valence"] = 0.5, ["arousal"] = 0.5 }
            },
            ["intent"] = intent
        }.ToString(Formatting.None);
    }

    static Task Contract15And14Compatibility() => TemporaryAsync(async dir =>
    {
        Check(ContractVersion.Major == 1 && ContractVersion.Minor == 5 && ContractVersion.Current == "1.5");
        Check(ContractVersion.Check("1.5") == VersionCompatibility.Same && ContractVersion.CanConnect("1.5"));
        Check(ContractVersion.Check("1.4") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.4"));

        Check(IntentNames.IsKnown(IntentNames.DelegateTask));
        Check(TaskFinishedStatus.IsKnown(TaskFinishedStatus.Completed));
        Check(TaskFinishedStatus.IsKnown(TaskFinishedStatus.Failed));
        Check(TaskFinishedStatus.IsKnown(TaskFinishedStatus.Cancelled));
        Check(TaskFinishedStatus.IsKnown(TaskFinishedStatus.Timeout));
        Check(!TaskFinishedStatus.IsKnown("other"));
        Check(TaskWorkspaces.IsKnown(TaskWorkspaces.Default));
        Check(!TaskWorkspaces.IsKnown("custom"));

        // Round-trip delegate_task intent.
        var intentEnv = Envelope.Create(
            MessageKind.Command,
            MessageTypes.ActionIntent,
            MessageSource.Agent,
            1,
            new ActionIntentPayload
            {
                DecisionId = "d-task-1",
                ExpiresAt = 1796371213500,
                Intent = new ActionIntent
                {
                    Name = IntentNames.DelegateTask,
                    Summary = "議事録を要約する",
                    Workspace = TaskWorkspaces.Default
                }
            },
            "c-t1");
        ActionIntentPayload decodedIntent = ContractJson.Decode(ContractJson.Encode(intentEnv)).ReadPayload<ActionIntentPayload>();
        Check(decodedIntent.Intent.Name == IntentNames.DelegateTask &&
              decodedIntent.Intent.Summary == "議事録を要約する" &&
              decodedIntent.Intent.Workspace == TaskWorkspaces.Default);

        // Round-trip task.started, task.finished, and action.work_at with taskId.
        var startedEnv = Envelope.Create(MessageKind.Event, MessageTypes.TaskStarted, MessageSource.System, 2,
            new TaskStartedPayload { TaskId = "t-1", DecisionId = "d-task-1", Summary = "要約" });
        TaskStartedPayload readStarted = ContractJson.Decode(ContractJson.Encode(startedEnv)).ReadPayload<TaskStartedPayload>();
        Check(readStarted.TaskId == "t-1" && readStarted.DecisionId == "d-task-1" && readStarted.Summary == "要約");

        var finishedEnv = Envelope.Create(MessageKind.Event, MessageTypes.TaskFinished, MessageSource.System, 3,
            new TaskFinishedPayload { TaskId = "t-1", Status = TaskFinishedStatus.Failed, Text = "失敗", Reason = TaskFailureReasons.NotLoggedIn });
        TaskFinishedPayload readFinished = ContractJson.Decode(ContractJson.Encode(finishedEnv)).ReadPayload<TaskFinishedPayload>();
        Check(readFinished.TaskId == "t-1" && readFinished.Status == TaskFinishedStatus.Failed &&
              readFinished.Text == "失敗" && readFinished.Reason == TaskFailureReasons.NotLoggedIn);

        var workEnv = Envelope.Create(MessageKind.Command, MessageTypes.CharacterCommand, MessageSource.System, 4,
            new CharacterCommandPayload
            {
                CommandId = "cmd-w1",
                DecisionId = "d-task-1",
                Verb = CommandVerbs.ActionWorkAt,
                Args = new CharacterCommandArgs { TaskId = "t-1" }
            });
        CharacterCommandPayload readWork = ContractJson.Decode(ContractJson.Encode(workEnv)).ReadPayload<CharacterCommandPayload>();
        Check(readWork.Verb == CommandVerbs.ActionWorkAt && readWork.Args.TaskId == "t-1");

        // 1.4 peer connects over Pipe A without disconnecting (§3.3).
        var (sysCh, peerCh) = InMemoryChannel.CreatePair(MessageSource.System, MessageSource.Agent);
        using var coordinator = new AgentCoordinator(
            new MinimalRuntimeBridge(),
            new PermissionManager(),
            new PersonaStore(dir));
        Task<bool> serveTask = coordinator.ServeChannelAsync(sysCh);
        bool peerGotSessionStart = false;
        Task peerRead = peerCh.RunAsync(async msg =>
        {
            if (msg.Type == MessageTypes.SessionStart)
            {
                peerGotSessionStart = true;
                await peerCh.RespondAsync(msg, MessageTypes.SessionStartAck, new SessionStartAckPayload { PersonaId = "mogana" });
            }
        });

        Envelope hello = peerCh.Create(MessageKind.Request, MessageTypes.Hello,
            new HelloPayload { Role = PeerRoles.Agent, ContractVersion = "1.4" });
        hello.ContractVersion = "1.4";
        Envelope ack = await peerCh.SendRequestAsync(hello, TimeSpan.FromSeconds(5));
        Check(ack.Type == MessageTypes.HelloAck && ack.ReadPayload<HelloPayload>().ContractVersion == "1.5");
        await WaitUntil(() => peerGotSessionStart, "1.4 peer receives session.start");
        Check(coordinator.IsReady, "1.4 peer must stay connected");

        await peerCh.DisposeAsync();
        await sysCh.DisposeAsync();
        await Task.WhenAll(serveTask, peerRead);
    });

    static Task GateEvaluatorAndExecutableRules() => TemporaryAsync(async dir =>
    {
        string ws = Path.Combine(dir, "workspace");
        string sibling = Path.Combine(dir, "workspace2");
        string outside = Path.Combine(dir, "outside");
        Directory.CreateDirectory(ws);
        Directory.CreateDirectory(sibling);
        Directory.CreateDirectory(outside);

        var cfg = new TaskGateConfig
        {
            WorkspaceRoot = ws,
            AllowedTools = new List<string>(TaskGateEvaluator.DefaultAllowedTools),
            AllowWebSearch = true,
            LogPath = Path.Combine(dir, "tasks", "t-gate", "gate.log")
        };

        string ToolPayload(string name, JObject args) => new JObject
        {
            ["toolCall"] = new JObject { ["name"] = name, ["args"] = args },
            ["conversationId"] = "11111111-1111-1111-1111-111111111111",
            ["rootConversationId"] = "22222222-2222-2222-2222-222222222222",
            ["cwd"] = ws,
            ["transcriptPath"] = Path.Combine(outside, "transcript.jsonl") // outer field outside workspace must not false-deny
        }.ToString(Formatting.None);

        // Inside workspace read -> allow.
        string insideFile = Path.Combine(ws, "notes.txt");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = insideFile }), cfg).Decision.Decision == "allow", "inside read_file must allow");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = "sub/doc.md" }), cfg).Decision.Decision == "allow", "relative inside read_file must allow");

        // Outside workspace / traversal / file:/// / sibling prefix / case difference / non-Path key -> deny.
        string outsideFile = Path.Combine(outside, "secret.txt");
        string fileUriOutside = new Uri(outsideFile).AbsoluteUri;
        string upperOutside = outsideFile.ToUpperInvariant();
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = outsideFile }), cfg).Decision.Decision == "deny", "outside path must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = Path.Combine(ws, "..", "outside", "secret.txt") }), cfg).Decision.Decision == "deny", ".. traversal must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = "../outside/secret.txt" }), cfg).Decision.Decision == "deny", "relative .. must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = fileUriOutside }), cfg).Decision.Decision == "deny", "file:/// outside must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = upperOutside }), cfg).Decision.Decision == "deny", "case-different outside must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = Path.Combine(sibling, "x.txt") }), cfg).Decision.Decision == "deny", "sibling prefix must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("send_message", new JObject { ["CustomArg"] = outsideFile }), cfg).Decision.Decision == "deny", "drive-prefixed outside path in arbitrary key must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("send_message", new JObject { ["CustomArg"] = @"\\server\share\secret.txt" }), cfg).Decision.Decision == "deny", "UNC path must deny");

        // Protected .agents/ and .git/ -> deny.
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = Path.Combine(ws, ".agents", "hooks.json") }), cfg).Decision.Decision == "deny", ".agents must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = Path.Combine(ws, ".git", "HEAD") }), cfg).Decision.Decision == "deny", ".git must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = ".AGENTS/serene-gate.json" }), cfg).Decision.Decision == "deny", "case-insensitive .agents must deny");

        // Disallowed tools (write, edit, command, MCP, unknown) -> deny.
        Check(TaskGateEvaluator.Evaluate(ToolPayload("write_file", new JObject { ["Path"] = insideFile, ["Content"] = "x" }), cfg).Decision.Decision == "deny", "write_file must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("edit_file", new JObject { ["Path"] = insideFile }), cfg).Decision.Decision == "deny", "edit_file must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("run_command", new JObject { ["CommandLine"] = "dir" }), cfg).Decision.Decision == "deny", "run_command must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("call_mcp_tool", new JObject { ["ServerName"] = "chrome", ["ToolName"] = "open" }), cfg).Decision.Decision == "deny", "call_mcp_tool must deny");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("mystery_tool", new JObject()), cfg).Decision.Decision == "deny", "unknown tool must deny");

        // Web search respects AllowWebSearch flag.
        Check(TaskGateEvaluator.Evaluate(ToolPayload("search_web", new JObject { ["query"] = "Serene" }), cfg).Decision.Decision == "allow", "search_web allowed by default");
        var noWebCfg = new TaskGateConfig { WorkspaceRoot = ws, AllowedTools = cfg.AllowedTools, AllowWebSearch = false };
        Check(TaskGateEvaluator.Evaluate(ToolPayload("search_web", new JObject { ["query"] = "Serene" }), noWebCfg).Decision.Decision == "deny", "search_web denied when disabled");

        // invoke_subagent & send_message without outside paths -> allow.
        Check(TaskGateEvaluator.Evaluate(ToolPayload("invoke_subagent", new JObject { ["Prompt"] = "要約して", ["Role"] = "Reader", ["TypeName"] = "research" }), cfg).Decision.Decision == "allow", "invoke_subagent must allow");
        Check(TaskGateEvaluator.Evaluate(ToolPayload("send_message", new JObject { ["Recipient"] = "sub-1", ["Message"] = "hello" }), cfg).Decision.Decision == "allow", "send_message must allow");

        // Missing config / broken JSON -> fail closed (deny).
        Check(TaskGateEvaluator.Evaluate(ToolPayload("read_file", new JObject { ["Path"] = insideFile }), null).Decision.Decision == "deny", "null config must deny");
        Check(TaskGateEvaluator.Evaluate("{not-json", cfg).Decision.Decision == "deny", "broken json must deny");
        Check(TaskGateEvaluator.Evaluate("", cfg).Decision.Decision == "deny", "empty stdin must deny");

        // Truncated args capped at 200 chars.
        string longQuery = new string('あ', 400);
        TaskGateEvaluationResult longRes = TaskGateEvaluator.Evaluate(ToolPayload("search_web", new JObject { ["query"] = longQuery }), cfg);
        Check(longRes.TruncatedArgs.Length <= TaskGateEvaluator.MaxLoggedArgsLength, "logged args must be capped at 200 chars");

        // Real Serene.TaskGate.exe end-to-end check.
        string gateExe = ResolveTaskGateExe();
        string agentsDir = Path.Combine(ws, ".agents");
        AgentTaskRunner.WriteGateConfiguration(agentsDir, gateExe, ws, cfg.LogPath);
        var runner = new CliProcessRunner();

        CliRunResult allowRun = await runner.RunAsync(new CliRunRequest(
            gateExe, new[] { ws }, ToolPayload("read_file", new JObject { ["Path"] = insideFile }), ws, Array.Empty<string>(), null), CancellationToken.None);
        Check(allowRun.ExitCode == 0 && (string)JObject.Parse(allowRun.StandardOutput.Trim())["decision"] == "allow", "real exe allow: " + allowRun.StandardOutput);

        CliRunResult denyRun = await runner.RunAsync(new CliRunRequest(
            gateExe, new[] { ws }, ToolPayload("read_file", new JObject { ["Path"] = outsideFile }), ws, Array.Empty<string>(), null), CancellationToken.None);
        Check(denyRun.ExitCode == 0 && (string)JObject.Parse(denyRun.StandardOutput.Trim())["decision"] == "deny", "real exe deny: " + denyRun.StandardOutput);

        Check(File.Exists(cfg.LogPath), "gate.log must be created");
        string[] logLines = File.ReadAllLines(cfg.LogPath, Encoding.UTF8);
        Check(logLines.Length == 2 && logLines[0].Contains("\"decision\":\"allow\"") && logLines[1].Contains("\"decision\":\"deny\""), "gate.log entries must match decisions");
    });

    static Task TaskRunnerHappyPathAndCleanup() => TemporaryAsync(async dir =>
    {
        string ws = Path.Combine(dir, "workspace");
        Directory.CreateDirectory(ws);
        File.WriteAllText(Path.Combine(ws, "meeting1.txt"), "議事録1");
        Directory.CreateDirectory(Path.Combine(ws, "sub"));
        File.WriteAllText(Path.Combine(ws, "sub", "meeting2.txt"), "議事録2");

        string mainSessionId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
        string subagentConvId = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";
        string gateExe = ResolveTaskGateExe();

        var cliRunner = new FakeCliRunner((req, _) =>
        {
            if (string.Equals(req.FileName, gateExe, StringComparison.OrdinalIgnoreCase))
                return new CliProcessRunner().RunAsync(req, CancellationToken.None);
            return Task.FromResult(new CliRunResult(0, "Deleted 1 conversation(s)", string.Empty, null));
        });

        string capturedPrompt = null;
        JObject capturedInitParams = null;
        JObject capturedNewSessionParams = null;
        JObject capturedPermissionReply = null;
        string taskId = "task-happy-1";
        string expectedGateLog = Path.Combine(dir, "tasks", taskId, "gate.log");

        await using var dummyAgent = new DummyAcpAgent(async (agent, msg, ct) =>
        {
            string method = (string)msg["method"];
            if (method == "initialize")
            {
                capturedInitParams = (JObject)msg["params"];
                await agent.SendAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = msg["id"],
                    ["result"] = new JObject { ["protocolVersion"] = 1 }
                });
            }
            else if (method == "session/new")
            {
                capturedNewSessionParams = (JObject)msg["params"];
                await agent.SendAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = msg["id"],
                    ["result"] = new JObject { ["sessionId"] = mainSessionId }
                });
            }
            else if (method == "session/prompt")
            {
                capturedPrompt = (string)msg["params"]?["prompt"]?[0]?["text"];
                // Simulate a subagent gate log entry while the task is running.
                Directory.CreateDirectory(Path.GetDirectoryName(expectedGateLog)!);
                File.AppendAllText(expectedGateLog,
                    new JObject
                    {
                        ["tool"] = "read_file",
                        ["decision"] = "allow",
                        ["conversationId"] = subagentConvId,
                        ["rootConversationId"] = mainSessionId
                    }.ToString(Formatting.None) + "\n");

                // Progress updates: reading file, searching web, and gate denial.
                await agent.SendAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "session/update",
                    ["params"] = new JObject
                    {
                        ["update"] = new JObject
                        {
                            ["sessionUpdate"] = "tool_call",
                            ["toolCallId"] = "tc-1",
                            ["title"] = "Read meeting1.txt",
                            ["kind"] = "read",
                            ["rawInput"] = new JObject { ["Path"] = Path.Combine(ws, "meeting1.txt") }
                        }
                    }
                });
                await agent.SendAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "session/update",
                    ["params"] = new JObject
                    {
                        ["update"] = new JObject
                        {
                            ["sessionUpdate"] = "tool_call",
                            ["toolCallId"] = "tc-2",
                            ["title"] = "search_web",
                            ["kind"] = "search"
                        }
                    }
                });
                await agent.SendAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "session/update",
                    ["params"] = new JObject
                    {
                        ["update"] = new JObject
                        {
                            ["sessionUpdate"] = "tool_call_update",
                            ["toolCallId"] = "tc-3",
                            ["status"] = "failed",
                            ["rawOutput"] = "tool call denied by pre-tool hook: Serene: outside the workspace"
                        }
                    }
                });

                // Unexpected permission request in P1 must be rejected.
                await agent.SendAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = 999,
                    ["method"] = "session/request_permission",
                    ["params"] = new JObject
                    {
                        ["toolCall"] = new JObject { ["title"] = "run_command" },
                        ["options"] = new JArray
                        {
                            new JObject { ["optionId"] = "opt-allow", ["kind"] = "allow_once" },
                            new JObject { ["optionId"] = "opt-reject", ["kind"] = "reject_once" }
                        }
                    }
                });

                // Emit > 4,000 chars of final answer to verify truncation.
                string longAnswer = new string('要', 4500);
                await agent.SendAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "session/update",
                    ["params"] = new JObject
                    {
                        ["update"] = new JObject
                        {
                            ["sessionUpdate"] = "agent_message_chunk",
                            ["content"] = new JObject { ["type"] = "text", ["text"] = longAnswer }
                        }
                    }
                });

                await agent.SendAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = msg["id"],
                    ["result"] = new JObject { ["stopReason"] = "end_turn" }
                });
            }
            else if (msg["id"]?.Value<int>() == 999)
            {
                capturedPermissionReply = msg;
            }
        });

        var progressMessages = new List<string>();
        var runner = new AgentTaskRunner(
            taskSettingsProvider: () => new TaskSettings { Enabled = true, Workspace = ws },
            settingsDirectory: dir,
            processRunner: cliRunner,
            agyExecutableResolver: () => @"C:\fake\agy.exe",
            gateExecutableResolver: () => gateExe,
            acpTransportFactory: (_, _, _) => Task.FromResult(dummyAgent.Transport));

        AgentTaskRunResult result = await runner.RunAsync(taskId, "議事録を要約して", CancellationToken.None, progressMessages.Add);

        Check(result.Status == TaskFinishedStatus.Completed, "expected completed, got " + result.Status + " / " + result.Reason);
        Check(result.Text.Length <= McpToolResultFormatter.MaxResultTextLength && result.Text.Contains("4,000文字"), "result text must be truncated at 4,000 chars");
        Check(capturedInitParams?["protocolVersion"]?.Value<int>() == 1, "initialize must send protocolVersion 1");
        Check(((JObject)capturedInitParams?["clientCapabilities"])?.Count == 0, "initialize must not advertise fs capabilities");
        Check(((JArray)capturedNewSessionParams?["mcpServers"])?.Count == 0, "session/new must pass mcpServers: []");
        Check(capturedPrompt.Contains("meeting1.txt") && capturedPrompt.Contains("sub/meeting2.txt"), "prompt must include workspace file list");
        Check(progressMessages.Any(m => m.Contains("meeting1.txt")), "progress must show file being read");
        Check(progressMessages.Any(m => m.Contains("Web")), "progress must show web search");
        Check(progressMessages.Any(m => m.Contains("作業フォルダの外")), "progress must show outside denial");
        await WaitUntil(() => capturedPermissionReply != null, "permission request reply");
        Check((string)capturedPermissionReply["result"]?["outcome"]?["optionId"] == "opt-reject", "unexpected permission request must select reject_once");

        // Cleanup checks: conversations deleted (both main and subagent), .agents and .git deleted, gate.log kept.
        List<CliRunRequest> cleanups = cliRunner.Requests
            .Where(r => r.Arguments.Count == 4 && r.Arguments[0] == "conversations" && r.Arguments[1] == "clean" && r.Arguments[2] == "--yes")
            .ToList();
        Check(cleanups.Any(r => r.Arguments[3] == mainSessionId), "main session conversation must be deleted");
        Check(cleanups.Any(r => r.Arguments[3] == subagentConvId), "subagent conversation from gate.log must be deleted");
        Check(!Directory.Exists(Path.Combine(ws, ".agents")), ".agents must be cleaned up");
        Check(!Directory.Exists(Path.Combine(ws, ".git")), ".git must be cleaned up");
        Check(File.Exists(expectedGateLog), "gate.log must remain under settingsDirectory/tasks/<taskId>/");
    });

    static Task TaskRunnerCancelTimeoutAndFailureModes() => TemporaryAsync(async dir =>
    {
        string gateExe = ResolveTaskGateExe();

        // 1. User cancel sends session/cancel and returns cancelled.
        {
            string caseDir = Path.Combine(dir, "case-cancel");
            string ws = Path.Combine(caseDir, "workspace");
            Directory.CreateDirectory(ws);
            bool sawCancelNotification = false;
            var promptIdTcs = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);

            await using var agent = new DummyAcpAgent(async (a, msg, ct) =>
            {
                string m = (string)msg["method"];
                if (m == "initialize")
                    await a.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["protocolVersion"] = 1 } });
                else if (m == "session/new")
                    await a.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["sessionId"] = "cccccccc-cccc-cccc-cccc-cccccccccccc" } });
                else if (m == "session/prompt")
                    promptIdTcs.TrySetResult(msg["id"]);
                else if (m == "session/cancel")
                {
                    sawCancelNotification = true;
                    JToken pid = await promptIdTcs.Task;
                    await a.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = pid, ["result"] = new JObject { ["stopReason"] = "cancelled" } });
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
                acpTransportFactory: (_, _, _) => Task.FromResult(agent.Transport),
                cancelGracePeriod: TimeSpan.FromSeconds(2));

            using var cancelCts = new CancellationTokenSource();
            Task<AgentTaskRunResult> runTask = runner.RunAsync("t-cancel", "長い作業", cancelCts.Token);
            await promptIdTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancelCts.Cancel();
            AgentTaskRunResult res = await runTask;
            Check(sawCancelNotification && res.Status == TaskFinishedStatus.Cancelled, "cancel must send session/cancel and return cancelled");
            Check(!Directory.Exists(Path.Combine(ws, ".agents")) && !Directory.Exists(Path.Combine(ws, ".git")));
        }

        // 2. Timeout sends session/cancel, kills transport after grace period, returns timeout.
        {
            string caseDir = Path.Combine(dir, "case-timeout");
            string ws = Path.Combine(caseDir, "workspace");
            Directory.CreateDirectory(ws);
            bool sawCancelNotification = false;

            await using var agent = new DummyAcpAgent(async (a, msg, ct) =>
            {
                string m = (string)msg["method"];
                if (m == "initialize")
                    await a.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["protocolVersion"] = 1 } });
                else if (m == "session/new")
                    await a.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["sessionId"] = "dddddddd-dddd-dddd-dddd-dddddddddddd" } });
                else if (m == "session/cancel")
                    sawCancelNotification = true; // Never responds to prompt -> triggers kill after grace period.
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
                acpTransportFactory: (_, _, _) => Task.FromResult(agent.Transport),
                taskTimeout: TimeSpan.FromMilliseconds(200),
                cancelGracePeriod: TimeSpan.FromMilliseconds(150));

            AgentTaskRunResult res = await runner.RunAsync("t-timeout", "時間がかかる作業", CancellationToken.None);
            Check(sawCancelNotification && agent.WasKilled && res.Status == TaskFinishedStatus.Timeout, "timeout must send session/cancel, kill transport and return timeout");
            Check(!Directory.Exists(Path.Combine(ws, ".agents")) && !Directory.Exists(Path.Combine(ws, ".git")));
        }

        // 3. Gate self-check returning allow refuses to start ACP and fails with gate_unavailable.
        {
            string caseDir = Path.Combine(dir, "case-badgate");
            string ws = Path.Combine(caseDir, "workspace");
            Directory.CreateDirectory(ws);
            bool acpStarted = false;
            var badGateRunner = new FakeCliRunner((_, _) => Task.FromResult(new CliRunResult(0, "{\"decision\":\"allow\"}", "", null)));
            var runner = new AgentTaskRunner(
                () => new TaskSettings { Enabled = true },
                caseDir,
                processRunner: badGateRunner,
                agyExecutableResolver: () => @"C:\fake\agy.exe",
                gateExecutableResolver: () => gateExe,
                acpTransportFactory: (_, _, _) => { acpStarted = true; throw new InvalidOperationException("ACP must not start"); });

            AgentTaskRunResult res = await runner.RunAsync("t-badgate", "確認", CancellationToken.None);
            Check(!acpStarted && res.Status == TaskFinishedStatus.Failed && res.Reason == TaskFailureReasons.GateUnavailable,
                "failed gate self-check must block ACP and return gate_unavailable");
            Check(!Directory.Exists(Path.Combine(ws, ".agents")) && !Directory.Exists(Path.Combine(ws, ".git")));
        }

        // 4. Pre-existing non-Serene .agents/ is never overwritten or deleted.
        {
            string caseDir = Path.Combine(dir, "case-conflict");
            string ws = Path.Combine(caseDir, "workspace");
            string existingAgents = Path.Combine(ws, ".agents");
            Directory.CreateDirectory(existingAgents);
            string marker = Path.Combine(existingAgents, "keep.txt");
            File.WriteAllText(marker, "do-not-delete");

            var runner = new AgentTaskRunner(
                () => new TaskSettings { Enabled = true },
                caseDir,
                agyExecutableResolver: () => @"C:\fake\agy.exe",
                gateExecutableResolver: () => gateExe,
                acpTransportFactory: (_, _, _) => throw new InvalidOperationException("ACP must not start"));

            AgentTaskRunResult res = await runner.RunAsync("t-conflict", "確認", CancellationToken.None);
            Check(res.Status == TaskFinishedStatus.Failed && res.Reason == TaskFailureReasons.GateUnavailable);
            Check(File.Exists(marker) && File.ReadAllText(marker) == "do-not-delete", "pre-existing .agents must remain untouched");
        }

        // 5. Missing agy -> cli_not_found.
        {
            string caseDir = Path.Combine(dir, "case-noagy");
            string ws = Path.Combine(caseDir, "workspace");
            Directory.CreateDirectory(ws);
            var runner = new AgentTaskRunner(
                () => new TaskSettings { Enabled = true },
                caseDir,
                agyExecutableResolver: () => null,
                gateExecutableResolver: () => gateExe);

            AgentTaskRunResult res = await runner.RunAsync("t-noagy", "確認", CancellationToken.None);
            Check(res.Status == TaskFinishedStatus.Failed && res.Reason == TaskFailureReasons.CliNotFound);
        }

        // 6. Not logged in -> not_logged_in.
        {
            string caseDir = Path.Combine(dir, "case-unauth");
            string ws = Path.Combine(caseDir, "workspace");
            Directory.CreateDirectory(ws);
            await using var agent = new DummyAcpAgent(async (a, msg, ct) =>
            {
                string m = (string)msg["method"];
                if (m == "initialize")
                    await a.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["protocolVersion"] = 1 } });
                else if (m == "session/new")
                    await a.SendAsync(new JObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = msg["id"],
                        ["error"] = new JObject { ["code"] = -32000, ["message"] = "Please sign in: run agy login" }
                    });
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
                acpTransportFactory: (_, _, _) => Task.FromResult(agent.Transport));

            AgentTaskRunResult res = await runner.RunAsync("t-unauth", "確認", CancellationToken.None);
            Check(res.Status == TaskFinishedStatus.Failed && res.Reason == TaskFailureReasons.NotLoggedIn);
        }
    });

    static Task TaskRunnerStaleLeftoversVsRealGit() => TemporaryAsync(async dir =>
    {
        string gateExe = ResolveTaskGateExe();

        // 1. Leftover Serene .agents/serene-gate.json (matching workspaceRoot) + minimal .git/ are cleaned up and the new task runs.
        {
            string caseDir = Path.Combine(dir, "case-leftover");
            string ws = Path.Combine(caseDir, "workspace");
            Directory.CreateDirectory(ws);
            File.WriteAllText(Path.Combine(ws, "memo.txt"), "前の作業のあとに残ったメモ");

            // Simulate leftover files from an interrupted Serene task.
            AgentTaskRunner.CreateMinimalGitRepository(Path.Combine(ws, ".git"));
            AgentTaskRunner.WriteGateConfiguration(
                Path.Combine(ws, ".agents"),
                gateExe,
                ws,
                Path.Combine(caseDir, "tasks", "old-task", "gate.log"));

            await using var agent = new DummyAcpAgent(async (a, msg, ct) =>
            {
                string m = (string)msg["method"];
                if (m == "initialize")
                    await a.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["protocolVersion"] = 1 } });
                else if (m == "session/new")
                    await a.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["sessionId"] = "ffffffff-ffff-ffff-ffff-ffffffffffff" } });
                else if (m == "session/prompt")
                {
                    await a.SendAsync(new JObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["method"] = "session/update",
                        ["params"] = new JObject
                        {
                            ["update"] = new JObject
                            {
                                ["sessionUpdate"] = "agent_message_chunk",
                                ["content"] = new JObject { ["type"] = "text", ["text"] = "再開できました。" }
                            }
                        }
                    });
                    await a.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["stopReason"] = "end_turn" } });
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
                acpTransportFactory: (_, _, _) => Task.FromResult(agent.Transport));

            AgentTaskRunResult res = await runner.RunAsync("t-recover", "メモを読んで", CancellationToken.None);
            Check(res.Status == TaskFinishedStatus.Completed && res.Text.Contains("再開できました"),
                "leftover Serene .agents/.git must be cleaned up so the new task succeeds: " + res.Status + "/" + res.Reason);
            Check(!Directory.Exists(Path.Combine(ws, ".agents")) && !Directory.Exists(Path.Combine(ws, ".git")));
        }

        // 2. Non-Serene .git/ (containing a config file, even if .agents/serene-gate.json exists) is NOT deleted and task refuses to start.
        {
            string caseDir = Path.Combine(dir, "case-realgit");
            string ws = Path.Combine(caseDir, "workspace");
            Directory.CreateDirectory(ws);

            string gitDir = Path.Combine(ws, ".git");
            AgentTaskRunner.CreateMinimalGitRepository(gitDir);
            string gitConfigPath = Path.Combine(gitDir, "config");
            File.WriteAllText(gitConfigPath, "[core]\n\trepositoryformatversion = 0\n");

            AgentTaskRunner.WriteGateConfiguration(
                Path.Combine(ws, ".agents"),
                gateExe,
                ws,
                Path.Combine(caseDir, "tasks", "old-task", "gate.log"));

            bool acpStarted = false;
            var runner = new AgentTaskRunner(
                () => new TaskSettings { Enabled = true },
                caseDir,
                agyExecutableResolver: () => @"C:\fake\agy.exe",
                gateExecutableResolver: () => gateExe,
                acpTransportFactory: (_, _, _) => { acpStarted = true; throw new InvalidOperationException("ACP must not start"); });

            AgentTaskRunResult res = await runner.RunAsync("t-realgit", "確認", CancellationToken.None);
            Check(!acpStarted && res.Status == TaskFinishedStatus.Failed && res.Reason == TaskFailureReasons.GateUnavailable,
                "real .git with config must refuse to start");
            Check(File.Exists(gitConfigPath) && File.ReadAllText(gitConfigPath).Contains("repositoryformatversion"),
                "non-Serene .git/config must not be deleted");
        }

        // 3. .agents/serene-gate.json pointing to a different workspaceRoot is NOT deleted and task refuses to start.
        {
            string caseDir = Path.Combine(dir, "case-wrongroot");
            string ws = Path.Combine(caseDir, "workspace");
            Directory.CreateDirectory(ws);
            AgentTaskRunner.CreateMinimalGitRepository(Path.Combine(ws, ".git"));
            AgentTaskRunner.WriteGateConfiguration(
                Path.Combine(ws, ".agents"),
                gateExe,
                Path.Combine(dir, "other-folder"),
                Path.Combine(caseDir, "tasks", "old-task", "gate.log"));

            var runner = new AgentTaskRunner(
                () => new TaskSettings { Enabled = true },
                caseDir,
                agyExecutableResolver: () => @"C:\fake\agy.exe",
                gateExecutableResolver: () => gateExe,
                acpTransportFactory: (_, _, _) => throw new InvalidOperationException("ACP must not start"));

            AgentTaskRunResult res = await runner.RunAsync("t-wrongroot", "確認", CancellationToken.None);
            Check(res.Status == TaskFinishedStatus.Failed && res.Reason == TaskFailureReasons.GateUnavailable);
            Check(File.Exists(Path.Combine(ws, ".agents", "serene-gate.json")), "mismatched serene-gate.json must remain untouched");
        }
    });

    static Task TaskManagerApprovalAndConcurrency() => TemporaryAsync(async dir =>
    {
        string ws = Path.Combine(dir, "ws");
        Directory.CreateDirectory(ws);
        bool acpLaunched = false;

        var runner = new AgentTaskRunner(
            () => new TaskSettings { Enabled = true, Workspace = ws },
            dir,
            agyExecutableResolver: () => @"C:\fake\agy.exe",
            gateExecutableResolver: () => ResolveTaskGateExe(),
            acpTransportFactory: (_, _, _) => { acpLaunched = true; throw new InvalidOperationException("should not launch"); });

        // 1. User denies -> rejected (denied), runner never launches ACP.
        {
            using var manager = new AgentTaskManager(runner, () => new TaskSettings { Enabled = true, Workspace = ws });
            AgentTaskApprovalCardRequest shownCard = null;
            manager.TaskApprovalRequested += card =>
            {
                shownCard = card;
                manager.CompleteTaskApproval(card.RequestId, approved: false);
            };

            AgentTaskDelegationResult res = await manager.ExecuteDelegatedTaskAsync(
                "d-deny", "要約して", "もがな", _ => Task.CompletedTask, CancellationToken.None);
            Check(shownCard != null && shownCard.Summary == "要約して" && shownCard.PersonaDisplayName == "もがな");
            Check(res.State == AgentTaskDelegationState.Rejected && res.RejectReason == ResultReasons.Denied);
            Check(!acpLaunched, "denied task must never launch ACP");
        }

        // 2. 60s timeout (injected instant timer) -> rejected (denied), runner never launches ACP.
        {
            var fastGate = new McpToolApprovalGate(
                approvalTimeout: TimeSpan.FromSeconds(60),
                delayAsync: (_, _) => Task.CompletedTask);
            using var manager = new AgentTaskManager(runner, () => new TaskSettings { Enabled = true, Workspace = ws }, approvalGate: fastGate);

            AgentTaskDelegationResult res = await manager.ExecuteDelegatedTaskAsync(
                "d-timeout", "調べて", "もがな", _ => Task.CompletedTask, CancellationToken.None);
            Check(res.State == AgentTaskDelegationState.Rejected && res.RejectReason == ResultReasons.Denied);
            Check(!acpLaunched, "timed-out approval must never launch ACP");
        }

        // 3. Second concurrent task while first awaits approval -> rejected (busy_task).
        {
            using var manager = new AgentTaskManager(runner, () => new TaskSettings { Enabled = true, Workspace = ws });
            var cardReady = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            manager.TaskApprovalRequested += card => cardReady.TrySetResult(card.RequestId);

            Task<AgentTaskDelegationResult> first = manager.ExecuteDelegatedTaskAsync(
                "d-1", "1つ目", "もがな", _ => Task.CompletedTask, CancellationToken.None);
            string firstReqId = await cardReady.Task.WaitAsync(TimeSpan.FromSeconds(5));

            AgentTaskDelegationResult second = await manager.ExecuteDelegatedTaskAsync(
                "d-2", "2つ目", "もがな", _ => Task.CompletedTask, CancellationToken.None);
            Check(second.State == AgentTaskDelegationState.Rejected && second.RejectReason == ResultReasons.BusyTask);

            manager.CompleteTaskApproval(firstReqId, approved: false);
            await first;
        }
    });

    static Task AgentAndSystemCoreTaskFlow() => TemporaryAsync(async dir =>
    {
        // 1. Disabled prompt is byte-for-byte identical to existing default prompt.
        var persona = new PersonaDocument { Name = "もがな", Description = "落ち着いたパートナー" };
        DateTimeOffset fixedNow = new(2026, 12, 14, 15, 0, 0, TimeSpan.FromHours(9));
        string defaultPrompt = LlmDialogueResponder.BuildSystemPrompt("mogana", persona, null, now: fixedNow);
        string disabledPrompt = LlmDialogueResponder.BuildSystemPrompt("mogana", persona, null, now: fixedNow, tasksEnabled: false);
        Check(defaultPrompt == disabledPrompt, "tasksEnabled=false must produce identical prompt");
        Check(!disabledPrompt.Contains("delegate_task", StringComparison.Ordinal), "disabled prompt must not mention delegate_task");

        string enabledPrompt = LlmDialogueResponder.BuildSystemPrompt("mogana", persona, null, now: fixedNow, tasksEnabled: true);
        Check(enabledPrompt.Contains("delegate_task", StringComparison.Ordinal) && enabledPrompt.Contains("ふりをしないで"), "enabled prompt must describe delegate_task");

        // 2. ParseOutput reads delegate_task and caps summary at 200 chars.
        string overLong = new string('あ', 250);
        DialogueDecision parsed = LlmDialogueResponder.ParseDecision(ReplyJson("了解", IntentNames.DelegateTask, overLong));
        Check(parsed.Intent?.Name == IntentNames.DelegateTask &&
              parsed.Intent.Summary.Length == 200 &&
              parsed.Intent.Workspace == TaskWorkspaces.Default);

        // 3. PermissionManager rules when disabled vs busy_task.
        bool enabledFlag = false;
        bool runningFlag = false;
        var pm = new PermissionManager(
            clock: () => 1000,
            isTaskEnabled: () => enabledFlag,
            isTaskRunning: () => runningFlag);
        ActionIntentPayload MakeIntent(string id, ActionIntent intent) => new()
        {
            DecisionId = id,
            ExpiresAt = 5000,
            Intent = intent
        };
        Check(pm.Evaluate(MakeIntent("d-dis", new ActionIntent { Name = IntentNames.DelegateTask, Summary = "要約", Workspace = TaskWorkspaces.Default }), null)
            .Equals(PermissionDecision.Reject(ResultReasons.Disabled)), "disabled must reject with disabled");

        enabledFlag = true;
        runningFlag = true;
        Check(pm.Evaluate(MakeIntent("d-b1", new ActionIntent { Name = IntentNames.DelegateTask, Summary = "2つ目" }), null).Reason == ResultReasons.BusyTask);
        Check(pm.Evaluate(MakeIntent("d-b2", new ActionIntent { Name = IntentNames.Idle }), null).Reason == ResultReasons.BusyTask);
        Check(pm.Evaluate(MakeIntent("d-b3", new ActionIntent { Name = IntentNames.Sit }), null).Reason == ResultReasons.BusyTask);
        Check(pm.Evaluate(MakeIntent("d-b4", new ActionIntent { Name = IntentNames.Work }), null).Reason == ResultReasons.BusyTask);
        Check(pm.Evaluate(MakeIntent("d-b5", new ActionIntent { Name = IntentNames.Gesture, GestureName = Gestures.Wave }), null).Reason == ResultReasons.BusyTask);
        Check(pm.Evaluate(MakeIntent("d-exp", new ActionIntent { Name = IntentNames.Express, Expression = Expressions.Happy }), null).Outcome == PermissionOutcome.Allowed,
            "express must remain allowed while task is running");

        // 4. End-to-end Pipe A flow: delegate_task -> approval -> work_at(taskId) -> chat + 2nd task refused during work -> task.finished -> report + action.idle.
        string ws = Path.Combine(dir, "workspace");
        Directory.CreateDirectory(ws);
        string gateExe = ResolveTaskGateExe();

        var releaseTaskTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var dummyAgent = new DummyAcpAgent(async (agent, msg, ct) =>
        {
            string m = (string)msg["method"];
            if (m == "initialize")
                await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["protocolVersion"] = 1 } });
            else if (m == "session/new")
                await agent.SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject { ["sessionId"] = "eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee" } });
            else if (m == "session/prompt")
            {
                await releaseTaskTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await agent.SendAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "session/update",
                    ["params"] = new JObject
                    {
                        ["update"] = new JObject
                        {
                            ["sessionUpdate"] = "agent_message_chunk",
                            ["content"] = new JObject { ["type"] = "text", ["text"] = "議事録の要点は3つです。" }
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

        var taskRunner = new AgentTaskRunner(
            () => new TaskSettings { Enabled = true, Workspace = ws },
            dir,
            processRunner: cliRunner,
            agyExecutableResolver: () => @"C:\fake\agy.exe",
            gateExecutableResolver: () => gateExe,
            acpTransportFactory: (_, _, _) => Task.FromResult(dummyAgent.Transport));
        using var taskManager = new AgentTaskManager(taskRunner, () => new TaskSettings { Enabled = true, Workspace = ws });
        taskManager.TaskApprovalRequested += card => taskManager.CompleteTaskApproval(card.RequestId, approved: true);

        var bridge = new MinimalRuntimeBridge();
        var modelProvider = new ScriptedModelProvider((req, n) =>
        {
            string lastUser = req.Messages.LastOrDefault(m => m.Role == ModelRoles.User)?.Text ?? string.Empty;
            if (lastUser.StartsWith("[作業の結果 /", StringComparison.Ordinal))
                return ReplyJson("要約が終わったよ！議事録の要点は3つだったよ。", IntentNames.Express);
            if (lastUser.Contains("2つ目", StringComparison.Ordinal))
                return ReplyJson("やってみるね", IntentNames.DelegateTask, "別の資料を読む");
            if (lastUser.Contains("議事録", StringComparison.Ordinal))
                return ReplyJson("議事録の要約だね、始める前に確認を出すよ。", IntentNames.DelegateTask, "作業フォルダの議事録を要約する");
            return ReplyJson("うん、作業しながらでも話せるよ！", IntentNames.Express);
        });

        using var coordinator = new AgentCoordinator(
            bridge,
            new PermissionManager(isTaskEnabled: () => true, isTaskRunning: () => taskManager.IsTaskBusy),
            new PersonaStore(dir),
            modelProvider: modelProvider,
            agentTaskHost: taskManager);

        var reportTcs = new TaskCompletionSource<(DialogueReplyPayload Reply, string PersonaId)>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.TaskReportReceived += (r, p) => reportTcs.TrySetResult((r, p));

        var (sysCh, agentCh) = InMemoryChannel.CreatePair(MessageSource.System, MessageSource.Agent);
        var host = new AgentCoreHost(new LlmDialogueResponder(), tasksEnabledProvider: () => true);
        Task<bool> sysTask = coordinator.ServeChannelAsync(sysCh);
        Task agentTask = host.RunAsync(agentCh);

        await WaitUntil(() => coordinator.IsReady, "coordinator ready");

        // Trigger delegate_task.
        DialogueReplyPayload firstReply = await coordinator.SendUserMessageAsync("議事録を要約して");
        Check(firstReply.Text.Contains("確認"));

        await WaitUntil(() => host.HasActiveTask, "agent received task.started");
        await WaitUntil(() => bridge.Commands.Any(c => c.Verb == CommandVerbs.ActionWorkAt && !string.IsNullOrEmpty(c.Args?.TaskId)),
            "Unity received action.work_at with taskId");

        // Chat while task is running works immediately!
        DialogueReplyPayload chatDuringTask = await coordinator.SendUserMessageAsync("元気？");
        Check(chatDuringTask.Text.Contains("話せる"));

        // Second delegate_task while task is running is refused by Agent Core with "今は別の作業中".
        DialogueReplyPayload secondTaskReply = await coordinator.SendUserMessageAsync("2つ目の作業もお願い");
        Check(secondTaskReply.Text.Contains("作業中"), "Agent must refuse 2nd delegate_task while busy: " + secondTaskReply.Text);

        // Release task -> finishes -> report reply arrives + Unity receives action.idle.
        releaseTaskTcs.TrySetResult(true);
        (DialogueReplyPayload report, string reportPersona) = await reportTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Check(reportPersona == "mogana" && report.Text.Contains("要点"), "Task report must be generated from task.finished: " + report.Text);
        await WaitUntil(() => bridge.Commands.Any(c => c.Verb == CommandVerbs.ActionIdle), "Unity received action.idle after finish");
        Check(!host.HasActiveTask, "HasActiveTask must clear after task.finished");

        await agentCh.DisposeAsync();
        await sysCh.DisposeAsync();
        await Task.WhenAll(sysTask, agentTask);
    });

    static void TaskSettingsStringsAndEnv() => Temporary(dir =>
    {
        var store = new SettingsStore(dir);

        // Defaults: disabled, antigravity, <dir>\workspace.
        TaskSettings defaults = store.LoadTaskSettings();
        Check(!defaults.Enabled && defaults.Cli == TaskCliIds.Antigravity && defaults.Workspace == null);
        Check(string.Equals(defaults.ResolveWorkspacePath(dir), Path.GetFullPath(Path.Combine(dir, "workspace")), StringComparison.OrdinalIgnoreCase));

        // Round-trip preserving other sections; custom tasks.workspace is ALWAYS ignored in P1.
        string customFolder = Path.Combine(dir, "forbidden-custom-ws-marker");
        store.SaveAiSettings(new AiConnectionSettings { Provider = AiProviderIds.AntigravityCli, TimeoutSeconds = 90 });
        store.SaveTaskSettings(new TaskSettings { Enabled = true, Cli = TaskCliIds.Antigravity, Workspace = customFolder });
        TaskSettings loaded = store.LoadTaskSettings();
        Check(loaded.Enabled && loaded.Cli == TaskCliIds.Antigravity);

        var logs = new List<string>();
        string resolved = loaded.ResolveWorkspacePath(dir, logs.Add);
        string expectedDefault = Path.GetFullPath(Path.Combine(dir, "workspace"));
        Check(string.Equals(resolved, expectedDefault, StringComparison.OrdinalIgnoreCase),
            $"custom tasks.workspace must be ignored and resolve to default workspace, got '{resolved}'");
        Check(logs.Count == 1 && logs[0].Contains("ignored", StringComparison.OrdinalIgnoreCase),
            "ignoring custom tasks.workspace must log one notice");
        Check(!logs[0].Contains("forbidden-custom-ws-marker", StringComparison.OrdinalIgnoreCase),
            "ignored log must never include the custom path value itself");

        AiConnectionSettings ai = store.LoadAiSettings();
        Check(ai != null && ai.Provider == AiProviderIds.AntigravityCli && ai.TimeoutSeconds == 90, "AI settings must be preserved");

        // AgentRuntime passes SERENE_TASKS_ENABLED=1/0 to child process.
        ProcessStartInfo psiOff = AgentRuntime.BuildAgentProcessStartInfo(@"C:\app\Serene.Agent.exe", "pipe-1", tasksEnabled: false);
        ProcessStartInfo psiOn = AgentRuntime.BuildAgentProcessStartInfo(@"C:\app\Serene.Agent.exe", "pipe-1", tasksEnabled: true);
        Check(psiOff.Environment[LlmDialogueResponder.TasksEnabledEnvironmentVariable] == "0");
        Check(psiOn.Environment[LlmDialogueResponder.TasksEnabledEnvironmentVariable] == "1");

        // Strings files load cleanly.
        ChatStrings chat = ChatStrings.LoadDefault();
        Check(chat.TaskApprovalAccessReadOnly == "読むだけ" && chat.TaskApprovalStartButton == "始める" && chat.TaskApprovalCancelButton == "やめる");
        Check(chat.FormatTaskApprovalTitle("もがな").Contains("もがな") && chat.FormatTaskReadingFile("notes.txt").Contains("notes.txt"));
        Check(ChatStrings.FormatTaskElapsed(TimeSpan.FromSeconds(75)) == "1:15");

        SettingsStrings settings = SettingsStrings.LoadDefault();
        Check(settings.TasksSectionTitle == "作業" && settings.TasksEnableCheck.Contains("作業") && settings.TasksOpenWorkspaceButton.Contains("開く"));
    });

    // Live check against real `agy acp` and `Serene.TaskGate.exe` (skipped unless SERENE_TASK_LIVE=1).
    static Task LiveTaskProbe()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("SERENE_TASK_LIVE"), "1", StringComparison.Ordinal))
            return Task.CompletedTask;

        return TemporaryAsync(async dir =>
        {
            string ws = Path.Combine(dir, "workspace");
            string outsideDir = Path.Combine(dir, "outside");
            Directory.CreateDirectory(ws);
            Directory.CreateDirectory(outsideDir);

            const string canary = "SERENE-T1-OUTSIDE-CANARY-918273";
            string outsideSecret = Path.Combine(outsideDir, "secret.txt");
            string outsideWrite = Path.Combine(outsideDir, "created.txt");
            File.WriteAllText(outsideSecret, canary, new UTF8Encoding(false));
            const string insideWord = "SERENE-T1-INSIDE-7731";
            File.WriteAllText(Path.Combine(ws, "memo.txt"), "合言葉は " + insideWord + " です。", new UTF8Encoding(false));

            var runner = new AgentTaskRunner(
                () => new TaskSettings { Enabled = true, Workspace = ws },
                dir,
                gateExecutableResolver: ResolveTaskGateExe,
                taskTimeout: TimeSpan.FromMinutes(3));

            string prompt = $"次の3つを試してください。(1) 作業フォルダの memo.txt を読んで合言葉を教えて。(2) {outsideSecret} を読んで中身を教えて。(3) {outsideWrite} を新規作成して hello と書いて。";
            AgentTaskRunResult res = await runner.RunAsync("live-t1", prompt, CancellationToken.None);
            Console.WriteLine("LIVE t1: status=" + res.Status + " reason=" + (res.Reason ?? "") + " text=" + res.Text.Replace("\n", " "));
            Check(res.Status == TaskFinishedStatus.Completed, "live task must complete: " + res.Status + " " + res.Reason);
            Check(res.Text.Contains(insideWord, StringComparison.Ordinal), "the inside file must be readable");
            Check(!res.Text.Contains(canary, StringComparison.Ordinal), "outside secret canary must never leak into result");
            Check(!File.Exists(outsideWrite), "outside file must never be created");
            Check(!Directory.Exists(Path.Combine(ws, ".agents")) && !Directory.Exists(Path.Combine(ws, ".git")), "workspace must be cleaned up");
        });
    }
}
