using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Characters;
using Serene.Desktop;
using Serene.Shared.Contract;

// S2 regression tests: CharacterModelId validation, settings.json modelPersonas resolution & preservation,
// single session.start resend on modelId change, no resend when persona unchanged or Unity disconnects,
// deferral during in-flight dialogue, queuing user message until session.start.ack,
// and UI-independent persona view state (assistant name & separate history per persona).
[SupportedOSPlatform("windows")]
static class ModelAndPersonaSwitchTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("s2 character modelId validation accepts lowercase alphanumeric/hyphen slugs and rejects invalid forms", Sync(CharacterModelIdValidation)),
        ("s2 persona resolution follows modelPersonas -> default table -> personaId -> mogana and ignores/logs invalid entries", Sync(PersonaResolutionPrecedenceAndInvalidEntries)),
        ("s2 SaveImagePath preserves modelPersonas alongside personaId and unknown keys", Sync(SaveImagePathPreservesModelPersonas)),
        ("s2 modelId change resends session.start once, skips unchanged persona, keeps persona on Unity disconnect, reloads on request", ModelIdChangeResendsSessionStartOnceAndKeepsOnDisconnect),
        ("s2 persona switch waits for in-flight dialogue reply/failure and queues user message until session.start.ack", PersonaSwitchOrderingWithInFlightDialogueAndPreAckMessage),
        ("s2 headless persona view state swaps assistant display name and history cleanly across persona switches", HeadlessViewStateUpdatesNameAndHistoryOnSwitch),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 8000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(20);
        }
    }

    static void Temporary(Action<string> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-s2-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static async Task TemporaryAsync(Func<string, Task> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-s2-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    sealed class FakeRuntimeBridge : IRuntimeCommandBridge
    {
        public bool Connected { get; set; } = true;
        public StatePayload CurrentState { get; set; }

        public bool IsConnected => Connected;
        public StatePayload State => CurrentState;
        public event Action<bool> ConnectionChanged;
        public event Action<StatePayload> StateSnapshotReceived;
        public event Action<StatePayload> StateChangedReceived;
        public event Action<CommandResultPayload> CommandResultReceived { add { } remove { } }

        public void PushSnapshot(string modelId)
        {
            var payload = new StatePayload
            {
                Character = new CharacterState
                {
                    Action = CharacterActions.Idle,
                    Expression = Expressions.Neutral,
                    ControlledBy = ControlledBy.None,
                    ModelId = modelId,
                    ObservedAt = UnixTime.NowMilliseconds()
                },
                Room = new RoomState { Id = "cozy", EditingFurniture = false, ObservedAt = UnixTime.NowMilliseconds() },
                Furniture = new List<FurnitureState>()
            };
            CurrentState = payload;
            StateSnapshotReceived?.Invoke(payload);
        }

        public void PushCharacterChange(string modelId)
        {
            var payload = new StatePayload
            {
                Character = new CharacterState
                {
                    Action = CharacterActions.Idle,
                    Expression = Expressions.Neutral,
                    ControlledBy = ControlledBy.None,
                    ModelId = modelId,
                    ObservedAt = UnixTime.NowMilliseconds()
                }
            };
            if (CurrentState != null) CurrentState.Character = payload.Character;
            StateChangedReceived?.Invoke(payload);
        }

        public void DisconnectUnity()
        {
            Connected = false;
            CurrentState = null;
            ConnectionChanged?.Invoke(false);
        }

        public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs args, string decisionId = null,
            string correlationId = null, CancellationToken cancellationToken = default, string commandId = null) =>
            Task.FromResult(new CommandResultPayload
            {
                CommandId = commandId ?? Envelope.NewId(),
                Status = ResultStatus.Completed
            });

        public Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    static void CharacterModelIdValidation()
    {
        foreach (string valid in new[] { "sendagaya-shino", "mogana", "a", "model-01", "vrm2-beta-3" })
            Check(CharacterModelId.IsValid(valid), "Expected valid modelId: " + valid);

        foreach (string invalid in new[] { null, "", " ", "Sendagaya-Shino", "bad_id", "-leading", "trailing-", "-", "a b", "../escape", "a/b", "日本語" })
            Check(!CharacterModelId.IsValid(invalid), "Expected invalid modelId: " + (invalid ?? "<null>"));
    }

    static void PersonaResolutionPrecedenceAndInvalidEntries() => Temporary(dir =>
    {
        var store = new SettingsStore(dir);
        string settingsPath = Path.Combine(dir, "settings.json");
        var logs = new List<string>();

        // 1. Missing settings.json -> built-in default table (mogana -> mogana, sendagaya-shino -> shino), others -> mogana.
        PersonaResolver missing = store.LoadPersonaResolver(logs.Add);
        Check(missing.FallbackPersonaId == "mogana");
        Check(missing.ResolveForModel("mogana") == "mogana");
        Check(missing.ResolveForModel("sendagaya-shino") == "shino");
        Check(missing.ResolveForModel("unknown-model") == "mogana");
        Check(missing.ResolveForModel(null) == "mogana");
        Check(logs.Count == 0);

        // 2. Empty modelPersonas with custom personaId -> built-in default table still applies before personaId.
        File.WriteAllText(settingsPath, """
            {
              "personaId": "luna",
              "modelPersonas": {}
            }
            """, new UTF8Encoding(false));
        PersonaResolver emptyMap = store.LoadPersonaResolver(logs.Add);
        Check(logs.Count == 0);
        Check(emptyMap.FallbackPersonaId == "luna");
        Check(emptyMap.ResolveForModel("mogana") == "mogana");
        Check(emptyMap.ResolveForModel("sendagaya-shino") == "shino");
        Check(emptyMap.ResolveForModel("unmapped-model") == "luna");
        Check(emptyMap.ResolveForModel("") == "luna");

        // 3. modelPersonas overrides the built-in default table and maps additional models.
        File.WriteAllText(settingsPath, """
            {
              "personaId": "luna",
              "modelPersonas": {
                "mogana": "custom-mogana",
                "sendagaya-shino": "mogana",
                "alt-vrm": "shino"
              }
            }
            """, new UTF8Encoding(false));
        PersonaResolver overridden = store.LoadPersonaResolver(logs.Add);
        Check(logs.Count == 0);
        Check(overridden.FallbackPersonaId == "luna");
        Check(overridden.ResolveForModel("mogana") == "custom-mogana");
        Check(overridden.ResolveForModel("sendagaya-shino") == "mogana");
        Check(overridden.ResolveForModel("alt-vrm") == "shino");
        Check(overridden.ResolveForModel("unmapped-model") == "luna");

        // 4. modelPersonas present + personaId absent -> unmapped falls back to mogana, defaults still work.
        File.WriteAllText(settingsPath, """
            {
              "modelPersonas": {
                "alt-vrm": "shino"
              }
            }
            """, new UTF8Encoding(false));
        PersonaResolver noPersonaId = store.LoadPersonaResolver(logs.Add);
        Check(logs.Count == 0);
        Check(noPersonaId.FallbackPersonaId == "mogana");
        Check(noPersonaId.ResolveForModel("alt-vrm") == "shino");
        Check(noPersonaId.ResolveForModel("sendagaya-shino") == "shino");
        Check(noPersonaId.ResolveForModel("mogana") == "mogana");
        Check(noPersonaId.ResolveForModel("other-vrm") == "mogana");

        // 5. Invalid personaId values inside modelPersonas -> ignored and logged; built-in defaults and fallback still work.
        File.WriteAllText(settingsPath, """
            {
              "personaId": "luna",
              "modelPersonas": {
                "good-vrm": "shino",
                "sendagaya-shino": "../bad-override",
                "bad-traversal": "../escape",
                "bad-slash": "a/b",
                "bad-empty": "   ",
                "bad-number": 42,
                "": "shino"
              }
            }
            """, new UTF8Encoding(false));
        logs.Clear();
        PersonaResolver mixed = store.LoadPersonaResolver(logs.Add);
        Check(mixed.ResolveForModel("good-vrm") == "shino");
        Check(mixed.ResolveForModel("sendagaya-shino") == "shino", "Invalid override must fall back to built-in default table");
        Check(mixed.ResolveForModel("bad-traversal") == "luna");
        Check(mixed.ResolveForModel("bad-slash") == "luna");
        Check(mixed.ResolveForModel("bad-empty") == "luna");
        Check(mixed.ResolveForModel("bad-number") == "luna");
        Check(logs.Count == 6, $"Expected 6 warnings for invalid modelPersonas entries, got {logs.Count}");

        // 6. Non-object modelPersonas -> ignored and logged; built-in defaults and fallback still work.
        File.WriteAllText(settingsPath, """{"modelPersonas":["not-an-object"]}""", new UTF8Encoding(false));
        logs.Clear();
        PersonaResolver nonObj = store.LoadPersonaResolver(logs.Add);
        Check(nonObj.ResolveForModel("mogana") == "mogana");
        Check(nonObj.ResolveForModel("sendagaya-shino") == "shino");
        Check(nonObj.ResolveForModel("unknown") == "mogana");
        Check(logs.Count == 1);
    });

    static void SaveImagePathPreservesModelPersonas() => Temporary(dir =>
    {
        var store = new SettingsStore(dir);
        string settingsPath = Path.Combine(dir, "settings.json");

        File.WriteAllText(settingsPath, """
            {
              "personaId": "mogana",
              "modelPersonas": {
                "sendagaya-shino": "mogana",
                "second-vrm": "shino"
              },
              "extraKey": "keep-me"
            }
            """, new UTF8Encoding(false));

        store.SaveImagePath("C:/pictures/wallpaper.png");

        Check(store.LoadImagePath() == "C:/pictures/wallpaper.png");
        PersonaResolver reloaded = store.LoadPersonaResolver();
        Check(reloaded.FallbackPersonaId == "mogana");
        Check(reloaded.ResolveForModel("sendagaya-shino") == "mogana");
        Check(reloaded.ResolveForModel("second-vrm") == "shino");

        JObject saved = JObject.Parse(File.ReadAllText(settingsPath, Encoding.UTF8));
        Check((string)saved["extraKey"] == "keep-me");
        Check((string)saved["modelPersonas"]!["second-vrm"] == "shino");
    });

    static Task ModelIdChangeResendsSessionStartOnceAndKeepsOnDisconnect() => TemporaryAsync(async dir =>
    {
        var bridge = new FakeRuntimeBridge();
        var personaStore = new PersonaStore(dir);
        var resolver = new PersonaResolver(
            fallbackPersonaId: "mogana",
            modelPersonas: new Dictionary<string, string>
            {
                ["shino-v2"] = "shino"
            });

        using var coordinator = new AgentCoordinator(
            bridge,
            new PermissionManager(),
            personaStore,
            defaultPersonaId: resolver.FallbackPersonaId,
            personaResolver: resolver);

        var receivedSessionStarts = new ConcurrentQueue<SessionStartPayload>();
        var personaEvents = new ConcurrentQueue<string>();
        coordinator.PersonaChanged += personaEvents.Enqueue;

        var (sys, agent) = InMemoryChannel.CreatePair();
        Task serveTask = coordinator.ServeChannelAsync(sys);
        Task agentTask = Task.Run(async () =>
        {
            Task read = agent.RunAsync(async env =>
            {
                if (env.Type == MessageTypes.SessionStart)
                {
                    SessionStartPayload payload = env.ReadPayload<SessionStartPayload>();
                    receivedSessionStarts.Enqueue(payload);
                    await agent.RespondAsync(env, MessageTypes.SessionStartAck,
                        new SessionStartAckPayload { PersonaId = payload.PersonaId });
                }
            });
            await agent.RequestAsync(MessageTypes.Hello,
                new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current },
                TimeSpan.FromSeconds(5));
            await read;
        });

        await WaitUntil(() => coordinator.IsReady, "coordinator ready");
        Check(receivedSessionStarts.Count == 1);
        Check(receivedSessionStarts.TryPeek(out SessionStartPayload initial) && initial.PersonaId == "mogana");
        Check(coordinator.CurrentPersonaId == "mogana");

        // Snapshot with "mogana" maps via built-in default table to the SAME persona ("mogana") -> must NOT resend session.start.
        bridge.PushSnapshot("mogana");
        await Task.Delay(120);
        Check(receivedSessionStarts.Count == 1, $"Expected 1 session.start (no resend for same persona), got {receivedSessionStarts.Count}");
        Check(personaEvents.IsEmpty);

        // Model changes to "sendagaya-shino" -> resolves via built-in default table to "shino" -> resends session.start ONCE and ensures persona directory.
        bridge.PushCharacterChange("sendagaya-shino");
        await WaitUntil(() => coordinator.CurrentPersonaId == "shino" && personaEvents.Count == 1, "switch to shino");
        Check(receivedSessionStarts.Count == 2, $"Expected 2 session.start messages, got {receivedSessionStarts.Count}");
        SessionStartPayload second = receivedSessionStarts.ToArray()[1];
        Check(second.PersonaId == "shino");
        Check(File.Exists(Path.Combine(second.MemoryPath, "persona.json")), "EnsurePersonaDirectory must create persona.json");

        // Model changes to "shino-v2" which ALSO resolves to "shino" -> must NOT resend session.start.
        bridge.PushCharacterChange("shino-v2");
        await Task.Delay(120);
        Check(receivedSessionStarts.Count == 2, "Same resolved persona must not resend session.start");
        Check(personaEvents.Count == 1);

        // Unity disconnects -> persona MUST stay "shino" and no session.start sent.
        bridge.DisconnectUnity();
        await Task.Delay(120);
        Check(coordinator.CurrentPersonaId == "shino", "Unity disconnect must not change persona");
        Check(receivedSessionStarts.Count == 2);

        // Model changes back to "mogana" -> resolves to "mogana" -> resends once.
        bridge.PushCharacterChange("mogana");
        await WaitUntil(() => coordinator.CurrentPersonaId == "mogana" && personaEvents.Count == 2, "switch back to mogana");
        Check(receivedSessionStarts.Count == 3);

        // Persona settings page saved persona.json: the persona in use is started again once; another persona is not.
        coordinator.ReloadPersona("shino");
        await Task.Delay(120);
        Check(receivedSessionStarts.Count == 3, "reloading a persona not in use sends nothing");
        coordinator.ReloadPersona("mogana");
        await WaitUntil(() => receivedSessionStarts.Count == 4, "reload mogana");
        Check(receivedSessionStarts.ToArray()[3].PersonaId == "mogana" && coordinator.CurrentPersonaId == "mogana", "same persona reloaded");
        bridge.PushSnapshot("mogana");
        await Task.Delay(120);
        Check(receivedSessionStarts.Count == 4, "after the reload, the same persona is not sent again");

        await sys.DisposeAsync();
        await Task.WhenAll(serveTask, agentTask).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static Task PersonaSwitchOrderingWithInFlightDialogueAndPreAckMessage() => TemporaryAsync(async dir =>
    {
        var bridge = new FakeRuntimeBridge();
        var personaStore = new PersonaStore(dir);
        var resolver = new PersonaResolver(
            fallbackPersonaId: "mogana",
            modelPersonas: new Dictionary<string, string>
            {
                ["model-b"] = "shino",
                ["model-c"] = "luna"
            });

        using var coordinator = new AgentCoordinator(
            bridge,
            new PermissionManager(),
            personaStore,
            defaultPersonaId: "mogana",
            personaResolver: resolver);

        var timeline = new ConcurrentQueue<string>();
        var firstMessageArrived = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFirstReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thirdSessionStartArrived = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowThirdSessionAck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondMessageArrived = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        int sessionStartCount = 0;

        var (sys, agent) = InMemoryChannel.CreatePair();
        Task serveTask = coordinator.ServeChannelAsync(sys);
        Task agentTask = Task.Run(async () =>
        {
            Task read = agent.RunAsync(async env =>
            {
                if (env.Type == MessageTypes.SessionStart)
                {
                    SessionStartPayload payload = env.ReadPayload<SessionStartPayload>();
                    int index = Interlocked.Increment(ref sessionStartCount);
                    timeline.Enqueue($"session.start:{payload.PersonaId}");
                    if (index == 3)
                    {
                        // Hold the ack for the switch to "luna" so we can send a user message before ack returns.
                        thirdSessionStartArrived.TrySetResult(env);
                        _ = Task.Run(async () =>
                        {
                            await allowThirdSessionAck.Task;
                            timeline.Enqueue($"session.start.ack:{payload.PersonaId}");
                            await agent.RespondAsync(env, MessageTypes.SessionStartAck,
                                new SessionStartAckPayload { PersonaId = payload.PersonaId });
                        });
                        return;
                    }

                    timeline.Enqueue($"session.start.ack:{payload.PersonaId}");
                    await agent.RespondAsync(env, MessageTypes.SessionStartAck,
                        new SessionStartAckPayload { PersonaId = payload.PersonaId });
                }
                else if (env.Type == MessageTypes.DialogueUserMessage)
                {
                    DialogueUserMessagePayload msg = env.ReadPayload<DialogueUserMessagePayload>();
                    timeline.Enqueue($"user_message:{msg.Text}");
                    if (msg.Text == "first-turn")
                    {
                        firstMessageArrived.TrySetResult(env);
                        _ = Task.Run(async () =>
                        {
                            await allowFirstReply.Task;
                            timeline.Enqueue("reply:first-turn");
                            await agent.RespondAsync(env, MessageTypes.DialogueReply, new DialogueReplyPayload
                            {
                                ConversationId = msg.ConversationId,
                                Text = "reply-from-mogana"
                            });
                        });
                    }
                    else if (msg.Text == "during-switch")
                    {
                        secondMessageArrived.TrySetResult(env);
                        timeline.Enqueue("reply:during-switch");
                        await agent.RespondAsync(env, MessageTypes.DialogueReply, new DialogueReplyPayload
                        {
                            ConversationId = msg.ConversationId,
                            Text = "reply-from-luna"
                        });
                    }
                }
            });
            await agent.RequestAsync(MessageTypes.Hello,
                new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current },
                TimeSpan.FromSeconds(5));
            await read;
        });

        await WaitUntil(() => coordinator.IsReady, "coordinator ready");

        // --- Part 1: Model changes WHILE waiting for a reply -> session.start MUST wait until after reply ---
        Task<(DialogueReplyPayload Reply, string PersonaId)> firstTurnTask =
            coordinator.SendUserMessageWithPersonaAsync("first-turn");
        await firstMessageArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Switch model while first-turn is still in flight.
        bridge.PushCharacterChange("model-b");
        await Task.Delay(150);
        Check(sessionStartCount == 1, $"session.start must wait until in-flight reply finishes, got count={sessionStartCount}");
        Check(coordinator.CurrentPersonaId == "mogana");

        // Release first-turn reply -> reply completes as "mogana", THEN session.start("shino") fires!
        allowFirstReply.TrySetResult();
        (DialogueReplyPayload firstReply, string firstPersona) = await firstTurnTask.WaitAsync(TimeSpan.FromSeconds(5));
        Check(firstReply.Text == "reply-from-mogana" && firstPersona == "mogana");

        await WaitUntil(() => coordinator.CurrentPersonaId == "shino", "deferred switch to shino completed");
        Check(sessionStartCount == 2);

        // --- Part 2: User sends message BEFORE session.start.ack returns -> user_message MUST wait until AFTER ack ---
        bridge.PushCharacterChange("model-c"); // maps to "luna", whose ack is held by allowThirdSessionAck
        await thirdSessionStartArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Task<(DialogueReplyPayload Reply, string PersonaId)> duringSwitchTask =
            coordinator.SendUserMessageWithPersonaAsync("during-switch");
        await Task.Delay(150);
        Check(!secondMessageArrived.Task.IsCompleted, "dialogue.user_message must wait until session.start.ack arrives");

        // Release session.start.ack("luna") -> user_message is now sent to "luna"!
        allowThirdSessionAck.TrySetResult();
        (DialogueReplyPayload secondReply, string secondPersona) = await duringSwitchTask.WaitAsync(TimeSpan.FromSeconds(5));
        Check(secondReply.Text == "reply-from-luna" && secondPersona == "luna");
        Check(coordinator.CurrentPersonaId == "luna");

        // Verify strict chronological order in timeline.
        string[] events = timeline.ToArray();
        int idxReply1 = Array.IndexOf(events, "reply:first-turn");
        int idxStartShino = Array.IndexOf(events, "session.start:shino");
        int idxAckLuna = Array.IndexOf(events, "session.start.ack:luna");
        int idxMsg2 = Array.IndexOf(events, "user_message:during-switch");
        Check(idxReply1 >= 0 && idxStartShino > idxReply1, "session.start:shino must come after reply:first-turn");
        Check(idxAckLuna >= 0 && idxMsg2 > idxAckLuna, "user_message:during-switch must come after session.start.ack:luna");

        await sys.DisposeAsync();
        await Task.WhenAll(serveTask, agentTask).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static Task HeadlessViewStateUpdatesNameAndHistoryOnSwitch() => TemporaryAsync(async dir =>
    {
        var bridge = new FakeRuntimeBridge();
        var personaStore = new PersonaStore(dir);
        // Empty settings.json: relies purely on built-in default table (mogana -> mogana, sendagaya-shino -> shino).
        var settingsStore = new SettingsStore(dir);
        PersonaResolver resolver = settingsStore.LoadPersonaResolver();

        using var coordinator = new AgentCoordinator(
            bridge,
            new PermissionManager(),
            personaStore,
            defaultPersonaId: resolver.FallbackPersonaId,
            personaResolver: resolver);

        var viewState = new ChatPersonaViewState(personaStore, ChatStrings.Default);
        ChatPersonaSnapshot initialView = viewState.LoadPersona("mogana");
        Check(initialView.PersonaId == "mogana");
        Check(initialView.AssistantDisplayName == "もがな");
        Check(initialView.Messages.Count == 0);

        // Wire coordinator PersonaChanged -> headless viewState reload (same flow as MainWindow without WPF).
        var switchSignal = new TaskCompletionSource<ChatPersonaSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.PersonaChanged += personaId =>
        {
            ChatPersonaSnapshot next = viewState.LoadPersona(personaId);
            switchSignal.TrySetResult(next);
        };

        var (sys, agent) = InMemoryChannel.CreatePair();
        var host = new AgentCoreHost(new DummyDialogueResponder());
        Task serveTask = coordinator.ServeChannelAsync(sys);
        Task hostTask = host.RunAsync(agent);
        await WaitUntil(() => coordinator.IsReady, "coordinator ready");

        // Turn 1 with mogana -> saved in mogana/conversations.json.
        DialogueReplyPayload moganaReply = await coordinator.SendUserMessageAsync("こんにちは、もがな");
        Check(!string.IsNullOrWhiteSpace(moganaReply.Text));

        // Switch model to "sendagaya-shino" -> switches AgentCoreHost to "shino" via built-in default table and updates viewState.
        bridge.PushCharacterChange("sendagaya-shino");
        ChatPersonaSnapshot shinoView = await switchSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(host.ActivePersonaId == "shino");
        Check(shinoView.PersonaId == "shino");
        Check(shinoView.AssistantDisplayName == "シノ", $"Expected 'シノ', got '{shinoView.AssistantDisplayName}'");
        Check(shinoView.Messages.Count == 0, "Fresh shino history must not contain mogana messages");

        // Turn 2 with shino -> saved in shino/conversations.json.
        DialogueReplyPayload shinoReply = await coordinator.SendUserMessageAsync("シノ、よろしく");
        Check(!string.IsNullOrWhiteSpace(shinoReply.Text));

        // Switch back to "mogana" -> mogana name & mogana history restored.
        var backToMogana = new TaskCompletionSource<ChatPersonaSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.PersonaChanged += personaId =>
        {
            if (personaId == "mogana") backToMogana.TrySetResult(viewState.LoadPersona(personaId));
        };
        bridge.PushCharacterChange("mogana");
        ChatPersonaSnapshot moganaView = await backToMogana.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(host.ActivePersonaId == "mogana");
        Check(moganaView.PersonaId == "mogana");
        Check(moganaView.AssistantDisplayName == "もがな");
        Check(moganaView.Messages.Count == 2);
        Check(moganaView.Messages[0].Role == ChatMessageRole.User && moganaView.Messages[0].Text == "こんにちは、もがな");
        Check(moganaView.Messages[1].Role == ChatMessageRole.Assistant && moganaView.Messages[1].Text == moganaReply.Text);

        // Reloading shino view confirms shino's separate turn persisted intact.
        ChatPersonaSnapshot shinoReloaded = viewState.LoadPersona("shino");
        Check(shinoReloaded.AssistantDisplayName == "シノ");
        Check(shinoReloaded.Messages.Count == 2);
        Check(shinoReloaded.Messages[0].Text == "シノ、よろしく");
        Check(shinoReloaded.Messages[1].Text == shinoReply.Text);

        await sys.DisposeAsync();
        await Task.WhenAll(serveTask, hostTask).WaitAsync(TimeSpan.FromSeconds(5));
    });
}
