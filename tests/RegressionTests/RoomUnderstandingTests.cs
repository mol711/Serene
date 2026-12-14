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

// S3 regression tests: furniture displayName in contract 1.3 (and 1.2 compatibility),
// room prompt formatting (displayName, occupancy, capabilities, status_display, ID-only fallback),
// injected local date/time (Japanese day of week and time of day), and last failed/rejected action.result
// injected for the next single reply and cleared on completed.
[SupportedOSPlatform("windows")]
static class RoomUnderstandingTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("s3 contract 1.3 furniture displayName round trip, empty omitted and 1.2 peer compatibility", Sync(Contract13FurnitureDisplayNameAnd12Compatibility)),
        ("s3 system prompt formats displayName, occupancy, capabilities, status_display and ID-only fallback", Sync(SystemPromptFurnitureFormatting)),
        ("s3 system prompt includes injected local date, day of week and Japanese time of day", LocalDateTimeInjection),
        ("s3 agent includes last failed or rejected action.result for next single reply and clears on completed", LastActionFailureLifecycleOverPipeA),
        ("s3 1.2 peer snapshot without displayName works end-to-end through Pipe B and Pipe A to LLM prompt", Legacy12PeerEndToEndWithLlmPrompt),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }
    static string NewPipeName() => "serene-s3-tests-" + Guid.NewGuid().ToString("N");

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
        string directory = Path.Combine(parent, "serene-s3-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static string ReplyJson(string reply, string intentName = IntentNames.Express, string furnitureId = null)
    {
        var intent = new JObject { ["name"] = intentName };
        if (furnitureId != null) intent["furnitureId"] = furnitureId;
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
                    [EmotionComponents.Surprise] = 0.0,
                    [EmotionComponents.Curiosity] = 0.2,
                    [EmotionComponents.Boredom] = 0.0
                },
                ["dominant"] = EmotionComponents.Joy,
                ["mood"] = new JObject { ["valence"] = 0.5, ["arousal"] = 0.4 }
            },
            ["intent"] = intent
        }.ToString(Formatting.None);
    }

    sealed class RecordingModelClient : IModelClient
    {
        private readonly Func<IReadOnlyList<ModelMessage>, int, string> responder;
        public readonly List<IReadOnlyList<ModelMessage>> Requests = new();

        public RecordingModelClient(Func<IReadOnlyList<ModelMessage>, int, string> responder)
        {
            this.responder = responder;
        }

        public Task<ModelGenerateResultPayload> GenerateAsync(
            IReadOnlyList<ModelMessage> messages,
            int timeoutMs,
            string correlationId = null,
            CancellationToken cancellationToken = default)
        {
            List<ModelMessage> copy = messages.Select(m => new ModelMessage { Role = m.Role, Text = m.Text }).ToList();
            Requests.Add(copy);
            string text = responder(copy, Requests.Count);
            return Task.FromResult(new ModelGenerateResultPayload { Text = text });
        }
    }

    sealed class RecordingModelProvider : IModelProvider
    {
        private readonly Func<ModelGeneratePayload, string> responder;
        public readonly ConcurrentQueue<IReadOnlyList<ModelMessage>> SeenMessages = new();

        public RecordingModelProvider(Func<ModelGeneratePayload, string> responder)
        {
            this.responder = responder;
        }

        public Task<ModelGenerateResultPayload> GenerateAsync(ModelGeneratePayload request, CancellationToken cancellationToken = default)
        {
            SeenMessages.Enqueue(request.Messages.Select(m => new ModelMessage { Role = m.Role, Text = m.Text }).ToList());
            return Task.FromResult(new ModelGenerateResultPayload { Text = responder(request) });
        }

        public void Dispose() { }
    }

    static void Contract13FurnitureDisplayNameAnd12Compatibility()
    {
        Check(ContractVersion.Major == 1 && ContractVersion.Minor >= 3);
        Check(ContractVersion.CanConnect("1.2"));

        // 1.3 state.snapshot with displayName and without displayName (null omitted on wire).
        Envelope snapshotEnv = Envelope.Create(
            MessageKind.Event,
            MessageTypes.StateSnapshot,
            MessageSource.Unity,
            1,
            new StatePayload
            {
                Character = new CharacterState
                {
                    Action = CharacterActions.Idle,
                    Expression = Expressions.Neutral,
                    ControlledBy = ControlledBy.None,
                    ModelId = "mogana",
                    ObservedAt = 100
                },
                Room = new RoomState { Id = "cozy", EditingFurniture = false, ObservedAt = 100 },
                Furniture = new List<FurnitureState>
                {
                    new()
                    {
                        FurnitureId = "chair-01",
                        DisplayName = "SharkChair",
                        Capabilities = new List<string> { FurnitureCapabilities.Seat },
                        Occupied = false,
                        ObservedAt = 100
                    },
                    new()
                    {
                        FurnitureId = "chair-02",
                        DisplayName = null,
                        Capabilities = new List<string> { FurnitureCapabilities.Seat },
                        Occupied = false,
                        ObservedAt = 100
                    }
                }
            });

        byte[] encoded = ContractJson.Encode(snapshotEnv);
        JObject root = JObject.Parse(Encoding.UTF8.GetString(encoded));
        JArray furnitureArr = (JArray)root["payload"]!["furniture"]!;
        Check((string)furnitureArr[0]!["displayName"] == "SharkChair", "displayName must encode as camelCase");
        Check(furnitureArr[1]!["displayName"] == null, "null displayName must be omitted from JSON");

        StatePayload decoded = ContractJson.Decode(encoded).ReadPayload<StatePayload>();
        Check(decoded.Furniture[0].DisplayName == "SharkChair");
        Check(decoded.Furniture[1].DisplayName == null);

        // StateMirror preserves displayName across snapshot and single-furniture state.changed.
        var mirror = new StateMirror();
        mirror.ApplySnapshot(1, decoded);
        Check(mirror.Read().Furniture.Single(f => f.FurnitureId == "chair-01").DisplayName == "SharkChair");

        Check(mirror.ApplyChange(2, new StatePayload
        {
            Furniture = new List<FurnitureState>
            {
                new()
                {
                    FurnitureId = "chair-01",
                    DisplayName = "SharkChair",
                    Capabilities = new List<string> { FurnitureCapabilities.Seat },
                    Occupied = true,
                    ObservedAt = 200
                }
            }
        }));
        FurnitureState updated = mirror.Read().Furniture.Single(f => f.FurnitureId == "chair-01");
        Check(updated.Occupied && updated.DisplayName == "SharkChair");

        // 1.2 peer sending state.snapshot WITHOUT displayName and WITH displayName: null.
        string v12Snapshot = """
            {
              "contractVersion": "1.2",
              "id": "00000000-0000-0000-0000-000000000301",
              "kind": "event",
              "type": "state.snapshot",
              "source": "unity",
              "seq": 1,
              "sentAt": 1796371200000,
              "payload": {
                "character": { "action": "idle", "expression": "neutral", "controlledBy": "none", "modelId": "mogana", "observedAt": 1 },
                "room": { "id": "cozy", "editingFurniture": false, "observedAt": 1 },
                "furniture": [
                  { "furnitureId": "kenney-chair-01", "capabilities": ["seat"], "occupied": false, "observedAt": 1 },
                  { "furnitureId": "kenney-chair-02", "displayName": null, "capabilities": ["seat"], "occupied": true, "observedAt": 1 }
                ]
              }
            }
            """;
        Envelope v12Env = ContractJson.Decode(Encoding.UTF8.GetBytes(v12Snapshot));
        Check(ContractVersion.CanConnect(v12Env.ContractVersion));
        StatePayload v12State = v12Env.ReadPayload<StatePayload>();
        Check(v12State.Furniture.Count == 2);
        Check(v12State.Furniture[0].FurnitureId == "kenney-chair-01" && v12State.Furniture[0].DisplayName == null);
        Check(v12State.Furniture[1].FurnitureId == "kenney-chair-02" && v12State.Furniture[1].DisplayName == null && v12State.Furniture[1].Occupied);
    }

    static void SystemPromptFurnitureFormatting()
    {
        var persona = new PersonaDocument { PersonaId = "mogana", Name = "もがな" };
        var state = new StatePayload
        {
            Character = new CharacterState
            {
                Action = CharacterActions.Sitting,
                Expression = Expressions.Relaxed,
                SeatFurnitureId = "sofa-01",
                ControlledBy = ControlledBy.Agent,
                ObservedAt = 100
            },
            Furniture = new List<FurnitureState>
            {
                new()
                {
                    FurnitureId = "chair-desk",
                    DisplayName = "机の椅子",
                    Capabilities = new List<string> { FurnitureCapabilities.Seat },
                    Occupied = false,
                    ObservedAt = 100
                },
                new()
                {
                    FurnitureId = "sofa-01",
                    DisplayName = "ソファ",
                    Capabilities = new List<string> { FurnitureCapabilities.Seat },
                    Occupied = true,
                    ObservedAt = 100
                },
                new()
                {
                    FurnitureId = "screen-01",
                    DisplayName = "computerScreen",
                    Capabilities = new List<string> { FurnitureCapabilities.StatusDisplay },
                    Occupied = false,
                    ObservedAt = 100
                },
                new()
                {
                    FurnitureId = "kenney-chair-legacy",
                    DisplayName = null,
                    Capabilities = new List<string> { FurnitureCapabilities.Seat },
                    Occupied = false,
                    ObservedAt = 100
                },
                new()
                {
                    FurnitureId = "kenney-chair-blank",
                    DisplayName = "   ",
                    Capabilities = new List<string> { FurnitureCapabilities.Seat },
                    Occupied = true,
                    ObservedAt = 100
                },
                new()
                {
                    FurnitureId = "desk-plain",
                    DisplayName = "Desk",
                    Capabilities = new List<string>(),
                    Occupied = false,
                    ObservedAt = 100
                }
            }
        };

        var fixedNow = new DateTimeOffset(2026, 12, 10, 9, 30, 0, TimeSpan.FromHours(9));
        var failure = new ActionResultPayload
        {
            DecisionId = "d-fail",
            Status = ResultStatus.Failed,
            Reason = ResultReasons.NoPath,
            FurnitureId = "chair-desk"
        };

        string prompt = LlmDialogueResponder.BuildSystemPrompt(
            "mogana",
            persona,
            state,
            now: fixedNow,
            lastActionFailure: failure);

        // Date/time line
        Check(prompt.Contains("現在の日時: 2026年12月10日（木曜日）09:30（朝）", StringComparison.Ordinal), "Missing formatted date/time:\n" + prompt);

        // Seated reference includes display name + ID
        Check(prompt.Contains("着席中: ソファ（sofa-01）", StringComparison.Ordinal), "Seated reference should show displayName and ID");

        // Furniture with displayName: displayName (ID, occupancy, capabilities)
        Check(prompt.Contains("机の椅子（ID: chair-desk、空き、座れる）", StringComparison.Ordinal), "Missing desk chair entry:\n" + prompt);
        Check(prompt.Contains("ソファ（ID: sofa-01、使用中、座れる）", StringComparison.Ordinal), "Missing occupied sofa entry:\n" + prompt);
        Check(prompt.Contains("computerScreen（ID: screen-01、作業の様子を表示する場所）", StringComparison.Ordinal), "Missing status_display entry:\n" + prompt);

        // Furniture without displayName (or whitespace-only): ID only without redundant "ID: ..."
        Check(prompt.Contains("kenney-chair-legacy（空き、座れる）", StringComparison.Ordinal), "Legacy furniture must be listed by ID only");
        Check(!prompt.Contains("ID: kenney-chair-legacy", StringComparison.Ordinal), "Legacy furniture must not duplicate ID");
        Check(prompt.Contains("kenney-chair-blank（使用中、座れる）", StringComparison.Ordinal), "Whitespace displayName must fall back to ID only");

        // Non-interactive decorative furniture without seat or status_display is omitted
        Check(!prompt.Contains("desk-plain", StringComparison.Ordinal), "Furniture without seat or status_display must not be listed");

        // Work guidance explains selecting chair near desk by displayName, not desk/status_display itself
        Check(prompt.Contains("机の近くの椅子らしいもの", StringComparison.Ordinal), "Prompt must guide work to pick desk chair by displayName");
        Check(prompt.Contains("作業の様子を表示する場所", StringComparison.Ordinal), "Prompt must describe status_display as work display");
        Check(prompt.Contains("使用中", StringComparison.Ordinal) && prompt.Contains("断ること", StringComparison.Ordinal), "Prompt must guide handling occupied furniture");

        // Last action failure appears as a single line containing status, reason, and furniture displayName + ID
        string[] failureLines = prompt.Split('\n').Where(line => line.Contains("直前の行動", StringComparison.Ordinal)).ToArray();
        Check(failureLines.Length == 1, $"Expected exactly 1 failure line, got {failureLines.Length}");
        Check(failureLines[0].Contains("failed", StringComparison.Ordinal) &&
            failureLines[0].Contains(ResultReasons.NoPath, StringComparison.Ordinal) &&
            failureLines[0].Contains("机の椅子（chair-desk）", StringComparison.Ordinal),
            "Failure line missing expected details: " + failureLines[0]);

        // Completed / accepted / cancelled ActionResult must NOT produce a failure line
        foreach (string nonFailureStatus in new[] { ResultStatus.Completed, ResultStatus.Accepted, ResultStatus.Cancelled })
        {
            string cleanPrompt = LlmDialogueResponder.BuildSystemPrompt(
                "mogana",
                persona,
                state,
                now: fixedNow,
                lastActionFailure: new ActionResultPayload { Status = nonFailureStatus, Reason = ResultReasons.UserOverride });
            Check(!cleanPrompt.Contains("直前の行動", StringComparison.Ordinal), $"Status '{nonFailureStatus}' must not emit a failure line");
        }
    }

    static async Task LocalDateTimeInjection()
    {
        var cases = new (DateTimeOffset Time, string ExpectedDay, string ExpectedBand)[]
        {
            (new DateTimeOffset(2026, 12, 6, 3, 15, 0, TimeSpan.FromHours(9)), "日曜日", "深夜"),
            (new DateTimeOffset(2026, 12, 7, 7, 5, 0, TimeSpan.FromHours(9)), "月曜日", "朝"),
            (new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.FromHours(9)), "火曜日", "昼"),
            (new DateTimeOffset(2026, 12, 9, 17, 45, 0, TimeSpan.FromHours(9)), "水曜日", "夕方"),
            (new DateTimeOffset(2026, 12, 10, 21, 10, 0, TimeSpan.FromHours(9)), "木曜日", "夜"),
            (new DateTimeOffset(2026, 12, 11, 23, 50, 0, TimeSpan.FromHours(9)), "金曜日", "深夜"),
            (new DateTimeOffset(2026, 12, 12, 10, 59, 0, TimeSpan.FromHours(9)), "土曜日", "朝"),
        };

        DateTimeOffset currentTime = cases[0].Time;
        var fakeModel = new RecordingModelClient((_, _) => ReplyJson("了解！", DialogueOutputSchema.NoIntentName));
        var responder = new LlmDialogueResponder(fakeModel, localClock: () => currentTime);
        var persona = new PersonaDocument { PersonaId = "mogana", Name = "もがな" };

        foreach (var c in cases)
        {
            currentTime = c.Time;
            await responder.RespondAsync(new DialogueRequest("mogana", persona, "main", "今何時？", null, Array.Empty<ConversationEntry>()));
            string sysPrompt = fakeModel.Requests.Last()[0].Text;
            Check(sysPrompt.Contains(c.ExpectedDay, StringComparison.Ordinal), $"Expected day {c.ExpectedDay} in:\n{sysPrompt}");
            Check(sysPrompt.Contains($"（{c.ExpectedBand}）", StringComparison.Ordinal), $"Expected band {c.ExpectedBand} in:\n{sysPrompt}");
            string expectedHm = $"{c.Time.Hour:00}:{c.Time.Minute:00}";
            Check(sysPrompt.Contains(expectedHm, StringComparison.Ordinal), $"Expected time {expectedHm} in:\n{sysPrompt}");
        }
    }

    static Task LastActionFailureLifecycleOverPipeA() => TemporaryAsync(async dir =>
    {
        string memoryPath = Path.Combine(dir, "personas", "mogana");
        Directory.CreateDirectory(memoryPath);

        var fixedNow = new DateTimeOffset(2026, 12, 10, 14, 20, 0, TimeSpan.FromHours(9));
        int callIndex = 0;
        var modelClient = new RecordingModelClient((_, n) =>
        {
            callIndex = n;
            // On turn 6, emit sit intent targeting chair-desk so we can test decisionId fallback when action.result omits furnitureId.
            if (n == 6) return ReplyJson("座ってみるね。", IntentNames.Sit, "chair-desk");
            return ReplyJson($"返事#{n}", DialogueOutputSchema.NoIntentName);
        });

        var responder = new LlmDialogueResponder(modelClient, localClock: () => fixedNow);
        var host = new AgentCoreHost(responder);
        var (sys, agent) = InMemoryChannel.CreatePair();

        var helloDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replies = new ConcurrentQueue<Envelope>();
        var intents = new ConcurrentQueue<ActionIntentPayload>();
        var actionResultsSeen = 0;
        host.ActionResultReceived += _ => Interlocked.Increment(ref actionResultsSeen);

        Task sysLoop = sys.RunAsync(async e =>
        {
            if (e.Type == MessageTypes.Hello)
            {
                await sys.RespondAsync(e, MessageTypes.HelloAck, new HelloPayload { Role = MessageSource.System, ContractVersion = ContractVersion.Current });
                helloDone.TrySetResult(true);
            }
            else if (e.Type == MessageTypes.DialogueReply)
            {
                replies.Enqueue(e);
            }
            else if (e.Type == MessageTypes.ActionIntent)
            {
                intents.Enqueue(e.ReadPayload<ActionIntentPayload>());
            }
        });
        Task agentLoop = host.RunAsync(agent);
        await helloDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Envelope startAck = await sys.RequestAsync(MessageTypes.SessionStart,
            new SessionStartPayload { PersonaId = "mogana", MemoryPath = memoryPath, ConversationId = "main" },
            TimeSpan.FromSeconds(5));
        Check(startAck.Type == MessageTypes.SessionStartAck);

        await sys.SendAsync(MessageKind.Event, MessageTypes.StateSnapshot, new StatePayload
        {
            Character = new CharacterState { Action = CharacterActions.Idle, Expression = Expressions.Neutral, ControlledBy = ControlledBy.None, ModelId = "mogana", ObservedAt = 1 },
            Room = new RoomState { Id = "cozy", EditingFurniture = false, ObservedAt = 1 },
            Furniture = new List<FurnitureState>
            {
                new() { FurnitureId = "chair-desk", DisplayName = "DeskChair", Capabilities = new List<string> { FurnitureCapabilities.Seat }, Occupied = false, ObservedAt = 1 }
            }
        });
        await WaitUntil(() => host.WorldState?.Furniture?.Count == 1, "snapshot applied in AgentCoreHost");

        async Task<string> AskAndGetSystemPromptAsync(string text)
        {
            int beforeReplies = replies.Count;
            await sys.SendAsync(MessageKind.Request, MessageTypes.DialogueUserMessage,
                new DialogueUserMessagePayload { ConversationId = "main", Text = text });
            await WaitUntil(() => replies.Count > beforeReplies, "reply for " + text);
            return modelClient.Requests.Last()[0].Text;
        }

        async Task SendActionResultAsync(ActionResultPayload payload)
        {
            int before = Volatile.Read(ref actionResultsSeen);
            await sys.SendAsync(MessageKind.Event, MessageTypes.ActionResult, payload);
            await WaitUntil(() => Volatile.Read(ref actionResultsSeen) > before, "action.result processed");
        }

        // Case 1: failed with furnitureId -> appears in Turn 1 prompt, gone in Turn 2 prompt.
        await SendActionResultAsync(new ActionResultPayload
        {
            DecisionId = "d-1",
            Status = ResultStatus.Failed,
            Reason = ResultReasons.NoPath,
            FurnitureId = "chair-desk"
        });
        string p1 = await AskAndGetSystemPromptAsync("1回目");
        Check(p1.Contains("status: failed, reason: no_path, 家具: DeskChair（chair-desk）", StringComparison.Ordinal), "Turn 1 must contain failed reason and furniture:\n" + p1);
        Check(p1.Contains("2026年12月10日（木曜日）14:20（昼）", StringComparison.Ordinal), "Turn 1 must contain injected local date/time");

        string p2 = await AskAndGetSystemPromptAsync("2回目");
        Check(!p2.Contains("直前の行動", StringComparison.Ordinal), "Turn 2 must NOT repeat consumed failure:\n" + p2);

        // Case 2: rejected without furnitureId -> appears in Turn 3 prompt, gone in Turn 4 prompt.
        await SendActionResultAsync(new ActionResultPayload
        {
            DecisionId = "d-2",
            Status = ResultStatus.Rejected,
            Reason = ResultReasons.Busy
        });
        string p3 = await AskAndGetSystemPromptAsync("3回目");
        Check(p3.Contains("status: rejected, reason: busy）", StringComparison.Ordinal), "Turn 3 must contain rejected/busy without furniture:\n" + p3);

        string p4 = await AskAndGetSystemPromptAsync("4回目");
        Check(!p4.Contains("直前の行動", StringComparison.Ordinal), "Turn 4 must NOT repeat consumed rejection");

        // Case 3: failed followed by completed -> cleared before Turn 5!
        await SendActionResultAsync(new ActionResultPayload
        {
            DecisionId = "d-3",
            Status = ResultStatus.Failed,
            Reason = ResultReasons.NoFreeSeat
        });
        Check(host.PendingActionFailure != null, "PendingActionFailure should be set after failed");
        await SendActionResultAsync(new ActionResultPayload
        {
            DecisionId = "d-4",
            Status = ResultStatus.Completed,
            FurnitureId = "chair-desk"
        });
        Check(host.PendingActionFailure == null, "PendingActionFailure must clear on completed");
        string p5 = await AskAndGetSystemPromptAsync("5回目");
        Check(!p5.Contains("直前の行動", StringComparison.Ordinal), "Turn 5 must NOT show failure cleared by completed:\n" + p5);

        // Case 4: AI emits sit(chair-desk) -> action.result(failed, no_path, furnitureId: null) -> falls back to sent furnitureId!
        _ = await AskAndGetSystemPromptAsync("6回目");
        await WaitUntil(() => !intents.IsEmpty, "sit intent emitted on turn 6");
        ActionIntentPayload sentIntent = intents.Single();
        Check(sentIntent.Intent.FurnitureId == "chair-desk");

        await SendActionResultAsync(new ActionResultPayload
        {
            DecisionId = sentIntent.DecisionId,
            Status = ResultStatus.Failed,
            Reason = ResultReasons.NoPath,
            FurnitureId = null
        });
        string p7 = await AskAndGetSystemPromptAsync("7回目");
        Check(p7.Contains("status: failed, reason: no_path, 家具: DeskChair（chair-desk）", StringComparison.Ordinal),
            "Turn 7 should recover furnitureId from matching sent decisionId:\n" + p7);
        Check(callIndex == 7);

        await sys.DisposeAsync();
        await Task.WhenAll(sysLoop, agentLoop).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static Task Legacy12PeerEndToEndWithLlmPrompt() => TemporaryAsync(async dir =>
    {
        string pipe = NewPipeName();
        await using var server = new RuntimeLinkServer(pipe);
        server.Start();

        var fixedNow = new DateTimeOffset(2026, 12, 10, 18, 5, 0, TimeSpan.FromHours(9));
        var modelProvider = new RecordingModelProvider(_ => ReplyJson("椅子に座るね。", IntentNames.Sit, "chair-01"));
        var bridge = new RuntimeLinkCommandBridge(server);
        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), new PersonaStore(dir), modelProvider: modelProvider);
        await using var runtime = new AgentRuntime(
            coordinator,
            inProcess: true,
            responderFactory: () => new LlmDialogueResponder(localClock: () => fixedNow));

        runtime.Start();
        await WaitUntil(() => runtime.IsReady, "in-process runtime ready");

        // Connect raw 1.2 Unity peer sending snapshot WITHOUT displayName.
        using (var rawPipe = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await rawPipe.ConnectAsync(5000);
            var conn = new MessageConnection(rawPipe, MessageSource.Unity);
            var commandsSeen = new ConcurrentQueue<CharacterCommandPayload>();
            Task readLoop = conn.RunAsync(async e =>
            {
                if (e.Type != MessageTypes.CharacterCommand) return;
                CharacterCommandPayload cmd = e.ReadPayload<CharacterCommandPayload>();
                commandsSeen.Enqueue(cmd);
                await conn.SendAsync(MessageKind.Event, MessageTypes.CommandResult,
                    new CommandResultPayload { CommandId = cmd.CommandId, Status = ResultStatus.Accepted, FurnitureId = "chair-01" });
                await conn.SendAsync(MessageKind.Event, MessageTypes.CommandResult,
                    new CommandResultPayload { CommandId = cmd.CommandId, Status = ResultStatus.Completed, FurnitureId = "chair-01" });
            });

            Envelope ack = await conn.RequestAsync(MessageTypes.Hello,
                new HelloPayload { Role = PeerRoles.Unity, ContractVersion = "1.2" }, TimeSpan.FromSeconds(5));
            Check(ack.Type == MessageTypes.HelloAck);

            string v12Snapshot = """
                {
                  "contractVersion": "1.2",
                  "id": "00000000-0000-0000-0000-000000000399",
                  "kind": "event",
                  "type": "state.snapshot",
                  "source": "unity",
                  "seq": 2,
                  "sentAt": 1796371200000,
                  "payload": {
                    "character": { "action": "idle", "expression": "neutral", "controlledBy": "none", "modelId": "mogana", "observedAt": 1 },
                    "room": { "id": "cozy", "editingFurniture": false, "observedAt": 1 },
                    "furniture": [
                      { "furnitureId": "chair-01", "capabilities": ["seat"], "occupied": false, "observedAt": 1 },
                      { "furnitureId": "display-01", "capabilities": ["status_display"], "occupied": false, "observedAt": 1 }
                    ]
                  }
                }
                """;
            await MessageFraming.WriteAsync(rawPipe, Encoding.UTF8.GetBytes(v12Snapshot));
            await WaitUntil(() => server.State?.Furniture?.Count == 2, "1.2 snapshot received by System Core");
            // Small yield so Pipe A relays state.snapshot to Agent Core before user message.
            await Task.Delay(100);

            DialogueReplyPayload reply = await runtime.SendUserMessageAsync("ちょっと座って休んで");
            Check(reply.Text == "椅子に座るね。");
            await WaitUntil(() => commandsSeen.Any(c => c.Verb == CommandVerbs.ActionSitAt && c.Args.FurnitureId == "chair-01"),
                "sit command executed on 1.2 peer");

            Check(modelProvider.SeenMessages.TryPeek(out IReadOnlyList<ModelMessage> sentMessages));
            string sysPrompt = sentMessages[0].Text;
            Check(sysPrompt.Contains("chair-01（空き、座れる）", StringComparison.Ordinal), "1.2 seat must render by ID only:\n" + sysPrompt);
            Check(sysPrompt.Contains("display-01（作業の様子を表示する場所）", StringComparison.Ordinal), "1.2 status_display must render by ID only:\n" + sysPrompt);
            Check(sysPrompt.Contains("2026年12月10日（木曜日）18:05（夕方）", StringComparison.Ordinal), "Prompt must include injected local date/time");

            conn.Dispose();
            await readLoop.WaitAsync(TimeSpan.FromSeconds(5));
        }
    });
}
