using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Desktop;
using Serene.Shared.Contract;

// S1 regression tests: contract 1.2 (room.editingFurniture), 1.1 compatibility,
// 2nd state.snapshot full mirror replacement, single-furniture occupied state.changed,
// and PermissionManager busy rejection for body actions only (express allowed).
[SupportedOSPlatform("windows")]
static class RoomStateAndBusyTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("s1 contract 1.2 round trip, editingFurniture read/write and 1.1 peer compatibility", Sync(Contract12And11Compatibility)),
        ("s1 second state.snapshot replaces mirror and removes deleted furniture in System Core and Agent Core", SecondSnapshotRemovesDeletedFurniture),
        ("s1 state.changed with single furniture item updates occupied in System Core and Agent Core", SingleFurnitureOccupiedStateChanged),
        ("s1 permission manager rejects body intents with busy when editingFurniture is true and allows express", Sync(PermissionManagerBusyRules)),
        ("s1 Pipe B room.editingFurniture state.changed gates body intents over Pipe A while allowing express", EndToEndPipeBEditingFurnitureBusyGate),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }
    static string NewPipeName() => "serene-s1-tests-" + Guid.NewGuid().ToString("N");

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
        string directory = Path.Combine(parent, "serene-s1-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static StatePayload MakeSnapshot(string roomId, bool editing, params (string Id, bool Seat, bool Occupied)[] items) => new()
    {
        Character = new CharacterState
        {
            Action = CharacterActions.Idle,
            Expression = Expressions.Neutral,
            ControlledBy = ControlledBy.None,
            ModelId = "mogana",
            ObservedAt = 100
        },
        Room = new RoomState { Id = roomId, EditingFurniture = editing, ObservedAt = 100 },
        Furniture = items.Select(item => new FurnitureState
        {
            FurnitureId = item.Id,
            Capabilities = item.Seat ? new List<string> { FurnitureCapabilities.Seat } : new List<string>(),
            Occupied = item.Occupied,
            ObservedAt = 100
        }).ToList()
    };

    static void Contract12And11Compatibility()
    {
        Check(ContractVersion.Major == 1 && ContractVersion.Minor == 2 && ContractVersion.Current == "1.2");
        Check(ContractVersion.Check("1.2") == VersionCompatibility.Same && ContractVersion.CanConnect("1.2"));
        Check(ContractVersion.Check("1.1") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.1"));

        // 1.2 state.changed with room.editingFurniture = true -> JSON camelCase -> round trip.
        Envelope startDrag = Envelope.Create(
            MessageKind.Event,
            MessageTypes.StateChanged,
            MessageSource.Unity,
            1,
            new StatePayload { Room = new RoomState { Id = "cozy", EditingFurniture = true, ObservedAt = 500 } });
        byte[] encodedStart = ContractJson.Encode(startDrag);
        JObject startObj = JObject.Parse(Encoding.UTF8.GetString(encodedStart));
        Check((string)startObj["contractVersion"] == "1.2");
        Check(startObj["payload"]!["room"]!["editingFurniture"]!.Value<bool>() == true);
        Check(startObj["payload"]!["character"] == null && startObj["payload"]!["furniture"] == null);

        StatePayload decodedStart = ContractJson.Decode(encodedStart).ReadPayload<StatePayload>();
        Check(decodedStart.Room is { Id: "cozy", EditingFurniture: true, ObservedAt: 500 });

        // 1.2 state.changed with room.editingFurniture = false.
        Envelope endDrag = Envelope.Create(
            MessageKind.Event,
            MessageTypes.StateChanged,
            MessageSource.Unity,
            2,
            new StatePayload { Room = new RoomState { Id = "cozy", EditingFurniture = false, ObservedAt = 600 } });
        byte[] encodedEnd = ContractJson.Encode(endDrag);
        JObject endObj = JObject.Parse(Encoding.UTF8.GetString(encodedEnd));
        Check(endObj["payload"]!["room"]!["editingFurniture"]!.Value<bool>() == false);
        StatePayload decodedEnd = ContractJson.Decode(encodedEnd).ReadPayload<StatePayload>();
        Check(decodedEnd.Room is { Id: "cozy", EditingFurniture: false, ObservedAt: 600 });

        // 1.1 peer sending state.snapshot WITHOUT editingFurniture field -> reads cleanly as false.
        string v11Snapshot = """
            {
              "contractVersion": "1.1",
              "id": "00000000-0000-0000-0000-000000000111",
              "kind": "event",
              "type": "state.snapshot",
              "source": "unity",
              "seq": 1,
              "sentAt": 1796371200000,
              "payload": {
                "character": { "action": "idle", "expression": "neutral", "controlledBy": "none", "modelId": "mogana", "observedAt": 1 },
                "room": { "id": "cozy", "observedAt": 1 },
                "furniture": [
                  { "furnitureId": "chair-01", "capabilities": ["seat"], "occupied": false, "observedAt": 1 }
                ]
              }
            }
            """;
        Envelope v11Env = ContractJson.Decode(Encoding.UTF8.GetBytes(v11Snapshot));
        Check(ContractVersion.CanConnect(v11Env.ContractVersion));
        StatePayload v11State = v11Env.ReadPayload<StatePayload>();
        Check(v11State.Room != null && v11State.Room.Id == "cozy" && v11State.Room.EditingFurniture == false);
        Check(v11State.Furniture.Count == 1 && v11State.Furniture[0].FurnitureId == "chair-01");

        // Null editingFurniture field also reads as false (message-contract 4.1).
        string nullEditing = """
            {
              "contractVersion": "1.2",
              "id": "00000000-0000-0000-0000-000000000112",
              "kind": "event",
              "type": "state.changed",
              "source": "unity",
              "seq": 2,
              "sentAt": 1796371200001,
              "payload": { "room": { "id": "cozy", "editingFurniture": null, "observedAt": 2 } }
            }
            """;
        StatePayload nullState = ContractJson.Decode(Encoding.UTF8.GetBytes(nullEditing)).ReadPayload<StatePayload>();
        Check(nullState.Room != null && nullState.Room.EditingFurniture == false);
    }

    static Task SecondSnapshotRemovesDeletedFurniture() => TemporaryAsync(async dir =>
    {
        // 1. Direct StateMirror check: 2nd snapshot on same connection removes deleted furniture and raises seq floor.
        var mirror = new StateMirror();
        mirror.ApplySnapshot(1, MakeSnapshot("cozy", false, ("chair-01", true, false), ("chair-02", true, false), ("desk-01", false, false)));
        Check(mirror.Read().Furniture.Count == 3);

        mirror.ApplySnapshot(5, MakeSnapshot("cozy", false, ("chair-01", true, false), ("desk-01", false, false)));
        StatePayload afterDelete = mirror.Read();
        Check(afterDelete.Furniture.Count == 2);
        Check(afterDelete.Furniture.All(f => f.FurnitureId != "chair-02"), "Deleted furniture must vanish after 2nd snapshot");
        // Change with seq older than 2nd snapshot must be dropped (7.1).
        Check(!mirror.ApplyChange(4, new StatePayload { Room = new RoomState { Id = "cozy", EditingFurniture = true, ObservedAt = 4 } }));
        Check(!mirror.Read().Room.EditingFurniture);

        // 2. End-to-end over real Pipe B (RuntimeLinkServer) -> AgentCoordinator -> AgentCoreHost.
        string pipe = NewPipeName();
        await using var server = new RuntimeLinkServer(pipe);
        server.Start();

        var bridge = new RuntimeLinkCommandBridge(server);
        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), new PersonaStore(dir));
        var (sys, agent) = InMemoryChannel.CreatePair();
        var host = new AgentCoreHost(new DummyDialogueResponder());
        Task servePipeA = coordinator.ServeChannelAsync(sys);
        Task runAgent = host.RunAsync(agent);
        await WaitUntil(() => coordinator.IsReady, "Pipe A ready");

        using var unity = new RuntimeLinkClient(pipe, null, new[] { 50, 100 });
        unity.Start();
        await WaitUntil(() => server.IsConnected && unity.IsConnected, "Pipe B connected");

        // 1st snapshot: 3 furniture items.
        Check(await unity.TrySendAsync(MessageKind.Event, MessageTypes.StateSnapshot,
            MakeSnapshot("cozy", false, ("chair-01", true, false), ("chair-02", true, false), ("desk-01", false, false))));
        await WaitUntil(() => server.State?.Furniture?.Count == 3 && host.WorldState?.Furniture?.Count == 3,
            "1st snapshot in System Core and Agent Core");

        // 2nd snapshot on same connection: chair-02 deleted.
        Check(await unity.TrySendAsync(MessageKind.Event, MessageTypes.StateSnapshot,
            MakeSnapshot("cozy", false, ("chair-01", true, false), ("desk-01", false, false))));
        await WaitUntil(() =>
            server.State?.Furniture?.Count == 2 &&
            server.State.Furniture.All(f => f.FurnitureId != "chair-02") &&
            host.WorldState?.Furniture?.Count == 2 &&
            host.WorldState.Furniture.All(f => f.FurnitureId != "chair-02"),
            "2nd snapshot removes deleted furniture from both mirrors");

        // 3rd snapshot: room switch to relax with a different chair.
        Check(await unity.TrySendAsync(MessageKind.Event, MessageTypes.StateSnapshot,
            MakeSnapshot("relax", false, ("sofa-01", true, false))));
        await WaitUntil(() =>
            server.State?.Room?.Id == "relax" &&
            server.State.Furniture.Count == 1 &&
            server.State.Furniture[0].FurnitureId == "sofa-01" &&
            host.WorldState?.Room?.Id == "relax" &&
            host.WorldState.Furniture.Count == 1 &&
            host.WorldState.Furniture[0].FurnitureId == "sofa-01",
            "3rd snapshot replaces room and furniture in both mirrors");

        await sys.DisposeAsync();
        await Task.WhenAll(servePipeA, runAgent).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static Task SingleFurnitureOccupiedStateChanged() => TemporaryAsync(async dir =>
    {
        string pipe = NewPipeName();
        await using var server = new RuntimeLinkServer(pipe);
        server.Start();

        var bridge = new RuntimeLinkCommandBridge(server);
        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), new PersonaStore(dir));
        var (sys, agent) = InMemoryChannel.CreatePair();
        var host = new AgentCoreHost(new DummyDialogueResponder());
        Task servePipeA = coordinator.ServeChannelAsync(sys);
        Task runAgent = host.RunAsync(agent);
        await WaitUntil(() => coordinator.IsReady, "Pipe A ready");

        using var unity = new RuntimeLinkClient(pipe, null, new[] { 50, 100 });
        unity.Start();
        await WaitUntil(() => server.IsConnected && unity.IsConnected, "Pipe B connected");

        Check(await unity.TrySendAsync(MessageKind.Event, MessageTypes.StateSnapshot,
            MakeSnapshot("cozy", false, ("chair-01", true, false), ("desk-01", false, false))));
        await WaitUntil(() => host.WorldState?.Furniture?.Count == 2, "initial snapshot");

        // Character sits: send state.changed carrying only chair-01 with occupied=true.
        Check(await unity.TrySendAsync(MessageKind.Event, MessageTypes.StateChanged, new StatePayload
        {
            Furniture = new List<FurnitureState>
            {
                new()
                {
                    FurnitureId = "chair-01",
                    Capabilities = new List<string> { FurnitureCapabilities.Seat },
                    Occupied = true,
                    ObservedAt = 200
                }
            }
        }));

        await WaitUntil(() =>
            server.State?.Furniture?.Single(f => f.FurnitureId == "chair-01").Occupied == true &&
            host.WorldState?.Furniture?.Single(f => f.FurnitureId == "chair-01").Occupied == true,
            "chair-01 occupied=true in both mirrors");

        Check(server.State.Furniture.Count == 2 && !server.State.Furniture.Single(f => f.FurnitureId == "desk-01").Occupied);
        Check(server.State.Furniture.Single(f => f.FurnitureId == "chair-01").Capabilities.Contains(FurnitureCapabilities.Seat));
        Check(host.WorldState.Furniture.Count == 2 && !host.WorldState.Furniture.Single(f => f.FurnitureId == "desk-01").Occupied);
        Check(host.WorldState.Room.Id == "cozy");

        // Character stands up: send state.changed carrying only chair-01 with occupied=false.
        Check(await unity.TrySendAsync(MessageKind.Event, MessageTypes.StateChanged, new StatePayload
        {
            Furniture = new List<FurnitureState>
            {
                new()
                {
                    FurnitureId = "chair-01",
                    Capabilities = new List<string> { FurnitureCapabilities.Seat },
                    Occupied = false,
                    ObservedAt = 300
                }
            }
        }));

        await WaitUntil(() =>
            server.State?.Furniture?.Single(f => f.FurnitureId == "chair-01").Occupied == false &&
            host.WorldState?.Furniture?.Single(f => f.FurnitureId == "chair-01").Occupied == false,
            "chair-01 occupied=false in both mirrors");

        await sys.DisposeAsync();
        await Task.WhenAll(servePipeA, runAgent).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static void PermissionManagerBusyRules()
    {
        long now = 10_000;
        StatePayload editingState = MakeSnapshot("cozy", editing: true, ("chair-01", true, false), ("desk-01", false, false));
        StatePayload idleState = MakeSnapshot("cozy", editing: false, ("chair-01", true, false), ("desk-01", false, false));

        // Test both wired via isFurnitureEditing delegate (MainWindow style) and default constructor reading state.Room.EditingFurniture.
        StatePayload current = editingState;
        var managers = new[]
        {
            new PermissionManager(clock: () => now, isFurnitureEditing: () => current.Room?.EditingFurniture == true),
            new PermissionManager(clock: () => now)
        };

        int seq = 0;
        ActionIntentPayload MakeIntent(ActionIntent intent, long? expiresAt = null) => new()
        {
            DecisionId = "d-" + (++seq),
            ExpiresAt = expiresAt ?? now + 10_000,
            Intent = intent
        };

        foreach (PermissionManager pm in managers)
        {
            current = editingState;

            // Body actions must be rejected with busy while editingFurniture is true.
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Idle }), current) == PermissionDecision.Reject(ResultReasons.Busy));
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Sit }), current) == PermissionDecision.Reject(ResultReasons.Busy));
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Sit, FurnitureId = "chair-01" }), current) == PermissionDecision.Reject(ResultReasons.Busy));
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Work }), current) == PermissionDecision.Reject(ResultReasons.Busy));
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Work, FurnitureId = "chair-01" }), current) == PermissionDecision.Reject(ResultReasons.Busy));
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Gesture, GestureName = Gestures.Wave }), current) == PermissionDecision.Reject(ResultReasons.Busy));
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Gesture, GestureName = Gestures.Nod }), current) == PermissionDecision.Reject(ResultReasons.Busy));

            // express is unrelated to furniture and MUST be allowed even while editingFurniture is true (§6.4-4).
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Express, Expression = Expressions.Happy }), current) == PermissionDecision.Allow());
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Express, Expression = Expressions.Neutral, DurationMs = 3000 }), current) == PermissionDecision.Allow());

            // Earlier checks in §6.4 still take precedence over busy.
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Sit }, expiresAt: now - 1), current) == PermissionDecision.Reject(ResultReasons.Expired));
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = "dance" }), current) == PermissionDecision.Reject(ResultReasons.UnknownIntent));
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Sit, FurnitureId = "desk-01" }), current) == PermissionDecision.Reject(ResultReasons.NotPossible));

            // Once editingFurniture returns to false, body actions are allowed again.
            current = idleState;
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Idle }), current) == PermissionDecision.Allow());
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Sit, FurnitureId = "chair-01" }), current) == PermissionDecision.Allow());
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Work }), current) == PermissionDecision.Allow());
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Gesture, GestureName = Gestures.Wave }), current) == PermissionDecision.Allow());
            Check(pm.Evaluate(MakeIntent(new ActionIntent { Name = IntentNames.Express, Expression = Expressions.Sad }), current) == PermissionDecision.Allow());
        }
    }

    static Task EndToEndPipeBEditingFurnitureBusyGate() => TemporaryAsync(async dir =>
    {
        string pipe = NewPipeName();
        await using var server = new RuntimeLinkServer(pipe);
        server.Start();

        // Exact MainWindow wiring: PermissionManager reads runtimeLink.State?.Room?.EditingFurniture == true.
        var bridge = new RuntimeLinkCommandBridge(server);
        var permissionManager = new PermissionManager(isFurnitureEditing: () => server.State?.Room?.EditingFurniture == true);
        using var coordinator = new AgentCoordinator(bridge, permissionManager, new PersonaStore(dir));

        var (sys, agent) = InMemoryChannel.CreatePair();
        var agentResults = new ConcurrentQueue<ActionResultPayload>();
        Task servePipeA = coordinator.ServeChannelAsync(sys);
        Task agentLoop = Task.Run(async () =>
        {
            Task read = agent.RunAsync(async e =>
            {
                if (e.Type == MessageTypes.SessionStart)
                    await agent.RespondAsync(e, MessageTypes.SessionStartAck, new SessionStartAckPayload { PersonaId = PersonaStore.DefaultPersonaId });
                else if (e.Type == MessageTypes.ActionResult)
                    agentResults.Enqueue(e.ReadPayload<ActionResultPayload>());
            });
            await agent.RequestAsync(MessageTypes.Hello, new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current }, TimeSpan.FromSeconds(5));
            await read;
        });
        await WaitUntil(() => coordinator.IsReady, "Pipe A ready");

        var unityCommands = new ConcurrentQueue<CharacterCommandPayload>();
        using (var unity = new RuntimeLinkClient(pipe, null, new[] { 50, 100 }))
        {
            unity.MessageReceived += message =>
            {
                if (message.Type != MessageTypes.CharacterCommand) return;
                CharacterCommandPayload cmd = message.ReadPayload<CharacterCommandPayload>();
                unityCommands.Enqueue(cmd);
                string seat = cmd.Verb is CommandVerbs.ActionSitAt or CommandVerbs.ActionWorkAt ? "chair-01" : null;
                _ = Task.Run(async () =>
                {
                    await unity.TrySendAsync(MessageKind.Event, MessageTypes.CommandResult,
                        new CommandResultPayload { CommandId = cmd.CommandId, Status = ResultStatus.Accepted, FurnitureId = seat });
                    await unity.TrySendAsync(MessageKind.Event, MessageTypes.CommandResult,
                        new CommandResultPayload { CommandId = cmd.CommandId, Status = ResultStatus.Completed, FurnitureId = seat });
                });
            };
            unity.Start();
            await WaitUntil(() => server.IsConnected && unity.IsConnected, "Pipe B connected");

            // Initial snapshot: editingFurniture = false.
            Check(await unity.TrySendAsync(MessageKind.Event, MessageTypes.StateSnapshot,
                MakeSnapshot("cozy", editing: false, ("chair-01", true, false))));
            await WaitUntil(() => server.State?.Room?.Id == "cozy", "snapshot received");

            // User starts dragging furniture: room state.changed with editingFurniture = true.
            Check(await unity.TrySendAsync(MessageKind.Event, MessageTypes.StateChanged, new StatePayload
            {
                Room = new RoomState { Id = "cozy", EditingFurniture = true, ObservedAt = UnixTime.NowMilliseconds() }
            }));
            await WaitUntil(() => server.State?.Room?.EditingFurniture == true, "editingFurniture became true");

            long exp = UnixTime.NowMilliseconds() + 30_000;
            // All 4 body intents -> rejected/busy, none reach Unity.
            await agent.SendAsync(MessageKind.Command, MessageTypes.ActionIntent,
                new ActionIntentPayload { DecisionId = "busy-sit", ExpiresAt = exp, Intent = new ActionIntent { Name = IntentNames.Sit } });
            await agent.SendAsync(MessageKind.Command, MessageTypes.ActionIntent,
                new ActionIntentPayload { DecisionId = "busy-work", ExpiresAt = exp, Intent = new ActionIntent { Name = IntentNames.Work } });
            await agent.SendAsync(MessageKind.Command, MessageTypes.ActionIntent,
                new ActionIntentPayload { DecisionId = "busy-idle", ExpiresAt = exp, Intent = new ActionIntent { Name = IntentNames.Idle } });
            await agent.SendAsync(MessageKind.Command, MessageTypes.ActionIntent,
                new ActionIntentPayload { DecisionId = "busy-gesture", ExpiresAt = exp, Intent = new ActionIntent { Name = IntentNames.Gesture, GestureName = Gestures.Wave } });

            await WaitUntil(() => agentResults.Count == 4, "four busy rejections");
            var busyList = agentResults.ToList();
            foreach (string id in new[] { "busy-sit", "busy-work", "busy-idle", "busy-gesture" })
                Check(busyList.Single(r => r.DecisionId == id) is { Status: ResultStatus.Rejected, Reason: ResultReasons.Busy }, "Expected busy for " + id);
            Check(unityCommands.IsEmpty, "Rejected body intents must not reach Unity");

            // express MUST still go through while editingFurniture == true!
            await agent.SendAsync(MessageKind.Command, MessageTypes.ActionIntent,
                new ActionIntentPayload { DecisionId = "ok-express", ExpiresAt = exp, Intent = new ActionIntent { Name = IntentNames.Express, Expression = Expressions.Happy } });
            await WaitUntil(() => agentResults.Any(r => r.DecisionId == "ok-express" && r.Status == ResultStatus.Completed),
                "express completed during furniture drag");
            Check(unityCommands.Count == 1 && unityCommands.Single().Verb == CommandVerbs.ExpressionSet);

            // User finishes dragging: room state.changed with editingFurniture = false.
            Check(await unity.TrySendAsync(MessageKind.Event, MessageTypes.StateChanged, new StatePayload
            {
                Room = new RoomState { Id = "cozy", EditingFurniture = false, ObservedAt = UnixTime.NowMilliseconds() }
            }));
            await WaitUntil(() => server.State?.Room?.EditingFurniture == false, "editingFurniture became false");

            // Now sit MUST succeed!
            await agent.SendAsync(MessageKind.Command, MessageTypes.ActionIntent,
                new ActionIntentPayload { DecisionId = "ok-sit", ExpiresAt = exp, Intent = new ActionIntent { Name = IntentNames.Sit } });
            await WaitUntil(() => agentResults.Any(r => r.DecisionId == "ok-sit" && r.Status == ResultStatus.Completed),
                "sit completed after drag ended");
            Check(unityCommands.Any(c => c.Verb == CommandVerbs.ActionSitAt));
        }

        // Verify a 1.1 Unity peer (sending hello 1.1 and snapshot without editingFurniture) connects cleanly and is treated as not editing.
        await WaitUntil(() => !server.IsConnected, "previous unity disconnected");
        using (var rawPipe = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await rawPipe.ConnectAsync(5000);
            var conn = new MessageConnection(rawPipe, MessageSource.Unity);
            Task readLoop = conn.RunAsync(async e =>
            {
                if (e.Type != MessageTypes.CharacterCommand) return;
                CharacterCommandPayload cmd = e.ReadPayload<CharacterCommandPayload>();
                await conn.SendAsync(MessageKind.Event, MessageTypes.CommandResult,
                    new CommandResultPayload { CommandId = cmd.CommandId, Status = ResultStatus.Accepted, FurnitureId = "chair-01" });
                await conn.SendAsync(MessageKind.Event, MessageTypes.CommandResult,
                    new CommandResultPayload { CommandId = cmd.CommandId, Status = ResultStatus.Completed, FurnitureId = "chair-01" });
            });
            Envelope ack = await conn.RequestAsync(MessageTypes.Hello,
                new HelloPayload { Role = PeerRoles.Unity, ContractVersion = "1.1" }, TimeSpan.FromSeconds(5));
            Check(ack.Type == MessageTypes.HelloAck && ack.ReadPayload<HelloPayload>().ContractVersion == "1.2");

            // Send raw 1.1 snapshot without editingFurniture field.
            string v11Raw = """
                {
                  "contractVersion": "1.1",
                  "id": "00000000-0000-0000-0000-000000000119",
                  "kind": "event",
                  "type": "state.snapshot",
                  "source": "unity",
                  "seq": 2,
                  "sentAt": 1796371200000,
                  "payload": {
                    "character": { "action": "idle", "expression": "neutral", "controlledBy": "none", "modelId": "mogana", "observedAt": 1 },
                    "room": { "id": "cozy", "observedAt": 1 },
                    "furniture": [ { "furnitureId": "chair-01", "capabilities": ["seat"], "occupied": false, "observedAt": 1 } ]
                  }
                }
                """;
            await MessageFraming.WriteAsync(rawPipe, Encoding.UTF8.GetBytes(v11Raw));
            await WaitUntil(() => server.State?.Room?.Id == "cozy", "1.1 snapshot received");
            Check(server.State.Room.EditingFurniture == false, "Missing editingFurniture from 1.1 peer must default to false");

            long exp2 = UnixTime.NowMilliseconds() + 30_000;
            await agent.SendAsync(MessageKind.Command, MessageTypes.ActionIntent,
                new ActionIntentPayload { DecisionId = "v11-sit", ExpiresAt = exp2, Intent = new ActionIntent { Name = IntentNames.Sit } });
            await WaitUntil(() => agentResults.Any(r => r.DecisionId == "v11-sit" && r.Status == ResultStatus.Completed),
                "sit allowed for 1.1 peer");

            conn.Dispose();
            await readLoop.WaitAsync(TimeSpan.FromSeconds(5));
        }

        await sys.DisposeAsync();
        await Task.WhenAll(servePipeA, agentLoop).WaitAsync(TimeSpan.FromSeconds(5));
    });
}
