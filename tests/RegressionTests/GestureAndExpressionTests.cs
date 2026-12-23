using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Characters;
using Serene.Desktop;
using Serene.Shared.Contract;

// B3 (gesture intent/command/lifecycle) and B4 (ExpressionMap weight resolution) regression tests.
[SupportedOSPlatform("windows")]
static class GestureAndExpressionTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("b3 contract 1.1 vocabulary and gesture payload round trip", Sync(Contract11RoundTripAndVocabulary)),
        ("b3 permission manager allows wave/nod and rejects unknown/missing gesture names", Sync(PermissionManagerGestureRules)),
        ("b3 command translator converts gesture intent to action.gesture with args.name", Sync(CommandTranslatorGesture)),
        ("b3 agent structured output schema, prompt and parser handle valid and invalid gesture names", Sync(AgentStructuredOutputGestureParsing)),
        ("chat action instructions match task, furniture and movement restrictions", Sync(ChatActionAvailability)),
        ("b3 chat prompt offers wave according to live state despite previous refusal", Sync(ChatPromptUsesCurrentGestureAvailability)),
        ("b3 dummy responder prioritizes gesture keywords before existing sit/work/idle rules", DummyResponderGestureRules),
        ("b3 gesture lifecycle emits accepted then exactly one terminal result over Pipe A and tracker", GestureLifecycleSingleTerminal),
        ("camera facing rules compute horizontal direction and clamped seated look angles", Sync(CameraFacingRulesBehavior)),
        ("b4 expression map resolver matches default presets, supports remapping/custom keys, warns once and falls back", Sync(ExpressionMapResolverRules)),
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
        string directory = Path.Combine(parent, "serene-b3b4-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static void Contract11RoundTripAndVocabulary()
    {
        Check(ContractVersion.Major == 1 && ContractVersion.Minor >= 1);
        Check(IntentNames.IsKnown(IntentNames.Gesture));
        Check(CommandVerbs.IsKnown(CommandVerbs.ActionGesture));
        Check(Gestures.IsKnown(Gestures.Wave) &&
              Gestures.IsKnown(Gestures.Nod) &&
              Gestures.IsKnown(Gestures.Stretch) &&
              Gestures.IsKnown(Gestures.Sleepy) &&
              Gestures.IsKnown(Gestures.Think) &&
              Gestures.IsKnown(Gestures.Surprise));
        Check(!Gestures.IsKnown(null) && !Gestures.IsKnown("") && !Gestures.IsKnown("bow") && !Gestures.IsKnown("Wave"));
        Check(CharacterActions.Gesturing == "gesturing");

        // Round-trip action.intent (gesture/wave)
        Envelope intentEnv = Envelope.Create(
            MessageKind.Command,
            MessageTypes.ActionIntent,
            MessageSource.Agent,
            1,
            new ActionIntentPayload
            {
                DecisionId = "d-g1",
                ExpiresAt = 1796371213500,
                Intent = new ActionIntent { Name = IntentNames.Gesture, GestureName = Gestures.Wave }
            },
            "c-g1");
        Envelope decodedIntent = ContractJson.Decode(ContractJson.Encode(intentEnv));
        Check(decodedIntent.ContractVersion == ContractVersion.Current);
        ActionIntentPayload readIntent = decodedIntent.ReadPayload<ActionIntentPayload>();
        Check(readIntent.Intent.Name == IntentNames.Gesture && readIntent.Intent.GestureName == Gestures.Wave);

        // Round-trip character.command (action.gesture + args.name)
        Envelope cmdEnv = Envelope.Create(
            MessageKind.Command,
            MessageTypes.CharacterCommand,
            MessageSource.System,
            2,
            new CharacterCommandPayload
            {
                CommandId = "cmd-g1",
                DecisionId = "d-g1",
                Verb = CommandVerbs.ActionGesture,
                Args = new CharacterCommandArgs { Name = Gestures.Nod }
            },
            "c-g1");
        string cmdJson = Encoding.UTF8.GetString(ContractJson.Encode(cmdEnv));
        JObject cmdObj = JObject.Parse(cmdJson);
        Check((string)cmdObj["contractVersion"] == ContractVersion.Current);
        Check((string)cmdObj["payload"]!["verb"] == "action.gesture");
        Check((string)cmdObj["payload"]!["args"]!["name"] == "nod");

        Envelope decodedCmd = ContractJson.Decode(Encoding.UTF8.GetBytes(cmdJson));
        CharacterCommandPayload readCmd = decodedCmd.ReadPayload<CharacterCommandPayload>();
        Check(readCmd.Verb == CommandVerbs.ActionGesture && readCmd.Args.Name == Gestures.Nod);

        // Round-trip state.changed with character.action = "gesturing"
        Envelope stateEnv = Envelope.Create(
            MessageKind.Event,
            MessageTypes.StateChanged,
            MessageSource.Unity,
            3,
            new StatePayload
            {
                Character = new CharacterState
                {
                    Action = CharacterActions.Gesturing,
                    Expression = Expressions.Happy,
                    ControlledBy = ControlledBy.Agent,
                    ObservedAt = 1000
                }
            });
        StatePayload readState = ContractJson.Decode(ContractJson.Encode(stateEnv)).ReadPayload<StatePayload>();
        Check(readState.Character.Action == CharacterActions.Gesturing);
    }

    static void PermissionManagerGestureRules()
    {
        long now = 10_000;
        bool editing = false;
        var pm = new PermissionManager(() => now, () => editing);
        var state = new StatePayload
        {
            Character = new CharacterState { Action = CharacterActions.Idle, Expression = Expressions.Neutral, ObservedAt = now }
        };

        foreach (string gesture in new[]
        {
            Gestures.Wave, Gestures.Nod, Gestures.Stretch,
            Gestures.Sleepy, Gestures.Think, Gestures.Surprise
        })
        {
            Check(pm.Evaluate(new ActionIntentPayload
            {
                DecisionId = "g-" + gesture,
                ExpiresAt = 20_000,
                Intent = new ActionIntent { Name = IntentNames.Gesture, GestureName = gesture }
            }, state).Outcome == PermissionOutcome.Allowed, $"Expected {gesture} to be allowed");
        }

        // Duplicate decisionId
        Check(pm.Evaluate(new ActionIntentPayload
        {
            DecisionId = "g-wave",
            ExpiresAt = 20_000,
            Intent = new ActionIntent { Name = IntentNames.Gesture, GestureName = Gestures.Wave }
        }, state).Outcome == PermissionOutcome.Duplicate);

        // Out-of-vocabulary or missing gesture name -> rejected with unknown_intent (same as bad expression)
        foreach (string badName in new[] { null, "", "   ", "bow", "WAVE", "Gesture_Wave" })
        {
            PermissionDecision decision = pm.Evaluate(new ActionIntentPayload
            {
                DecisionId = "g-bad-" + (badName ?? "null"),
                ExpiresAt = 20_000,
                Intent = new ActionIntent { Name = IntentNames.Gesture, GestureName = badName }
            }, state);
            Check(decision.Outcome == PermissionOutcome.Rejected && decision.Reason == ResultReasons.UnknownIntent,
                $"Expected unknown_intent for '{badName ?? "null"}', got {decision.Outcome}/{decision.Reason}");
        }

        // Expired -> expired
        Check(pm.Evaluate(new ActionIntentPayload
        {
            DecisionId = "g-exp",
            ExpiresAt = 9_999,
            Intent = new ActionIntent { Name = IntentNames.Gesture, GestureName = Gestures.Wave }
        }, state) == PermissionDecision.Reject(ResultReasons.Expired));

        // Furniture editing -> busy
        editing = true;
        Check(pm.Evaluate(new ActionIntentPayload
        {
            DecisionId = "g-busy",
            ExpiresAt = 20_000,
            Intent = new ActionIntent { Name = IntentNames.Gesture, GestureName = Gestures.Wave }
        }, state) == PermissionDecision.Reject(ResultReasons.Busy));
    }

    static void CommandTranslatorGesture()
    {
        TranslatedCommand wave = CommandTranslator.Translate(new ActionIntent
        {
            Name = IntentNames.Gesture,
            GestureName = Gestures.Wave
        });
        Check(wave.Verb == CommandVerbs.ActionGesture);
        Check(wave.Args.Name == Gestures.Wave);
        Check(wave.Args.Expression == null && wave.Args.FurnitureId == null && wave.Args.DurationMs == null);

        TranslatedCommand nod = CommandTranslator.Translate(new ActionIntent
        {
            Name = IntentNames.Gesture,
            GestureName = Gestures.Nod
        });
        Check(nod.Verb == CommandVerbs.ActionGesture && nod.Args.Name == Gestures.Nod);

        foreach (string gesture in new[] { Gestures.Stretch, Gestures.Sleepy, Gestures.Think, Gestures.Surprise })
        {
            TranslatedCommand translated = CommandTranslator.Translate(new ActionIntent
            {
                Name = IntentNames.Gesture,
                GestureName = gesture
            });
            Check(translated.Verb == CommandVerbs.ActionGesture && translated.Args.Name == gesture);
        }
    }

    static void AgentStructuredOutputGestureParsing()
    {
        // Schema includes gesture in intent.name enum and gestureName enum (wave, nod).
        JObject schema = DialogueOutputSchema.CreateSchema();
        JObject intentProps = (JObject)schema["properties"]!["intent"]!["properties"]!;
        var intentEnum = ((JArray)intentProps["name"]!["enum"]!).Select(t => (string)t).ToList();
        Check(intentEnum.Contains(IntentNames.Gesture), "Schema intent.name enum must contain gesture");
        var gestureEnum = ((JArray)intentProps["gestureName"]!["enum"]!).Select(t => (string)t).ToList();
        Check(gestureEnum.SequenceEqual(new[]
        {
            Gestures.Wave, Gestures.Nod, Gestures.Stretch,
            Gestures.Sleepy, Gestures.Think, Gestures.Surprise
        }), "Schema gestureName enum must contain all 6 gestures");

        // System prompt instructs the persona that all 6 gestures, greeting wave, and exact-line reply are available.
        string prompt = LlmDialogueResponder.BuildSystemPrompt("mogana", new PersonaDocument { Name = "もがな" },
            new StatePayload { Character = new CharacterState { Action = CharacterActions.Idle } });
        Check(prompt.Contains("gesture", StringComparison.Ordinal) &&
            prompt.Contains("wave", StringComparison.Ordinal) &&
            prompt.Contains("nod", StringComparison.Ordinal) &&
            prompt.Contains("stretch", StringComparison.Ordinal) &&
            prompt.Contains("sleepy", StringComparison.Ordinal) &&
            prompt.Contains("think", StringComparison.Ordinal) &&
            prompt.Contains("surprise", StringComparison.Ordinal) &&
            prompt.Contains("手を振", StringComparison.Ordinal) &&
            prompt.Contains("うなず", StringComparison.Ordinal) &&
            prompt.Contains("挨拶", StringComparison.Ordinal) &&
            prompt.Contains("指定されたセリフそのものだけ", StringComparison.Ordinal),
            "System prompt must describe all 6 gestures, greeting wave, and exact-line rule");

        static string MakeGestureJson(string reply, object gestureName, bool includeGestureName = true)
        {
            var intent = new JObject { ["name"] = IntentNames.Gesture };
            if (includeGestureName)
                intent["gestureName"] = gestureName == null ? JValue.CreateNull() : JToken.FromObject(gestureName);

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
                    ["mood"] = new JObject { ["valence"] = 0.5, ["arousal"] = 0.5 }
                },
                ["intent"] = intent
            }.ToString(Formatting.None);
        }

        // Valid gesture names (including whitespace/case normalization)
        DialogueDecision wave = LlmDialogueResponder.ParseDecision(MakeGestureJson("やっほー！", "wave"));
        Check(wave.ReplyText == "やっほー！" && wave.Intent is { Name: IntentNames.Gesture, GestureName: Gestures.Wave });

        DialogueDecision nod = LlmDialogueResponder.ParseDecision(MakeGestureJson("うん、わかったよ。", " NOD "));
        Check(nod.ReplyText == "うん、わかったよ。" && nod.Intent is { Name: IntentNames.Gesture, GestureName: Gestures.Nod });

        foreach (string gesture in new[] { Gestures.Stretch, Gestures.Sleepy, Gestures.Think, Gestures.Surprise })
        {
            DialogueDecision parsed = LlmDialogueResponder.ParseDecision(MakeGestureJson("やってみるね。", gesture));
            Check(parsed.Intent is { Name: IntentNames.Gesture } && parsed.Intent.GestureName == gesture,
                $"Expected {gesture} to parse cleanly");
        }

        // Missing, null, empty, wrong-type, or unknown gestureName -> keep reply text, emit NO Intent.
        string[] invalidJsons =
        {
            MakeGestureJson("名前なし", null, includeGestureName: false),
            MakeGestureJson("null名前", null, includeGestureName: true),
            MakeGestureJson("空文字名前", "", includeGestureName: true),
            MakeGestureJson("語彙外名前", "dance", includeGestureName: true),
            MakeGestureJson("ステート名直書き", "Gesture_Wave", includeGestureName: true),
            MakeGestureJson("数値名前", 123, includeGestureName: true),
        };
        foreach (string json in invalidJsons)
        {
            DialogueDecision parsed = LlmDialogueResponder.ParseDecision(json);
            Check(!string.IsNullOrWhiteSpace(parsed.ReplyText), "Reply text must be preserved");
            Check(parsed.Intent == null, "Invalid gestureName must drop Intent: " + json);
        }
    }

    static void ChatActionAvailability()
    {
        foreach (string mode in new[] { DisplayModes.Room, DisplayModes.Wallpaper, DisplayModes.Mascot })
        {
            var state = new StatePayload { Room = new RoomState { DisplayMode = mode } };
            string prompt = LlmDialogueResponder.BuildSystemPrompt("mogana", null, state);
            Check(prompt.Contains("\"move_display\"") == (mode != DisplayModes.Room),
                $"Display move instruction contradicts {mode}");
        }

        foreach (bool enabled in new[] { false, true })
        foreach (bool running in new[] { false, true })
        foreach (bool editing in new[] { false, true })
        foreach (string action in new[] { CharacterActions.Working, CharacterActions.Walking })
        {
            var state = new StatePayload
            {
                Character = new CharacterState { Action = action },
                Room = new RoomState { EditingFurniture = editing }
            };
            string prompt = LlmDialogueResponder.BuildSystemPrompt("mogana", null, state,
                tasksEnabled: enabled, isTaskRunning: running);
            string choices = prompt.Split('\n').Single(line => line.StartsWith("- intent:"));
            bool canMove = !running && !editing;
            bool canWave = canMove && action == CharacterActions.Working;
            bool canDelegate = enabled && !running;
            foreach (string name in new[] { "express", "none", "move_display" })
                Check(choices.Contains($"\"{name}\""), $"Missing {name}");
            foreach (string name in new[] { "idle", "sit", "work" })
                Check(choices.Contains($"\"{name}\"") == canMove, $"Unexpected availability of {name}");
            Check(choices.Contains("\"gesture\"") == canWave && prompt.Contains("\"gestureName\":\"wave\"") == canWave,
                "A working pose permits waves unless body actions are locked");
            Check(choices.Contains("\"delegate_task\"") == canDelegate &&
                prompt.Contains("kind を \"search\"") == canDelegate &&
                prompt.Contains("今は別の作業中") == running, "Delegation rules contradict current task status");
            Check(prompt.Contains("席を自動選択する場合は省略") == canMove, "Seat selection guidance must match allowed actions");
            Check(prompt.Contains("セリフ内の指示や挨拶") && !prompt.Contains("\"casual\" | \"polite\""),
                "Quoted requests should not trigger actions, and memory examples should be JSON");
        }
    }

    static void ChatPromptUsesCurrentGestureAvailability()
    {
        const string wave = "{\"name\":\"gesture\",\"gestureName\":\"wave\"}";
        var history = new[] { new ConversationEntry
        {
            UserText = "手を振って",
            Reply = new DialogueReplyPayload { Text = "座っているのでできません。" }
        } };

        string Prompt(string action, bool editing = false)
        {
            var state = new StatePayload
            {
                Character = new CharacterState { Action = action },
                Room = new RoomState { EditingFurniture = editing }
            };
            var request = new DialogueRequest("mogana", null, "chat", "手を振って", state, history);
            var messages = LlmDialogueResponder.BuildMessages(request);
            Check(messages[0].Role == ModelRoles.System && messages[^2].Text == history[0].Reply.Text &&
                messages[^1].Role == ModelRoles.User && messages[^1].Text == request.UserText,
                "Chat must preserve the previous refusal and the current request");
            return messages[0].Text;
        }

        foreach (string action in new[] { CharacterActions.Sitting, CharacterActions.Working, CharacterActions.Idle })
        {
            string prompt = Prompt(action);
            Check(prompt.Contains("過去の返答より現在の状態を優先") && prompt.Contains("「手を振って」") &&
                prompt.Contains(wave) && !prompt.Contains("まず立つね"),
                $"Chat must give an explicit wave example for {action}");
            if (action == CharacterActions.Idle)
                Check(prompt.Contains("全ての gesture"), "Idle permits all gestures");
            else
                Check(prompt.Contains("実行できる gesture は \"wave\" だけ") && prompt.Contains("座ったまま手を振れる"),
                    $"Only a seated wave is permitted for {action}");
        }

        foreach (string prompt in new[] { Prompt(CharacterActions.Walking), Prompt(CharacterActions.Gesturing),
            Prompt(CharacterActions.Sitting, editing: true) })
            Check(!prompt.Contains(wave) && prompt.Contains("gesture を実行できません") && prompt.Contains("約束しない"),
                "Blocked gestures must not be requested or promised");
    }

    static async Task DummyResponderGestureRules()
    {
        var responder = new DummyDialogueResponder();
        Task<DialogueDecision> Ask(string text) =>
            responder.RespondAsync(new DialogueRequest("mogana", null, "main", text, null, Array.Empty<ConversationEntry>()));

        DialogueDecision wave = await Ask("手を振って");
        Check(wave.Intent is { Name: IntentNames.Gesture, GestureName: Gestures.Wave });

        DialogueDecision nod = await Ask("うなずいて");
        Check(nod.Intent is { Name: IntentNames.Gesture, GestureName: Gestures.Nod });

        // Gesture keywords must take precedence over existing "座" / "仕事" / "立" rules.
        DialogueDecision waveOverSit = await Ask("座らずに手を振って");
        Check(waveOverSit.Intent is { Name: IntentNames.Gesture, GestureName: Gestures.Wave });

        DialogueDecision nodOverWork = await Ask("仕事の話を聞いてうなずく");
        Check(nodOverWork.Intent is { Name: IntentNames.Gesture, GestureName: Gestures.Nod });

        // Existing rules remain intact.
        Check((await Ask("座って")).Intent is { Name: IntentNames.Sit });
        Check((await Ask("仕事して")).Intent is { Name: IntentNames.Work });
        Check((await Ask("立って")).Intent is { Name: IntentNames.Idle });
        Check((await Ask("こんにちは")).Intent is { Name: IntentNames.Express, Expression: Expressions.Happy });
    }

    sealed class GesturePipeBStub : IRuntimeCommandBridge
    {
        public bool IsConnected => true;
        public StatePayload State { get; set; } = new()
        {
            Character = new CharacterState
            {
                Action = CharacterActions.Idle,
                Expression = Expressions.Neutral,
                ControlledBy = ControlledBy.None,
                ModelId = "sendagaya-shino",
                ObservedAt = 100
            }
        };
        public readonly ConcurrentQueue<(string Verb, CharacterCommandArgs Args, string CommandId)> Commands = new();
        public event Action<bool> ConnectionChanged { add { } remove { } }
        public event Action<StatePayload> StateSnapshotReceived { add { } remove { } }
        public event Action<StatePayload> StateChangedReceived { add { } remove { } }
        public event Action<CommandResultPayload> CommandResultReceived;

        public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs args, string decisionId = null,
            string correlationId = null, CancellationToken cancellationToken = default, string commandId = null)
        {
            string id = commandId ?? Envelope.NewId();
            Commands.Enqueue((verb, args, id));
            var accepted = new CommandResultPayload { CommandId = id, Status = ResultStatus.Accepted };
            var completed = new CommandResultPayload { CommandId = id, Status = ResultStatus.Completed };
            CommandResultReceived?.Invoke(accepted);
            // Emit duplicate completed to verify only one terminal result reaches Agent Core.
            CommandResultReceived?.Invoke(completed);
            CommandResultReceived?.Invoke(completed);
            return Task.FromResult(accepted);
        }

        public Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    static Task GestureLifecycleSingleTerminal() => TemporaryAsync(async dir =>
    {
        // 1. Unity-side BodyCommandTracker lifecycle for gestures:
        //    - accepted -> completed (once, duplicates ignored)
        //    - gesture superseded by sit -> cancelled/superseded
        //    - gesture overridden by user key 1/7/Esc -> cancelled/user_override
        //    - gesture rejected while seated (FailImmediate) does not cancel active sit
        var emitted = new List<BodyCommandResult>();
        var tracker = new BodyCommandTracker(emitted.Add);

        int g1 = tracker.Begin("cmd-g1", "corr-1", isAgent: true);
        Check(tracker.Complete(g1));
        Check(!tracker.Complete(g1));
        Check(!tracker.Cancel(g1, ResultReasons.UserOverride));
        Check(emitted.Count == 2);
        Check(emitted[0] is { CommandId: "cmd-g1", Status: ResultStatus.Accepted });
        Check(emitted[1] is { CommandId: "cmd-g1", Status: ResultStatus.Completed, Reason: null });

        emitted.Clear();
        int g2 = tracker.Begin("cmd-g2", "corr-2", isAgent: true);
        int sit = tracker.Begin("cmd-sit", "corr-3", isAgent: true, furnitureId: "chair-01");
        Check(!tracker.Complete(g2), "Stale gesture token must not emit after superseded");
        // Sitting: a gesture sent while seated fails immediately without cancelling sit.
        tracker.FailImmediate("cmd-g3", "corr-4", ResultReasons.NotPossible);
        Check(tracker.HasActive && tracker.ActiveCommandId == "cmd-sit");
        Check(tracker.Complete(sit));
        Check(emitted.Count == 5);
        Check(emitted[0] is { CommandId: "cmd-g2", Status: ResultStatus.Accepted });
        Check(emitted[1] is { CommandId: "cmd-g2", Status: ResultStatus.Cancelled, Reason: ResultReasons.Superseded });
        Check(emitted[2] is { CommandId: "cmd-sit", Status: ResultStatus.Accepted, FurnitureId: "chair-01" });
        Check(emitted[3] is { CommandId: "cmd-g3", Status: ResultStatus.Failed, Reason: ResultReasons.NotPossible });
        Check(emitted[4] is { CommandId: "cmd-sit", Status: ResultStatus.Completed, FurnitureId: "chair-01" });

        emitted.Clear();
        int g4 = tracker.Begin("cmd-g4", "corr-5", isAgent: true);
        Check(tracker.CancelActive(ResultReasons.UserOverride));
        Check(!tracker.Complete(g4));
        Check(emitted.Count == 2 &&
            emitted[0].Status == ResultStatus.Accepted &&
            emitted[1].Status == ResultStatus.Cancelled &&
            emitted[1].Reason == ResultReasons.UserOverride);

        // 2. End-to-end Pipe A round trip: "手を振って" -> Dummy -> action.intent(gesture/wave) ->
        //    PermissionManager -> CommandTranslator -> action.gesture(args.name="wave") -> accepted + single completed.
        var bridge = new GesturePipeBStub();
        var personas = new PersonaStore(dir);
        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), personas);
        var (sys, agent) = InMemoryChannel.CreatePair();
        var host = new AgentCoreHost(new DummyDialogueResponder());
        var agentResults = new ConcurrentQueue<ActionResultPayload>();
        host.ActionResultReceived += agentResults.Enqueue;

        Task sysTask = coordinator.ServeChannelAsync(sys);
        Task agentTask = host.RunAsync(agent);
        await WaitUntil(() => coordinator.IsReady, "coordinator ready for gesture round trip");

        DialogueReplyPayload reply = await coordinator.SendUserMessageAsync("手を振って");
        Check(!string.IsNullOrWhiteSpace(reply.Text));
        await WaitUntil(() => bridge.Commands.Count(c => c.Verb != CommandVerbs.AmbientPause) == 1, "action.gesture dispatched");
        await WaitUntil(() => agentResults.Count >= 2, "accepted and completed received");
        await Task.Delay(100);

        var cmd = bridge.Commands.Single(c => c.Verb != CommandVerbs.AmbientPause);
        Check(cmd.Verb == CommandVerbs.ActionGesture && cmd.Args.Name == Gestures.Wave);
        var results = agentResults.ToList();
        Check(results.Count == 2, $"Expected exactly 2 results (accepted + completed), got {results.Count}");
        Check(results[0].Status == ResultStatus.Accepted);
        Check(results[1].Status == ResultStatus.Completed && results[1].Reason == null);

        await sys.DisposeAsync();
        await Task.WhenAll(sysTask, agentTask).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static void CameraFacingRulesBehavior()
    {
        Check(!CameraFacingRules.TryComputeHorizontalDirection(1f, 2f, 1f, 2f, out _, out _),
            "Zero horizontal distance must return false");
        Check(CameraFacingRules.TryComputeHorizontalDirection(0f, 0f, 3f, 4f, out float dx, out float dz) &&
            Math.Abs(dx - 0.6f) < 1e-5f && Math.Abs(dz - 0.8f) < 1e-5f,
            "Horizontal direction must be normalized");

        Check(!CameraFacingRules.TryComputeSeatedLookAngles(0f, 0f, 0f, out _, out _),
            "Zero look vector must return false");

        Check(CameraFacingRules.TryComputeSeatedLookAngles(0f, 0f, 5f, out float frontYaw, out float frontPitch) &&
            Math.Abs(frontYaw) < 1e-5f && Math.Abs(frontPitch) < 1e-5f,
            "Straight-ahead target must produce 0 yaw/pitch");

        Check(CameraFacingRules.TryComputeSeatedLookAngles(1f, 1f, 1f, out float rightUpYaw, out float rightUpPitch) &&
            rightUpYaw > 0f && rightUpYaw <= CameraFacingRules.MaxSeatedLookYawDegrees &&
            rightUpPitch < 0f && rightUpPitch >= -CameraFacingRules.MaxSeatedLookPitchDegrees,
            "Right/up target must produce positive yaw and negative pitch");

        Check(CameraFacingRules.TryComputeSeatedLookAngles(-5f, -5f, -1f, out float clampedYaw, out float clampedPitch) &&
            Math.Abs(clampedYaw - (-CameraFacingRules.MaxSeatedLookYawDegrees)) < 1e-4f &&
            Math.Abs(clampedPitch - CameraFacingRules.MaxSeatedLookPitchDegrees) < 1e-4f,
            "Behind/below target must clamp to max yaw and pitch");

        Check(CameraFacingRules.IsWaveGestureState("Gesture_Wave"), "Gesture_Wave must be recognized as wave");
        Check(CameraFacingRules.IsWaveGestureState("Base Layer.Gesture_Wave"), "Base Layer.Gesture_Wave must be recognized as wave");
        Check(CameraFacingRules.IsWaveGestureState("  Gesture_Wave  "), "Trimmed Gesture_Wave must be recognized as wave");
        Check(!CameraFacingRules.IsWaveGestureState("Gesture_Nod"), "Gesture_Nod must not be recognized as wave");
        Check(!CameraFacingRules.IsWaveGestureState(null) && !CameraFacingRules.IsWaveGestureState(""), "Null/empty state must not be recognized as wave");

        Check(Math.Abs(CameraFacingRules.ComputeMaxSeatedLookYaw(0f) - CameraFacingRules.MaxSeatedLookYawDegrees) < 1e-4f &&
            Math.Abs(CameraFacingRules.ComputeMaxSeatedLookYaw(0.5f) - 75f) < 1e-4f &&
            Math.Abs(CameraFacingRules.ComputeMaxSeatedLookYaw(1f) - CameraFacingRules.MaxSeatedWaveLookYawDegrees) < 1e-4f &&
            Math.Abs(CameraFacingRules.ComputeMaxSeatedLookYaw(-1f) - CameraFacingRules.MaxSeatedLookYawDegrees) < 1e-4f &&
            Math.Abs(CameraFacingRules.ComputeMaxSeatedLookYaw(2f) - CameraFacingRules.MaxSeatedWaveLookYawDegrees) < 1e-4f,
            "ComputeMaxSeatedLookYaw must linearly interpolate and clamp waveBlend");

        Check(CameraFacingRules.TryComputeLookAngles(5f, 0f, 0f,
                CameraFacingRules.MaxSeatedWaveLookYawDegrees, CameraFacingRules.MaxSeatedLookPitchDegrees,
                out float sideWaveYaw, out float sideWavePitch) &&
            Math.Abs(sideWaveYaw - CameraFacingRules.MaxSeatedWaveLookYawDegrees) < 1e-4f &&
            Math.Abs(sideWavePitch) < 1e-4f,
            "TryComputeLookAngles must clamp to MaxSeatedWaveLookYawDegrees for seated wave");

        foreach (bool hasUpperChest in new[] { true, false })
        {
            foreach (float blend in new[] { 0f, 0.5f, 1f })
            {
                var weights = CameraFacingRules.ComputeUpperBodyLookWeights(blend, hasUpperChest);
                float torsoYaw = weights.SpineYaw + weights.ChestYaw + weights.UpperChestYaw;
                float totalYaw = torsoYaw + weights.NeckYaw + weights.HeadYaw;
                float totalPitch = weights.NeckPitch + weights.HeadPitch;
                Check(Math.Abs(totalYaw - 1f) < 1e-5f,
                    $"Total yaw weights must sum to 1 (hasUpperChest={hasUpperChest}, blend={blend})");
                Check(Math.Abs(totalPitch - 1f) < 1e-5f,
                    $"Total pitch weights must sum to 1 (hasUpperChest={hasUpperChest}, blend={blend})");
                if (blend == 0f)
                    Check(Math.Abs(torsoYaw - 0.20f) < 1e-5f,
                        $"Idle torso yaw sum must be 0.20 (hasUpperChest={hasUpperChest})");
                if (blend == 1f)
                    Check(Math.Abs(torsoYaw - 0.70f) < 1e-5f,
                        $"Wave torso yaw sum must be 0.70 (hasUpperChest={hasUpperChest})");
                if (!hasUpperChest)
                    Check(weights.UpperChestYaw == 0f, "UpperChestYaw must be 0 when UpperChest bone is absent");
            }
        }

        Check(!CameraFacingRules.TryComputeRawLookAngles(0f, 0f, 0f, out _, out _),
            "Zero vector must return false for TryComputeRawLookAngles");
        Check(CameraFacingRules.TryComputeRawLookAngles(1f, 0f, 0f, out float rawSideYaw, out float rawSidePitch) &&
            Math.Abs(rawSideYaw - 90f) < 1e-4f && Math.Abs(rawSidePitch) < 1e-4f,
            "TryComputeRawLookAngles must return unclamped 90 deg for +X");

        CameraFacingRules.ComputeHeadCorrection(18f, 0f, 0f, 0f, out float cancelYaw, out float cancelPitch);
        Check(Math.Abs(cancelYaw - (-18f)) < 1e-4f && Math.Abs(cancelPitch) < 1e-4f,
            "ComputeHeadCorrection must cancel baked head turn");

        CameraFacingRules.ComputeHeadCorrection(170f, 0f, -170f, 0f, out float wrapYaw, out _);
        Check(Math.Abs(wrapYaw - 20f) < 1e-4f,
            "ComputeHeadCorrection must wrap across +/-180 degrees");

        CameraFacingRules.ComputeHeadCorrection(-100f, -60f, 100f, 60f, out float clampedDeltaYaw, out float clampedDeltaPitch);
        Check(Math.Abs(clampedDeltaYaw - (-CameraFacingRules.MaxHeadCorrectionYawDegrees)) < 1e-4f &&
            Math.Abs(clampedDeltaPitch - CameraFacingRules.MaxHeadCorrectionPitchDegrees) < 1e-4f,
            "ComputeHeadCorrection must clamp large yaw/pitch deltas");
    }

    static void ExpressionMapResolverRules()
    {
        var modelKeys = new HashSet<ExpressionTargetKey>
        {
            new(false, "happy"),
            new(false, "angry"),
            new(false, "sad"),
            new(false, "relaxed"),
            new(false, "surprised"),
            new(true, "Smug"),
        };

        Dictionary<ExpressionTargetKey, float> Apply(
            ExpressionMapResolver resolver,
            IReadOnlyList<ExpressionRuleEntry> rules,
            string expression,
            List<string> warnings)
        {
            var state = modelKeys.ToDictionary(k => k, _ => 0f);
            List<ExpressionWeightTarget> ops = resolver.ResolveWeights(rules, expression, modelKeys.Contains, warnings.Add);
            foreach (ExpressionWeightTarget op in ops)
                state[op.Key] = op.Weight;
            return state;
        }

        // 1. Default map produces identical weights to the original 5-preset table.
        var defaultRules = new List<ExpressionRuleEntry>
        {
            new(Expressions.Neutral, Array.Empty<ExpressionWeightTarget>()),
            new(Expressions.Happy, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "happy"), 1f) }),
            new(Expressions.Angry, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "angry"), 1f) }),
            new(Expressions.Sad, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "sad"), 1f) }),
            new(Expressions.Relaxed, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "relaxed"), 1f) }),
            new(Expressions.Surprised, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "surprised"), 1f) }),
        };

        var resolver = new ExpressionMapResolver();
        var warnings = new List<string>();
        var happyState = Apply(resolver, defaultRules, Expressions.Happy, warnings);
        Check(warnings.Count == 0);
        Check(happyState[new(false, "happy")] == 1f && happyState[new(false, "sad")] == 0f);

        var neutralState = Apply(resolver, defaultRules, Expressions.Neutral, warnings);
        Check(neutralState.Values.All(w => w == 0f));

        // 2. Remapping happy -> relaxed + custom Smug, plus a missing custom key -> warns ONCE and does not throw.
        var customRules = new List<ExpressionRuleEntry>
        {
            new(Expressions.Neutral, Array.Empty<ExpressionWeightTarget>()),
            new(Expressions.Happy, new[]
            {
                new ExpressionWeightTarget(new ExpressionTargetKey(false, "relaxed"), 0.8f),
                new ExpressionWeightTarget(new ExpressionTargetKey(true, "Smug"), 0.6f),
                new ExpressionWeightTarget(new ExpressionTargetKey(true, "DoesNotExist"), 1f),
                new ExpressionWeightTarget(new ExpressionTargetKey(true, "   "), 1f),
            }),
            new(Expressions.Angry, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "angry"), 1f) }),
            new(Expressions.Sad, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "sad"), 1f) }),
            new(Expressions.Relaxed, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "relaxed"), 1f) }),
            new(Expressions.Surprised, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "surprised"), 1f) }),
        };

        var customResolver = new ExpressionMapResolver();
        var customWarnings = new List<string>();
        var weights1 = Apply(customResolver, customRules, Expressions.Happy, customWarnings);
        Check(weights1[new(false, "relaxed")] == 0.8f && weights1[new(true, "Smug")] == 0.6f && weights1[new(false, "happy")] == 0f);
        Check(customWarnings.Count == 2, "Expected 1 warning for missing custom key and 1 for empty custom name, got " + customWarnings.Count);

        // Calling happy again must NOT repeat the warnings!
        Apply(customResolver, customRules, Expressions.Happy, customWarnings);
        Check(customWarnings.Count == 2, "Warnings must be logged only once");

        // Switching to angry resets relaxed and Smug back to 0!
        List<ExpressionWeightTarget> angryOps = customResolver.ResolveWeights(customRules, Expressions.Angry, modelKeys.Contains, customWarnings.Add);
        Check(angryOps.Any(o => o.Key.Equals(new ExpressionTargetKey(false, "relaxed")) && o.Weight == 0f));
        Check(angryOps.Any(o => o.Key.Equals(new ExpressionTargetKey(true, "Smug")) && o.Weight == 0f));
        Check(angryOps.Last().Key.Equals(new ExpressionTargetKey(false, "angry")) && angryOps.Last().Weight == 1f);

        // 3. Unreadable / null map warns ONCE and falls back to built-in 5 presets.
        var fallbackResolver = new ExpressionMapResolver();
        var fallbackWarnings = new List<string>();
        var fb1 = Apply(fallbackResolver, null, Expressions.Surprised, fallbackWarnings);
        Check(fb1[new(false, "surprised")] == 1f && fb1[new(false, "happy")] == 0f);
        Check(fallbackWarnings.Count == 1);
        Apply(fallbackResolver, null, Expressions.Happy, fallbackWarnings);
        Check(fallbackWarnings.Count == 1, "Missing map warning must be logged only once");
    }
}
