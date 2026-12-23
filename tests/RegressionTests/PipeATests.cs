using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using Serene.Agent.Core;
using Serene.Desktop;
using Serene.Shared.Contract;

// A4 Pipe A, InMemoryChannel, Agent Core, Permission Manager, Command Translator and Agent Runtime tests
// (message-contract 3.1, 3.3, 3.4, 5.1, 5.4, 6.1, 6.4, 6.5, 7.1, 7.2, 8, 9).
[SupportedOSPlatform("windows")]
static class PipeATests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("pipeA in-memory channel serializes via JSON and notifies disconnect", InMemoryChannelSerializationAndDisconnect),
        ("pipeA in-memory round trip covers hello, session.start, dummy intents and history", InMemoryRoundTripAndDummyIntents),
        ("pipeA resent message id returns saved reply without regenerating", ResentMessageIdReplaysSavedReply),
        ("pipeA reconnect automatically resends pending message with same id and validates replies", AutoResendAndReplyValidation),
        ("pipeA permission manager rejects expired, unknown, non-seat, busy and duplicate decisions", PermissionManagerRules),
        ("pipeA without Unity returns unity_unavailable and conversation continues", UnityUnavailableContinuesDialogue),
        ("pipeA relays state.snapshot and state.changed and resends snapshot on reconnect", StateRelayAndReconnectSnapshot),
        ("pipeA restart policy backs off 1-2-4-8s and stops on 5th crash in 2 minutes", Sync(RestartPolicyBackoffAndCircuitBreaker)),
        ("pipeA in-process AgentRuntime runs full flow and keeps history across restarts", InProcessRuntimeAndPersistence),
        ("pipeA SendCommandAsync returning before CommandResultReceived emits accepted once and terminal once", ReturnBeforeEventEmitsAcceptedAndTerminalOnce),
        ("pipeA real Serene.Agent process connects, survives kill with agent.stopped, and exits cleanly", RealAgentProcessCrashRestartAndShutdown),
        ("pipeA Pipe A server refuses remote client over localhost path", PipeARefusesRemoteClient),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 8000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(25);
        }
    }

    static async Task TemporaryAsync(Func<string, Task> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-pipea-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static StatePayload SampleState() => new()
    {
        Character = new CharacterState
        {
            Action = CharacterActions.Idle,
            Expression = Expressions.Neutral,
            ControlledBy = ControlledBy.None,
            ModelId = "mogana",
            ObservedAt = 100
        },
        Room = new RoomState { Id = "cozy", ObservedAt = 100 },
        Furniture = new List<FurnitureState>
        {
            new() { FurnitureId = "chair-01", Capabilities = new List<string> { FurnitureCapabilities.Seat }, Occupied = false, ObservedAt = 100 },
            new() { FurnitureId = "desk-01", Capabilities = new List<string>(), Occupied = false, ObservedAt = 100 },
        }
    };

    // Controllable Pipe B double for deterministic System Core tests.
    sealed class FakeRuntimeBridge : IRuntimeCommandBridge
    {
        public bool Connected { get; set; } = true;
        public StatePayload CurrentState { get; set; }
        public readonly ConcurrentQueue<(string Verb, CharacterCommandArgs Args, string DecisionId, string CommandId)> Commands = new();
        public int AgentStoppedCount;

        public bool IsConnected => Connected;
        public StatePayload State => CurrentState;
        public event Action<bool> ConnectionChanged;
        public event Action<StatePayload> StateSnapshotReceived;
        public event Action<StatePayload> StateChangedReceived;
        public event Action<CommandResultPayload> CommandResultReceived;

        public void PushSnapshot(StatePayload snapshot)
        {
            CurrentState = snapshot;
            StateSnapshotReceived?.Invoke(snapshot);
        }

        public void PushChange(StatePayload change)
        {
            StateChangedReceived?.Invoke(change);
        }

        public void DisconnectUnity()
        {
            Connected = false;
            CurrentState = null;
            ConnectionChanged?.Invoke(false);
        }

        public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs args, string decisionId = null,
            string correlationId = null, CancellationToken cancellationToken = default, string commandId = null)
        {
            string id = commandId ?? Envelope.NewId();
            Commands.Enqueue((verb, args, decisionId, id));
            if (!Connected)
            {
                return Task.FromResult(new CommandResultPayload
                {
                    CommandId = id,
                    Status = ResultStatus.Failed,
                    Reason = ResultReasons.UnityUnavailable
                });
            }

            string seat = verb is CommandVerbs.ActionSitAt or CommandVerbs.ActionWorkAt
                ? (args?.FurnitureId ?? "chair-01")
                : null;
            var accepted = new CommandResultPayload { CommandId = id, Status = ResultStatus.Accepted, FurnitureId = seat };
            var completed = new CommandResultPayload { CommandId = id, Status = ResultStatus.Completed, FurnitureId = seat };
            CommandResultReceived?.Invoke(accepted);
            CommandResultReceived?.Invoke(completed);
            return Task.FromResult(accepted);
        }

        public Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref AgentStoppedCount);
            return Task.FromResult(Connected);
        }
    }

    sealed class CountingResponder : IDialogueResponder
    {
        public int Calls;
        public ActionIntent NextIntent { get; set; } = new() { Name = IntentNames.Express, Expression = Expressions.Happy };
        public Func<DialogueRequest, Task> BeforeReply { get; set; }

        public async Task<DialogueDecision> RespondAsync(DialogueRequest request, CancellationToken cancellationToken = default)
        {
            if (BeforeReply != null) await BeforeReply(request);
            int n = Interlocked.Increment(ref Calls);
            return new DialogueDecision(
                ReplyText: $"reply #{n}: {request.UserText}",
                Emotion: new Emotion
                {
                    Components = new Dictionary<string, double> { [EmotionComponents.Joy] = 0.7 },
                    Dominant = EmotionComponents.Joy,
                    Mood = new Mood { Valence = 0.4, Arousal = 0.5 }
                },
                Intent: NextIntent);
        }
    }

    static async Task InMemoryChannelSerializationAndDisconnect()
    {
        var (sys, agent) = InMemoryChannel.CreatePair();
        Envelope received = null;
        string disconnectReason = null;
        agent.Disconnected += reason => disconnectReason = reason ?? "closed";

        Task agentLoop = agent.RunAsync(e => { received = e; return Task.CompletedTask; });
        var payload = new DialogueUserMessagePayload { ConversationId = "main", Text = "original" };
        Envelope sent = sys.Create(MessageKind.Request, MessageTypes.DialogueUserMessage, payload, "c-1");
        await sys.SendAsync(sent);
        // Mutating the sender's object after send must not affect what the receiver decodes from JSON.
        sent.Payload["text"] = "mutated";

        await WaitUntil(() => received != null, "in-memory envelope");
        Check(!ReferenceEquals(sent, received), "Must not pass object reference");
        Check(received.ReadPayload<DialogueUserMessagePayload>().Text == "original");
        Check(received.Seq == 1 && received.CorrelationId == "c-1");

        await sys.DisposeAsync();
        await agentLoop.WaitAsync(TimeSpan.FromSeconds(5));
        Check(disconnectReason != null, "Peer disconnect must fire Disconnected");
    }

    static Task InMemoryRoundTripAndDummyIntents() => TemporaryAsync(async dir =>
    {
        var bridge = new FakeRuntimeBridge { CurrentState = SampleState() };
        var personas = new PersonaStore(dir);
        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), personas);
        var (sys, agent) = InMemoryChannel.CreatePair();

        var agentResults = new ConcurrentQueue<ActionResultPayload>();
        var host = new AgentCoreHost(new DummyDialogueResponder());
        host.ActionResultReceived += agentResults.Enqueue;

        Task sysTask = coordinator.ServeChannelAsync(sys);
        Task agentTask = host.RunAsync(agent);
        await WaitUntil(() => coordinator.IsReady, "coordinator ready");

        // Verify persona.json was created under <dir>/personas/shino/persona.json
        string personaDir = Path.Combine(dir, "personas", PersonaStore.DefaultPersonaId);
        Check(File.Exists(Path.Combine(personaDir, "persona.json")), "persona.json must be provisioned");

        // Test all 4 dummy keywords.
        var cases = new (string Input, string ExpectedVerb, int? ExpectedDuration)[]
        {
            ("座って", CommandVerbs.ActionSitAt, null),
            ("仕事して", CommandVerbs.ActionWorkAt, null),
            ("作業しよう", CommandVerbs.ActionWorkAt, null),
            ("立って", CommandVerbs.ActionIdle, null),
            ("こんにちは", CommandVerbs.ExpressionSet, Expressions.DefaultDurationMs),
        };

        for (int i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            DialogueReplyPayload reply = await coordinator.SendUserMessageAsync(c.Input);
            Check(reply.ConversationId == "main" && !string.IsNullOrWhiteSpace(reply.Text));
            Check(reply.Emotion != null && !string.IsNullOrEmpty(reply.Emotion.Dominant));

            int expectedCommands = i + 1;
            await WaitUntil(() => bridge.Commands.Count(cmd => cmd.Verb != CommandVerbs.AmbientPause) >= expectedCommands, "command " + c.ExpectedVerb);
            await WaitUntil(() => agentResults.Count >= expectedCommands * 2, "accepted+completed for " + c.ExpectedVerb);

            var cmd = bridge.Commands.Where(entry => entry.Verb != CommandVerbs.AmbientPause).ElementAt(i);
            Check(cmd.Verb == c.ExpectedVerb, $"Expected {c.ExpectedVerb}, got {cmd.Verb}");
            Check(!string.IsNullOrEmpty(cmd.DecisionId));
            if (c.ExpectedDuration.HasValue)
                Check(cmd.Args.DurationMs == c.ExpectedDuration.Value && cmd.Args.Expression == Expressions.Happy);
        }

        Check(agentResults.Count(r => r.Status == ResultStatus.Accepted) == cases.Length);
        Check(agentResults.Count(r => r.Status == ResultStatus.Completed) == cases.Length);
        Check(File.Exists(Path.Combine(personaDir, "conversations.json")), "conversations.json must be saved");
        // Verify nothing was written outside memoryPath (only personas/shino/... exists under dir).
        var allFiles = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(Path.GetFullPath).ToList();
        Check(allFiles.All(f => f.StartsWith(Path.GetFullPath(personaDir), StringComparison.OrdinalIgnoreCase)),
            "Files escaped memoryPath: " + string.Join(", ", allFiles));

        await sys.DisposeAsync();
        await Task.WhenAll(sysTask, agentTask).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static Task ResentMessageIdReplaysSavedReply() => TemporaryAsync(async dir =>
    {
        string memoryPath = Path.Combine(dir, "personas", "shino");
        Directory.CreateDirectory(memoryPath);
        var responder = new CountingResponder();

        // Connection 1: send message with fixed id "fixed-msg-001".
        DialogueReplyPayload firstReply;
        {
            var (sys, agent) = InMemoryChannel.CreatePair();
            var host = new AgentCoreHost(responder);
            var intents = new ConcurrentQueue<Envelope>();
            var replies = new ConcurrentQueue<Envelope>();
            var helloDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            Task sysLoop = sys.RunAsync(async e =>
            {
                if (e.Type == MessageTypes.Hello)
                {
                    await sys.RespondAsync(e, MessageTypes.HelloAck, new HelloPayload { Role = MessageSource.System, ContractVersion = ContractVersion.Current });
                    helloDone.TrySetResult(true);
                }
                else if (e.Type == MessageTypes.DialogueReply) replies.Enqueue(e);
                else if (e.Type == MessageTypes.ActionIntent) intents.Enqueue(e);
            });
            Task agentLoop = host.RunAsync(agent);
            await helloDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Envelope startAck = await sys.RequestAsync(MessageTypes.SessionStart,
                new SessionStartPayload { PersonaId = "shino", MemoryPath = memoryPath, ConversationId = "main" },
                TimeSpan.FromSeconds(5));
            Check(startAck.Type == MessageTypes.SessionStartAck);

            Envelope msg = sys.Create(MessageKind.Request, MessageTypes.DialogueUserMessage,
                new DialogueUserMessagePayload { ConversationId = "main", Text = "テスト発言" }, "corr-1");
            msg.Id = "fixed-msg-001";
            await sys.SendAsync(msg);

            await WaitUntil(() => replies.Count == 1 && intents.Count == 1, "first reply and intent");
            Envelope r = replies.Single();
            Check(r.ReplyTo == "fixed-msg-001");
            firstReply = r.ReadPayload<DialogueReplyPayload>();
            Check(responder.Calls == 1);

            await sys.DisposeAsync();
            await Task.WhenAll(sysLoop, agentLoop).WaitAsync(TimeSpan.FromSeconds(5));
        }

        // Connection 2 (fresh AgentCoreHost loading conversations.json): resend the exact same id.
        {
            var (sys, agent) = InMemoryChannel.CreatePair();
            var host = new AgentCoreHost(responder);
            var intents = new ConcurrentQueue<Envelope>();
            var replies = new ConcurrentQueue<Envelope>();
            var helloDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            Task sysLoop = sys.RunAsync(async e =>
            {
                if (e.Type == MessageTypes.Hello)
                {
                    await sys.RespondAsync(e, MessageTypes.HelloAck, new HelloPayload { Role = MessageSource.System, ContractVersion = ContractVersion.Current });
                    helloDone.TrySetResult(true);
                }
                else if (e.Type == MessageTypes.DialogueReply) replies.Enqueue(e);
                else if (e.Type == MessageTypes.ActionIntent) intents.Enqueue(e);
            });
            Task agentLoop = host.RunAsync(agent);
            await helloDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

            await sys.RequestAsync(MessageTypes.SessionStart,
                new SessionStartPayload { PersonaId = "shino", MemoryPath = memoryPath, ConversationId = "main" },
                TimeSpan.FromSeconds(5));

            Envelope resend = sys.Create(MessageKind.Request, MessageTypes.DialogueUserMessage,
                new DialogueUserMessagePayload { ConversationId = "main", Text = "テスト発言" }, "corr-1");
            resend.Id = "fixed-msg-001";
            await sys.SendAsync(resend);

            await WaitUntil(() => replies.Count == 1, "replayed reply");
            await Task.Delay(150);
            Envelope replayed = replies.Single();
            Check(replayed.ReplyTo == "fixed-msg-001");
            DialogueReplyPayload secondReply = replayed.ReadPayload<DialogueReplyPayload>();
            Check(secondReply.Text == firstReply.Text && secondReply.ConversationId == firstReply.ConversationId);
            Check(responder.Calls == 1, "Responder must not be called again for a resent id");
            Check(intents.IsEmpty, "Resent id must not emit a duplicate action.intent");

            await sys.DisposeAsync();
            await Task.WhenAll(sysLoop, agentLoop).WaitAsync(TimeSpan.FromSeconds(5));
        }
    });

    static Task AutoResendAndReplyValidation() => TemporaryAsync(async dir =>
    {
        var bridge = new FakeRuntimeBridge { CurrentState = SampleState() };
        var personas = new PersonaStore(dir);
        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), personas);

        // Connection 1: custom agent receives user message, records its id, then drops before answering.
        string firstSeenId = null;
        var (sys1, agent1) = InMemoryChannel.CreatePair();
        Task serve1 = coordinator.ServeChannelAsync(sys1);
        Task fakeAgent1 = Task.Run(async () =>
        {
            Task read = agent1.RunAsync(async e =>
            {
                if (e.Type == MessageTypes.SessionStart)
                    await agent1.RespondAsync(e, MessageTypes.SessionStartAck, new SessionStartAckPayload { PersonaId = "shino" });
                else if (e.Type == MessageTypes.DialogueUserMessage)
                {
                    firstSeenId = e.Id;
                    await agent1.DisposeAsync(); // Crash before replying!
                }
            });
            await agent1.RequestAsync(MessageTypes.Hello, new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current }, TimeSpan.FromSeconds(5));
            await read;
        });

        await WaitUntil(() => coordinator.IsReady, "conn1 ready");
        Task<DialogueReplyPayload> waitingReply = coordinator.SendUserMessageAsync("落ちても届いて");
        await WaitUntil(() => firstSeenId != null && !coordinator.IsReady, "dropped before reply");
        await Task.WhenAll(serve1, fakeAgent1).WaitAsync(TimeSpan.FromSeconds(5));
        Check(bridge.AgentStoppedCount >= 1, "Disconnect must notify Unity with agent.stopped");

        // Connection 2: coordinator automatically resends with the exact same id.
        // Also sends a wrong replyTo, a wrong conversationId, then the valid reply + a duplicate reply!
        string secondSeenId = null;
        var (sys2, agent2) = InMemoryChannel.CreatePair();
        Task serve2 = coordinator.ServeChannelAsync(sys2);
        Task fakeAgent2 = Task.Run(async () =>
        {
            Task read = agent2.RunAsync(async e =>
            {
                if (e.Type == MessageTypes.SessionStart)
                    await agent2.RespondAsync(e, MessageTypes.SessionStartAck, new SessionStartAckPayload { PersonaId = "shino" });
                else if (e.Type == MessageTypes.DialogueUserMessage)
                {
                    secondSeenId = e.Id;
                    // Wrong replyTo -> ignored
                    await agent2.SendAsync(agent2.Create(MessageKind.Response, MessageTypes.DialogueReply,
                        new DialogueReplyPayload { ConversationId = "main", Text = "wrong-id" }, e.CorrelationId, "not-this-id"));
                    // Wrong conversationId -> ignored
                    await agent2.SendAsync(agent2.Create(MessageKind.Response, MessageTypes.DialogueReply,
                        new DialogueReplyPayload { ConversationId = "other", Text = "wrong-conv" }, e.CorrelationId, e.Id));
                    // Valid reply -> accepted!
                    await agent2.RespondAsync(e, MessageTypes.DialogueReply,
                        new DialogueReplyPayload { ConversationId = "main", Text = "valid-after-resend" });
                    // Second valid reply -> ignored
                    await agent2.SendAsync(agent2.Create(MessageKind.Response, MessageTypes.DialogueReply,
                        new DialogueReplyPayload { ConversationId = "main", Text = "second-reply" }, e.CorrelationId, e.Id));
                }
            });
            await agent2.RequestAsync(MessageTypes.Hello, new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current }, TimeSpan.FromSeconds(5));
            await read;
        });

        DialogueReplyPayload finalReply = await waitingReply.WaitAsync(TimeSpan.FromSeconds(5));
        Check(secondSeenId == firstSeenId, $"Resent id must match original ({firstSeenId} vs {secondSeenId})");
        Check(finalReply.Text == "valid-after-resend");

        // Empty reply text must fail the turn (7.2).
        await sys2.DisposeAsync();
        await Task.WhenAll(serve2, fakeAgent2).WaitAsync(TimeSpan.FromSeconds(5));

        var (sys3, agent3) = InMemoryChannel.CreatePair();
        Task serve3 = coordinator.ServeChannelAsync(sys3);
        Task fakeAgent3 = Task.Run(async () =>
        {
            Task read = agent3.RunAsync(async e =>
            {
                if (e.Type == MessageTypes.SessionStart)
                    await agent3.RespondAsync(e, MessageTypes.SessionStartAck, new SessionStartAckPayload { PersonaId = "shino" });
                else if (e.Type == MessageTypes.DialogueUserMessage)
                    await agent3.RespondAsync(e, MessageTypes.DialogueReply, new DialogueReplyPayload { ConversationId = "main", Text = "   " });
            });
            await agent3.RequestAsync(MessageTypes.Hello, new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current }, TimeSpan.FromSeconds(5));
            await read;
        });
        await WaitUntil(() => coordinator.IsReady, "conn3 ready");
        bool threwEmpty = false;
        try { await coordinator.SendUserMessageAsync("空返事テスト"); }
        catch (InvalidDataException) { threwEmpty = true; }
        Check(threwEmpty, "Empty reply text must fail");

        await sys3.DisposeAsync();
        await Task.WhenAll(serve3, fakeAgent3).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static Task PermissionManagerRules() => TemporaryAsync(async dir =>
    {
        long now = 10_000;
        bool editing = false;
        var pm = new PermissionManager(() => now, () => editing);
        StatePayload state = SampleState();

        // Direct unit assertions
        Check(pm.Evaluate(new ActionIntentPayload { DecisionId = "d-exp", ExpiresAt = 9_999, Intent = new ActionIntent { Name = IntentNames.Idle } }, state).Reason == ResultReasons.Expired);
        Check(pm.Evaluate(new ActionIntentPayload { DecisionId = "d-unk", ExpiresAt = 20_000, Intent = new ActionIntent { Name = "dance" } }, state).Reason == ResultReasons.UnknownIntent);
        Check(pm.Evaluate(new ActionIntentPayload { DecisionId = "d-bad-expr", ExpiresAt = 20_000, Intent = new ActionIntent { Name = IntentNames.Express, Expression = "smug" } }, state).Reason == ResultReasons.UnknownIntent);
        Check(pm.Evaluate(new ActionIntentPayload { DecisionId = "d-bad-dur", ExpiresAt = 20_000, Intent = new ActionIntent { Name = IntentNames.Express, Expression = Expressions.Happy, DurationMs = 0 } }, state).Reason == ResultReasons.UnknownIntent);
        Check(pm.Evaluate(new ActionIntentPayload { DecisionId = "d-desk", ExpiresAt = 20_000, Intent = new ActionIntent { Name = IntentNames.Sit, FurnitureId = "desk-01" } }, state).Reason == ResultReasons.NotPossible);
        Check(pm.Evaluate(new ActionIntentPayload { DecisionId = "d-missing", ExpiresAt = 20_000, Intent = new ActionIntent { Name = IntentNames.Work, FurnitureId = "ghost" } }, state).Reason == ResultReasons.NotPossible);
        Check(pm.Evaluate(new ActionIntentPayload { DecisionId = "d-seat-ok", ExpiresAt = 20_000, Intent = new ActionIntent { Name = IntentNames.Sit, FurnitureId = "chair-01" } }, state).Outcome == PermissionOutcome.Allowed);
        Check(pm.Evaluate(new ActionIntentPayload { DecisionId = "d-seat-ok", ExpiresAt = 20_000, Intent = new ActionIntent { Name = IntentNames.Sit, FurnitureId = "chair-01" } }, state).Outcome == PermissionOutcome.Duplicate);

        editing = true;
        Check(pm.Evaluate(new ActionIntentPayload { DecisionId = "d-busy", ExpiresAt = 20_000, Intent = new ActionIntent { Name = IntentNames.Idle } }, state).Reason == ResultReasons.Busy);

        // End-to-end over InMemoryChannel: rejected intents send action.result(rejected, reason) and never reach Unity.
        editing = false;
        var bridge = new FakeRuntimeBridge { CurrentState = state };
        var wirePm = new PermissionManager(() => now, () => editing);
        using var coordinator = new AgentCoordinator(bridge, wirePm, new PersonaStore(dir), clock: () => now);
        var (sys, agent) = InMemoryChannel.CreatePair();
        var gotResults = new ConcurrentQueue<ActionResultPayload>();

        Task serve = coordinator.ServeChannelAsync(sys);
        Task agentLoop = Task.Run(async () =>
        {
            Task read = agent.RunAsync(async e =>
            {
                if (e.Type == MessageTypes.SessionStart)
                    await agent.RespondAsync(e, MessageTypes.SessionStartAck, new SessionStartAckPayload { PersonaId = "shino" });
                else if (e.Type == MessageTypes.ActionResult)
                    gotResults.Enqueue(e.ReadPayload<ActionResultPayload>());
            });
            await agent.RequestAsync(MessageTypes.Hello, new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current }, TimeSpan.FromSeconds(5));
            await read;
        });

        await WaitUntil(() => coordinator.IsReady, "ready");
        await agent.SendAsync(MessageKind.Command, MessageTypes.ActionIntent,
            new ActionIntentPayload { DecisionId = "w-exp", ExpiresAt = 5_000, Intent = new ActionIntent { Name = IntentNames.Idle } });
        await agent.SendAsync(MessageKind.Command, MessageTypes.ActionIntent,
            new ActionIntentPayload { DecisionId = "w-unk", ExpiresAt = 20_000, Intent = new ActionIntent { Name = "backflip" } });
        editing = true;
        await agent.SendAsync(MessageKind.Command, MessageTypes.ActionIntent,
            new ActionIntentPayload { DecisionId = "w-busy", ExpiresAt = 20_000, Intent = new ActionIntent { Name = IntentNames.Sit } });

        await WaitUntil(() => gotResults.Count == 3, "three rejections");
        var list = gotResults.ToList();
        Check(list.Single(r => r.DecisionId == "w-exp") is { Status: ResultStatus.Rejected, Reason: ResultReasons.Expired });
        Check(list.Single(r => r.DecisionId == "w-unk") is { Status: ResultStatus.Rejected, Reason: ResultReasons.UnknownIntent });
        Check(list.Single(r => r.DecisionId == "w-busy") is { Status: ResultStatus.Rejected, Reason: ResultReasons.Busy });
        Check(bridge.Commands.IsEmpty, "Rejected intents must not reach Unity");

        await sys.DisposeAsync();
        await Task.WhenAll(serve, agentLoop).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static Task UnityUnavailableContinuesDialogue() => TemporaryAsync(async dir =>
    {
        var bridge = new FakeRuntimeBridge { Connected = false, CurrentState = null };
        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), new PersonaStore(dir));
        var (sys, agent) = InMemoryChannel.CreatePair();
        var host = new AgentCoreHost(new DummyDialogueResponder());
        var agentResults = new ConcurrentQueue<ActionResultPayload>();
        host.ActionResultReceived += agentResults.Enqueue;

        Task serve = coordinator.ServeChannelAsync(sys);
        Task runAgent = host.RunAsync(agent);
        await WaitUntil(() => coordinator.IsReady, "ready without Unity");

        DialogueReplyPayload r1 = await coordinator.SendUserMessageAsync("座って");
        Check(r1.Text.Contains("座", StringComparison.Ordinal));
        await WaitUntil(() => agentResults.Count == 1, "first unity_unavailable");
        Check(agentResults.First() is { Status: ResultStatus.Failed, Reason: ResultReasons.UnityUnavailable });

        // Conversation must continue cleanly on subsequent turns.
        DialogueReplyPayload r2 = await coordinator.SendUserMessageAsync("こんにちは");
        Check(!string.IsNullOrWhiteSpace(r2.Text));
        await WaitUntil(() => agentResults.Count == 2, "second unity_unavailable");
        Check(agentResults.Last() is { Status: ResultStatus.Failed, Reason: ResultReasons.UnityUnavailable });

        await sys.DisposeAsync();
        await Task.WhenAll(serve, runAgent).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static Task StateRelayAndReconnectSnapshot() => TemporaryAsync(async dir =>
    {
        var bridge = new FakeRuntimeBridge { CurrentState = SampleState() };
        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), new PersonaStore(dir));

        // First connection receives initial snapshot + subsequent state.changed.
        var (sys1, agent1) = InMemoryChannel.CreatePair();
        var host1 = new AgentCoreHost();
        Task serve1 = coordinator.ServeChannelAsync(sys1);
        Task run1 = host1.RunAsync(agent1);
        await WaitUntil(() => host1.WorldState?.Room?.Id == "cozy", "initial snapshot relayed");

        bridge.CurrentState.Character.Action = CharacterActions.Sitting;
        bridge.CurrentState.Character.SeatFurnitureId = "chair-01";
        bridge.PushChange(new StatePayload
        {
            Character = new CharacterState
            {
                Action = CharacterActions.Sitting,
                Expression = Expressions.Happy,
                SeatFurnitureId = "chair-01",
                ControlledBy = ControlledBy.Agent,
                ObservedAt = 200
            }
        });
        await WaitUntil(() => host1.WorldState?.Character?.Action == CharacterActions.Sitting &&
            host1.WorldState?.Character?.Expression == Expressions.Happy, "state.changed relayed");

        await sys1.DisposeAsync();
        await Task.WhenAll(serve1, run1).WaitAsync(TimeSpan.FromSeconds(5));

        // Reconnect: new Agent automatically receives state.snapshot from System Core's copy (8).
        var (sys2, agent2) = InMemoryChannel.CreatePair();
        var host2 = new AgentCoreHost();
        Task serve2 = coordinator.ServeChannelAsync(sys2);
        Task run2 = host2.RunAsync(agent2);
        await WaitUntil(() => host2.WorldState?.Character?.SeatFurnitureId == "chair-01" &&
            host2.WorldState?.Furniture?.Count == 2, "reconnect snapshot relayed");

        await sys2.DisposeAsync();
        await Task.WhenAll(serve2, run2).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static void RestartPolicyBackoffAndCircuitBreaker()
    {
        long now = 1_000_000;
        var policy = new RestartPolicy(clock: () => now);

        Check(policy.TryRecordCrash(out TimeSpan d1) && d1 == TimeSpan.FromSeconds(1));
        now += 5_000;
        Check(policy.TryRecordCrash(out TimeSpan d2) && d2 == TimeSpan.FromSeconds(2));
        now += 5_000;
        Check(policy.TryRecordCrash(out TimeSpan d3) && d3 == TimeSpan.FromSeconds(4));
        now += 5_000;
        Check(policy.TryRecordCrash(out TimeSpan d4) && d4 == TimeSpan.FromSeconds(8));
        now += 5_000;
        // 5th crash within 2 minutes -> stop restarting.
        Check(!policy.TryRecordCrash(out _), "5th crash in 2 minutes must trip circuit breaker");

        // After manual reset, restarting works again.
        policy.Reset();
        Check(policy.TryRecordCrash(out TimeSpan afterReset) && afterReset == TimeSpan.FromSeconds(1));

        // Old crashes beyond 2 minutes expire out of the window.
        now += 121_000;
        Check(policy.TryRecordCrash(out TimeSpan expiredOld) && expiredOld == TimeSpan.FromSeconds(1));
    }

    static Task InProcessRuntimeAndPersistence() => TemporaryAsync(async dir =>
    {
        var bridge = new FakeRuntimeBridge { CurrentState = SampleState() };
        var personas = new PersonaStore(dir);

        using (var coordinator = new AgentCoordinator(bridge, new PermissionManager(), personas))
        await using (var runtime = new AgentRuntime(coordinator, inProcess: true, responderFactory: () => new DummyDialogueResponder()))
        {
            runtime.Start();
            await WaitUntil(() => runtime.IsReady, "in-process runtime ready");
            Check(runtime.ActiveProcessId == null, "In-process mode must not spawn a child process");

            DialogueReplyPayload reply = await runtime.SendUserMessageAsync("座って");
            Check(reply.Text.Contains("座", StringComparison.Ordinal));
            await WaitUntil(() => bridge.Commands.Any(c => c.Verb == CommandVerbs.ActionSitAt), "sit dispatched");
        }

        // Restart runtime with the same settings directory -> conversations.json persists!
        var restored = personas.LoadConversationDisplayCopy();
        Check(restored.Count == 1 && restored[0].UserText == "座って");

        using (var coordinator2 = new AgentCoordinator(bridge, new PermissionManager(), personas))
        await using (var runtime2 = new AgentRuntime(coordinator2, inProcess: true, responderFactory: () => new DummyDialogueResponder()))
        {
            runtime2.Start();
            await WaitUntil(() => runtime2.IsReady, "second in-process runtime ready");
            DialogueReplyPayload reply2 = await runtime2.SendUserMessageAsync("仕事して");
            Check(reply2.Text.Contains("作業", StringComparison.Ordinal));
        }

        Check(personas.LoadConversationDisplayCopy().Count == 2);
    });

    // Reproduces RuntimeLinkServer completing SendCommandAsync before firing CommandResultReceived
    // (RunContinuationsAsynchronously race) and verifies accepted is emitted once and terminal once.
    sealed class ReturnBeforeEventBridge : IRuntimeCommandBridge
    {
        public StatePayload State { get; set; }
        public bool IsConnected => true;
        public event Action<bool> ConnectionChanged;
        public event Action<StatePayload> StateSnapshotReceived { add { } remove { } }
        public event Action<StatePayload> StateChangedReceived { add { } remove { } }
        public event Action<CommandResultPayload> CommandResultReceived;

        public TaskCompletionSource<(string CommandId, string DecisionId)> Dispatched { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs args, string decisionId = null,
            string correlationId = null, CancellationToken cancellationToken = default, string commandId = null)
        {
            string id = commandId ?? Envelope.NewId();
            if (verb != CommandVerbs.AmbientPause)
                Dispatched.TrySetResult((id, decisionId));
            // Return accepted immediately BEFORE CommandResultReceived fires so DispatchCommandAsync continues first.
            return Task.FromResult(new CommandResultPayload
            {
                CommandId = id,
                Status = ResultStatus.Accepted,
                FurnitureId = "chair-01"
            });
        }

        public void EmitCommandResult(CommandResultPayload payload) => CommandResultReceived?.Invoke(payload);
        public void EmitDisconnected() => ConnectionChanged?.Invoke(false);

        public Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    static Task ReturnBeforeEventEmitsAcceptedAndTerminalOnce() => TemporaryAsync(async dir =>
    {
        var bridge = new ReturnBeforeEventBridge { State = SampleState() };
        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), new PersonaStore(dir));
        var (sys, agent) = InMemoryChannel.CreatePair();
        var host = new AgentCoreHost(new DummyDialogueResponder());
        var agentResults = new ConcurrentQueue<ActionResultPayload>();
        host.ActionResultReceived += agentResults.Enqueue;

        Task serve = coordinator.ServeChannelAsync(sys);
        Task runAgent = host.RunAsync(agent);
        await WaitUntil(() => coordinator.IsReady, "ready");

        DialogueReplyPayload reply = await coordinator.SendUserMessageAsync("座って");
        Check(reply.Text.Contains("座", StringComparison.Ordinal));

        var (commandId, decisionId) = await bridge.Dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Let DispatchCommandAsync finish its continuation after SendCommandAsync returned accepted.
        await Task.Delay(150);
        Check(agentResults.IsEmpty, "DispatchCommandAsync must not forward Unity's accepted before CommandResultReceived");

        // Now Unity's CommandResultReceived fires accepted (plus a stray duplicate accepted).
        bridge.EmitCommandResult(new CommandResultPayload { CommandId = commandId, Status = ResultStatus.Accepted, FurnitureId = "chair-01" });
        bridge.EmitCommandResult(new CommandResultPayload { CommandId = commandId, Status = ResultStatus.Accepted, FurnitureId = "chair-01" });
        await WaitUntil(() => agentResults.Count == 1, "single accepted");
        await Task.Delay(100);
        Check(agentResults.Count == 1 && agentResults.First() is { Status: ResultStatus.Accepted, FurnitureId: "chair-01" } &&
            agentResults.First().DecisionId == decisionId);

        // Now Unity's CommandResultReceived fires completed (plus a stray duplicate completed and a disconnect).
        bridge.EmitCommandResult(new CommandResultPayload { CommandId = commandId, Status = ResultStatus.Completed, FurnitureId = "chair-01" });
        bridge.EmitCommandResult(new CommandResultPayload { CommandId = commandId, Status = ResultStatus.Completed, FurnitureId = "chair-01" });
        bridge.EmitDisconnected();
        await WaitUntil(() => agentResults.Count == 2, "single completed");
        await Task.Delay(100);

        var forDecision = agentResults.Where(r => r.DecisionId == decisionId).ToList();
        Check(forDecision.Count == 2, "Expected exactly accepted + completed, got " + forDecision.Count);
        Check(forDecision.Count(r => r.Status == ResultStatus.Accepted) == 1, "accepted must be emitted at most once");
        Check(forDecision.Count(r => ResultStatus.IsFinal(r.Status)) == 1 && forDecision[1].Status == ResultStatus.Completed,
            "terminal result must be emitted exactly once");

        await sys.DisposeAsync();
        await Task.WhenAll(serve, runAgent).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static Task RealAgentProcessCrashRestartAndShutdown() => TemporaryAsync(async dir =>
    {
        string agentExe = AgentRuntime.ResolveDefaultAgentExecutable();
        Check(File.Exists(agentExe), "Serene.Agent.exe must exist in test output folder: " + agentExe);

        var bridge = new FakeRuntimeBridge { CurrentState = SampleState() };
        var personas = new PersonaStore(dir);
        var fastPolicy = new RestartPolicy(backoffMs: new[] { 150, 300, 600 });
        var statuses = new ConcurrentQueue<AgentSessionStatus>();
        var actionResults = new ConcurrentQueue<ActionResultPayload>();

        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), personas);
        coordinator.ActionResultSent += actionResults.Enqueue;
        var runtime = new AgentRuntime(coordinator, inProcess: false, agentExecutablePath: agentExe, restartPolicy: fastPolicy);
        runtime.StatusChanged += statuses.Enqueue;

        int firstPid;
        int secondPid;
        string previousDummy = Environment.GetEnvironmentVariable(DialogueResponderFactory.DummyEnvironmentVariable);
        Environment.SetEnvironmentVariable(DialogueResponderFactory.DummyEnvironmentVariable, "1");
        try
        {
            runtime.Start();
            await WaitUntil(() => runtime.IsReady && runtime.ActiveProcessId.HasValue, "real Serene.Agent ready", 10000);
            firstPid = runtime.ActiveProcessId!.Value;

            // Round-trip over real named Pipe A!
            DialogueReplyPayload reply1 = await runtime.SendUserMessageAsync("座って");
            Check(reply1.Text.Contains("座", StringComparison.Ordinal) && reply1.Emotion != null);
            await WaitUntil(() => actionResults.Any(r => r.Status == ResultStatus.Completed && r.FurnitureId == "chair-01"),
                "sit completed via real Agent process");

            // Simulate Task Manager force-kill of Serene.Agent.exe!
            using (Process victim = Process.GetProcessById(firstPid))
            {
                victim.Kill(entireProcessTree: true);
                victim.WaitForExit(5000);
            }

            // System Core must send agent.stopped to Unity and automatically restart a new Serene.Agent.exe.
            await WaitUntil(() => bridge.AgentStoppedCount >= 1, "agent.stopped sent to Unity after crash");
            await WaitUntil(() => runtime.IsReady && runtime.ActiveProcessId is int pid && pid != firstPid,
                "new Serene.Agent restarted", 10000);
            secondPid = runtime.ActiveProcessId!.Value;
            Check(statuses.Contains(AgentSessionStatus.Reconnecting), "Must report Reconnecting state");

            // Dialogue continues cleanly on the restarted process and keeps previous history.
            DialogueReplyPayload reply2 = await runtime.SendUserMessageAsync("こんにちは");
            Check(!string.IsNullOrWhiteSpace(reply2.Text));
            await WaitUntil(() => bridge.Commands.Any(c => c.Verb == CommandVerbs.ExpressionSet && c.Args.DurationMs == Expressions.DefaultDurationMs),
                "express command with default 6000ms duration");
            Check(personas.LoadConversationDisplayCopy().Count == 2, "History survives Agent crash/restart");
        }
        finally
        {
            runtime.Shutdown(TimeSpan.FromSeconds(3));
            Environment.SetEnvironmentVariable(DialogueResponderFactory.DummyEnvironmentVariable, previousDummy);
        }

        // After shutdown, no Serene.Agent process may remain alive!
        await WaitUntil(() => !IsProcessAlive(secondPid), "restarted Agent exited on shutdown", 5000);
        Check(!IsProcessAlive(firstPid), "first Agent must be gone");
    });

    static async Task PipeARefusesRemoteClient()
    {
        await using var server = new AgentPipeServer();
        Exception refused = null;
        try
        {
            using var remote = new NamedPipeClientStream("localhost", server.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            remote.Connect(2000);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or TimeoutException)
        {
            refused = ex;
        }
        Check(refused != null, @"Pipe A must refuse clients over \\localhost\pipe.");
    }

    static bool IsProcessAlive(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
