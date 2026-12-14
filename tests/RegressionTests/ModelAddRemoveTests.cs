using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Characters;
using Serene.Desktop;
using Serene.Shared.Contract;

// U3 headless regression tests:
// - Contract 1.3 roster.set, roster.set.result and models[] round-trip + 1.2 peer compatibility without disconnecting
// - modelId generation (Japanese names, collisions, disallowed characters)
// - Failed add (too large, non-glTF, Unity failed) leaves no copy and does not enter settings/list
// - Removing an added model clears added, modelPersonas, order and startupModelId and removes copy (keeping original)
// - Unity-independent startup model selection (startupModelId -> savedModelId -> mogana) and ordering
// - Offline add/sync-once on reconnect, active model persona switch resending session.start, and S-5 displayName
[SupportedOSPlatform("windows")]
static class ModelAddRemoveTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("u3 contract 1.3 roster.set, roster.set.result and models[] round trip and 1.2 peer connects without disconnecting", Contract13RosterRoundTripAnd12PeerCompatibility),
        ("u3 modelId generation handles Japanese names, collisions and disallowed characters", Sync(ModelIdGenerationRules)),
        ("u3 failed add (too large, non-glTF, Unity failed) leaves no copy and does not add to roster", FailedAddLeavesNoCopyOrEntry),
        ("u3 removing an added model clears added, modelPersonas, order, startupModelId and deletes copy while keeping original", RemoveModelCleansSettingsAndCopy),
        ("u3 startup model selector follows startupModelId -> savedModelId -> mogana and falls back when unavailable", Sync(StartupModelSelectionAndOrdering)),
        ("u3 offline add syncs once on Unity reconnect, active persona change resends session.start and S-5 uses displayName", OfflineSyncActivePersonaResendAndStatusDisplay),
        ("u3 concurrent settings.json saves from many threads keep every section (no IOException, no lost keys)", ConcurrentSettingsSavesKeepAllSections),
        ("u3 model.set contract round trip and Unity-independent switch decision rules", Sync(ModelSetContractAndSwitchPolicy)),
        ("u3 SelectModelAsync saves startupModelId on completed, skips save on failed, handles offline and initial snapshot marks active", SelectModelPersistenceAndInitialActiveSnapshot),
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

    static async Task TemporaryAsync(Func<string, Task> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-u3-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static byte[] FakeGlbHeader(int totalLength = 32)
    {
        byte[] bytes = new byte[Math.Max(12, totalLength)];
        // "glTF" magic + version 2 + length
        bytes[0] = (byte)'g';
        bytes[1] = (byte)'l';
        bytes[2] = (byte)'T';
        bytes[3] = (byte)'F';
        BitConverter.GetBytes(2u).CopyTo(bytes, 4);
        BitConverter.GetBytes((uint)bytes.Length).CopyTo(bytes, 8);
        return bytes;
    }

    sealed class FakeRosterTransport : IRosterSyncTransport
    {
        public bool Connected { get; set; }
        public StatePayload CurrentState { get; set; }
        public List<RosterSetPayload> SentPayloads { get; } = new();
        public List<(string Verb, CharacterCommandArgs Args)> SentCommands { get; } = new();
        public Func<RosterSetPayload, RosterSyncResponse> OnRosterSet { get; set; }
        public Func<string, CharacterCommandArgs, CommandResultPayload> OnCommand { get; set; }

        public bool IsConnected => Connected;
        public StatePayload State => CurrentState;
        public event Action<bool> ConnectionChanged;
        public event Action<StatePayload> StateSnapshotReceived;
        public event Action<StatePayload> StateChangedReceived;

        public void SetConnected(bool connected)
        {
            Connected = connected;
            if (!connected) CurrentState = null;
            ConnectionChanged?.Invoke(connected);
        }

        public void PushSnapshot(StatePayload snapshot)
        {
            CurrentState = snapshot;
            StateSnapshotReceived?.Invoke(snapshot);
        }

        public void PushCharacterChange(string modelId)
        {
            var change = new StatePayload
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
            if (CurrentState != null) CurrentState.Character = change.Character;
            StateChangedReceived?.Invoke(change);
        }

        public Task<RosterSyncResponse> SendRosterSetAsync(
            RosterSetPayload payload,
            CancellationToken cancellationToken = default,
            TimeSpan? timeout = null)
        {
            SentPayloads.Add(payload);
            if (!Connected)
                return Task.FromResult(new RosterSyncResponse(UnityUnavailable: true, Result: null, ProtocolError: null, TimedOut: false));
            if (OnRosterSet != null)
                return Task.FromResult(OnRosterSet(payload));

            var okEntries = (payload.Entries ?? new List<RosterEntry>())
                .Select(e => new RosterEntryResult { ModelId = e.ModelId, Status = RosterResultStatus.Ok })
                .ToList();
            return Task.FromResult(new RosterSyncResponse(
                UnityUnavailable: false,
                Result: new RosterSetResultPayload { Entries = okEntries },
                ProtocolError: null,
                TimedOut: false));
        }

        public Task<CommandResultPayload> SendCommandAsync(
            string verb,
            CharacterCommandArgs args,
            string decisionId = null,
            string correlationId = null,
            CancellationToken cancellationToken = default,
            string commandId = null)
        {
            SentCommands.Add((verb, args));
            if (!Connected)
            {
                return Task.FromResult(new CommandResultPayload
                {
                    CommandId = commandId ?? Envelope.NewId(),
                    Status = ResultStatus.Failed,
                    Reason = ResultReasons.UnityUnavailable
                });
            }
            if (OnCommand != null)
                return Task.FromResult(OnCommand(verb, args));
            return Task.FromResult(new CommandResultPayload
            {
                CommandId = commandId ?? Envelope.NewId(),
                Status = ResultStatus.Completed
            });
        }
    }

    sealed class FakeCommandBridgeForU3 : IRuntimeCommandBridge
    {
        public bool IsConnected => true;
        public StatePayload State { get; set; }
        public event Action<bool> ConnectionChanged { add { } remove { } }
        public event Action<StatePayload> StateSnapshotReceived;
        public event Action<StatePayload> StateChangedReceived { add { } remove { } }
        public event Action<CommandResultPayload> CommandResultReceived { add { } remove { } }

        public void PushSnapshot(StatePayload snapshot)
        {
            State = snapshot;
            StateSnapshotReceived?.Invoke(snapshot);
        }

        public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs args, string decisionId = null,
            string correlationId = null, CancellationToken cancellationToken = default, string commandId = null) =>
            Task.FromResult(new CommandResultPayload { CommandId = commandId ?? Envelope.NewId(), Status = ResultStatus.Completed });

        public Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    static async Task Contract13RosterRoundTripAnd12PeerCompatibility()
    {
        // 1. Round-trip roster.set, roster.set.result and state.snapshot models[] under version 1.3+.
        Check(ContractVersion.Major == 1 && ContractVersion.Minor >= 3);
        Check(MessageCatalog.TryGet(MessageTypes.RosterSet, out var setEntry) &&
              setEntry.Kind == MessageKind.Request && setEntry.PayloadType == typeof(RosterSetPayload));
        Check(MessageCatalog.TryGet(MessageTypes.RosterSetResult, out var resEntry) &&
              resEntry.Kind == MessageKind.Response && resEntry.PayloadType == typeof(RosterSetResultPayload));

        var rosterReq = new RosterSetPayload
        {
            Entries = new List<RosterEntry>
            {
                new RosterEntry { ModelId = "my-vrm", DisplayName = "マイモデル", Path = @"C:\Serene\characters\my-vrm.vrm" }
            },
            Order = new List<string> { "mogana", "sendagaya-shino", "my-vrm" },
            StartupModelId = "my-vrm"
        };
        Envelope sentReq = Envelope.Create(MessageKind.Request, MessageTypes.RosterSet, MessageSource.System, 1, rosterReq);
        Envelope decodedReq = ContractJson.Decode(ContractJson.Encode(sentReq));
        RosterSetPayload readReq = decodedReq.ReadPayload<RosterSetPayload>();
        Check(readReq.Entries.Count == 1 && readReq.Entries[0].ModelId == "my-vrm" &&
              readReq.Entries[0].DisplayName == "マイモデル" && readReq.Order.Count == 3 &&
              readReq.StartupModelId == "my-vrm");

        // All 5 contract failure reasons round-trip cleanly.
        string[] allReasons =
        {
            RosterFailureReasons.FileNotFound,
            RosterFailureReasons.InvalidVrm,
            RosterFailureReasons.NotHumanoid,
            RosterFailureReasons.TooLarge,
            RosterFailureReasons.DuplicateId
        };
        var rosterRes = new RosterSetResultPayload
        {
            Entries = allReasons.Select((r, i) => new RosterEntryResult
            {
                ModelId = "m-" + i,
                Status = RosterResultStatus.Failed,
                Reason = r
            }).Append(new RosterEntryResult { ModelId = "my-vrm", Status = RosterResultStatus.Ok }).ToList()
        };
        Envelope sentRes = Envelope.CreateResponse(sentReq, MessageTypes.RosterSetResult, MessageSource.Unity, 1, rosterRes);
        RosterSetResultPayload readRes = ContractJson.Decode(ContractJson.Encode(sentRes)).ReadPayload<RosterSetResultPayload>();
        Check(readRes.Entries.Count == 6);
        for (int i = 0; i < allReasons.Length; i++)
        {
            Check(readRes.Entries[i].Status == RosterResultStatus.Failed &&
                  readRes.Entries[i].Reason == allReasons[i] &&
                  RosterFailureReasons.IsKnown(readRes.Entries[i].Reason));
        }
        Check(readRes.Entries[5].Status == RosterResultStatus.Ok && readRes.Entries[5].Reason == null);

        // StateMirror preserves models[] across state.changed and replaces on new state.snapshot.
        var mirror = new StateMirror();
        mirror.ApplySnapshot(1, new StatePayload
        {
            Character = new CharacterState { Action = CharacterActions.Idle, Expression = Expressions.Neutral, ControlledBy = ControlledBy.None, ModelId = "mogana", ObservedAt = 1 },
            Room = new RoomState { Id = "cozy", EditingFurniture = false, ObservedAt = 1 },
            Furniture = new List<FurnitureState>(),
            Models = new List<ModelState>
            {
                new ModelState { ModelId = "mogana", DisplayName = "もがな", Bundled = true, Loaded = true },
                new ModelState { ModelId = "my-vrm", DisplayName = "マイモデル", Bundled = false, Loaded = true }
            }
        });
        Check(mirror.Read().Models.Count == 2 && mirror.Read().Models[1].Bundled == false && mirror.Read().Models[1].Loaded);
        mirror.ApplyChange(2, new StatePayload
        {
            Character = new CharacterState { Action = CharacterActions.Idle, Expression = Expressions.Happy, ControlledBy = ControlledBy.None, ModelId = "my-vrm", ObservedAt = 2 }
        });
        Check(mirror.Read().Models.Count == 2 && mirror.Read().Character.ModelId == "my-vrm");

        // 2. Real Pipe B connection with a 1.2 Unity peer: connects, rejects unknown roster.set with error, and stays connected!
        string pipeName = "Serene.Test.U3.Peer12." + Guid.NewGuid().ToString("N");
        await using var server = new RuntimeLinkServer(pipeName);
        var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshotReceived = new TaskCompletionSource<StatePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stateChangedReceived = new TaskCompletionSource<StatePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.ConnectionChanged += isConn => { if (isConn) connected.TrySetResult(true); };
        server.StateSnapshotReceived += s => snapshotReceived.TrySetResult(s);
        server.StateChangedReceived += c => stateChangedReceived.TrySetResult(c);
        server.Start();

        using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await clientPipe.ConnectAsync(5000);
        using var clientConn = new MessageConnection(clientPipe, MessageSource.Unity);
        Task clientLoop = clientConn.RunAsync(async env =>
        {
            // Simulate a 1.2 Unity peer that does not recognize roster.set (answers unknown_type without closing).
            if (env.Type == MessageTypes.RosterSet)
            {
                await clientConn.SendErrorAsync(ErrorCodes.UnknownType, "Unknown type 'roster.set'.", env.Id);
            }
        });

        Envelope ack = await clientConn.RequestAsync(
            MessageTypes.Hello,
            new HelloPayload { Role = PeerRoles.Unity, ContractVersion = "1.2" },
            TimeSpan.FromSeconds(5));
        Check(ack.Type == MessageTypes.HelloAck);
        Check(ack.ReadPayload<HelloPayload>().ContractVersion == ContractVersion.Current);
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(server.IsConnected && server.PeerContractVersion == "1.2");

        // 1.2 snapshot without models[] is accepted cleanly.
        await clientConn.SendAsync(MessageKind.Event, MessageTypes.StateSnapshot, new StatePayload
        {
            Character = new CharacterState { Action = CharacterActions.Idle, Expression = Expressions.Neutral, ControlledBy = ControlledBy.None, ModelId = "mogana", ObservedAt = 1 },
            Room = new RoomState { Id = "cozy", EditingFurniture = false, ObservedAt = 1 },
            Furniture = new List<FurnitureState>()
        });
        StatePayload snap = await snapshotReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(snap.Models == null);

        // Sending roster.set to 1.2 peer returns ProtocolError(unknown_type) WITHOUT disconnecting.
        RosterSyncResponse syncResp = await server.SendRosterSetAsync(rosterReq, timeout: TimeSpan.FromSeconds(5));
        Check(!syncResp.UnityUnavailable && !syncResp.TimedOut);
        Check(syncResp.ProtocolError != null && syncResp.ProtocolError.Code == ErrorCodes.UnknownType);
        Check(server.IsConnected, "1.2 peer must remain connected after unknown_type error");

        // Subsequent messages still flow on the same connection.
        await clientConn.SendAsync(MessageKind.Event, MessageTypes.StateChanged, new StatePayload
        {
            Character = new CharacterState { Action = CharacterActions.Idle, Expression = Expressions.Happy, ControlledBy = ControlledBy.None, ModelId = "mogana", ObservedAt = 2 }
        });
        StatePayload ch = await stateChangedReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(ch.Character.Expression == Expressions.Happy);

        clientConn.Dispose();
        try { await clientLoop.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
    }

    static void ModelIdGenerationRules()
    {
        var bundled = new[] { "mogana", "sendagaya-shino" };

        // ASCII displayName with spaces, underscores, symbols, uppercase.
        string id1 = CharacterModelIdGenerator.Generate("My Avatar_01!", "ignored.vrm", bundled);
        Check(id1 == "my-avatar-01" && CharacterModelId.IsValid(id1), "Got: " + id1);

        // Full-width ASCII normalizes to lowercase ASCII.
        string id2 = CharacterModelIdGenerator.Generate("ＡＢＣ　１２３", "x.vrm", bundled);
        Check(id2 == "abc-123" && CharacterModelId.IsValid(id2), "Got: " + id2);

        // Pure Japanese displayName falls back to ASCII filename.
        string id3 = CharacterModelIdGenerator.Generate("さくら", @"C:\models\Sakura_v2.vrm", bundled);
        Check(id3 == "sakura-v2" && CharacterModelId.IsValid(id3), "Got: " + id3);

        // Both Japanese displayName and Japanese filename fall back to "model", then "model-2", "model-3".
        string id4 = CharacterModelIdGenerator.Generate("さくら", @"C:\models\さくら.vrm", bundled);
        Check(id4 == "model" && CharacterModelId.IsValid(id4), "Got: " + id4);

        var withModels = new List<string>(bundled) { "model", "model-2" };
        string id5 = CharacterModelIdGenerator.Generate("あおい", "あおい.vrm", withModels);
        Check(id5 == "model-3" && CharacterModelId.IsValid(id5), "Got: " + id5);

        // Collision with bundled ID appends -2.
        string id6 = CharacterModelIdGenerator.Generate("mogana", "mogana.vrm", bundled);
        Check(id6 == "mogana-2" && CharacterModelId.IsValid(id6), "Got: " + id6);

        // Disallowed characters (path traversal, hyphens, punctuation) still produce a valid ID.
        string id7 = CharacterModelIdGenerator.Generate("---///...???---", "../escape.vrm", bundled);
        Check(CharacterModelId.IsValid(id7) && !id7.Contains('/') && !id7.Contains('.'), "Got: " + id7);
    }

    static Task ConcurrentSettingsSavesKeepAllSections() => TemporaryAsync(async dir =>
    {
        var store = new SettingsStore(dir);
        store.SaveImagePath("C:/wallpaper/base.png");
        var tasks = new List<Task>();
        for (int i = 0; i < 40; i++)
        {
            int n = i;
            tasks.Add(Task.Run(() => store.SaveModelPersonas(new Dictionary<string, string> { ["mogana"] = "mogana", ["m" + (n % 3)] = "mogana" })));
            tasks.Add(Task.Run(() => store.LoadModelPersonas()));
            tasks.Add(Task.Run(() => store.LoadImagePath()));
        }
        await Task.WhenAll(tasks);
        Check(store.LoadImagePath() == "C:/wallpaper/base.png", "Concurrent saves must not drop other sections");
        Check(store.LoadModelPersonas().ContainsKey("mogana"), "modelPersonas must survive concurrent saves");
    });

    static Task FailedAddLeavesNoCopyOrEntry() => TemporaryAsync(async dir =>
    {
        var settingsStore = new SettingsStore(dir);
        var personaStore = new PersonaStore(dir);
        var transport = new FakeRosterTransport { Connected = true };
        using var manager = new CharacterRosterManager(dir, settingsStore, personaStore, transport);

        string sourceDir = Path.Combine(dir, "source");
        Directory.CreateDirectory(sourceDir);

        // 1. File too large -> rejected before copy (using small maxBytes override to avoid allocating >200MB in test).
        string largeFile = Path.Combine(sourceDir, "huge.vrm");
        File.WriteAllBytes(largeFile, FakeGlbHeader(1024));
        ModelOperationResult tooLarge = await manager.AddModelAsync(largeFile, "大きいモデル", maxBytes: 512);
        Check(!tooLarge.Succeeded && tooLarge.FailureReason == RosterFailureReasons.TooLarge);
        Check(!Directory.Exists(manager.CharactersDirectory) || Directory.GetFiles(manager.CharactersDirectory).Length == 0);
        Check(settingsStore.LoadCharacterSettings().Added.Count == 0);

        // 2. Non-glTF file (invalid header magic) -> rejected before copy.
        string notGltf = Path.Combine(sourceDir, "fake.vrm");
        File.WriteAllText(notGltf, "NOT_A_VRM_FILE_AT_ALL", Encoding.UTF8);
        ModelOperationResult invalidHeader = await manager.AddModelAsync(notGltf, "偽VRM");
        Check(!invalidHeader.Succeeded && invalidHeader.FailureReason == RosterFailureReasons.InvalidVrm);
        Check(!Directory.Exists(manager.CharactersDirectory) || Directory.GetFiles(manager.CharactersDirectory).Length == 0);
        Check(settingsStore.LoadCharacterSettings().Added.Count == 0);

        // 3. Valid glTF header, but Unity returns failed (not_humanoid) -> copied file deleted and not added to settings.
        string validGlb = Path.Combine(sourceDir, "nonhuman.vrm");
        File.WriteAllBytes(validGlb, FakeGlbHeader(64));
        transport.OnRosterSet = req => new RosterSyncResponse(
            UnityUnavailable: false,
            Result: new RosterSetResultPayload
            {
                Entries = req.Entries.Select(e => new RosterEntryResult
                {
                    ModelId = e.ModelId,
                    Status = RosterResultStatus.Failed,
                    Reason = RosterFailureReasons.NotHumanoid
                }).ToList()
            },
            ProtocolError: null,
            TimedOut: false);

        ModelOperationResult unityFailed = await manager.AddModelAsync(validGlb, "非人型");
        Check(!unityFailed.Succeeded && unityFailed.FailureReason == RosterFailureReasons.NotHumanoid);
        Check(Directory.GetFiles(manager.CharactersDirectory).Length == 0, "Copied VRM must be deleted when Unity rejects it");
        Check(settingsStore.LoadCharacterSettings().Added.Count == 0, "Rejected VRM must not enter settings.json");
        Check(File.Exists(validGlb), "Original source file must remain untouched");
    });

    static Task RemoveModelCleansSettingsAndCopy() => TemporaryAsync(async dir =>
    {
        var settingsStore = new SettingsStore(dir);
        string settingsPath = Path.Combine(dir, "settings.json");
        File.WriteAllText(settingsPath, """
            {
              "ImagePath": "C:/wall/bg.png",
              "personaId": "mogana",
              "modelPersonas": {
                "sendagaya-shino": "shino"
              },
              "keepUnknown": 123
            }
            """, new UTF8Encoding(false));

        var personaStore = new PersonaStore(dir);
        var transport = new FakeRosterTransport { Connected = true };
        using var manager = new CharacterRosterManager(dir, settingsStore, personaStore, transport);

        string sourceDir = Path.Combine(dir, "source");
        Directory.CreateDirectory(sourceDir);
        string originalVrm = Path.Combine(sourceDir, "alice.vrm");
        File.WriteAllBytes(originalVrm, FakeGlbHeader(128));

        // Add model, assign persona and set as startupModelId.
        ModelOperationResult added = await manager.AddModelAsync(originalVrm, "アリス");
        Check(added.Succeeded && added.ModelId == "alice", $"Expected 'alice', got '{added.ModelId}'");
        string copiedPath = Path.Combine(manager.CharactersDirectory, "alice.vrm");
        Check(File.Exists(copiedPath));

        Check(manager.SetModelPersona("alice", "shino").Succeeded);
        Check((await manager.SetStartupModelAsync("alice")).Succeeded);

        CharacterRosterSettings beforeRemove = settingsStore.LoadCharacterSettings();
        Check(beforeRemove.Added.Count == 1 && beforeRemove.Added[0].ModelId == "alice");
        Check(beforeRemove.Order.Contains("alice"));
        Check(beforeRemove.StartupModelId == "alice");
        Check(settingsStore.LoadModelPersonas().TryGetValue("alice", out string mapped) && mapped == "shino");

        // Bundled model cannot be removed.
        ModelOperationResult removeBundled = await manager.RemoveModelAsync("mogana");
        Check(!removeBundled.Succeeded && removeBundled.ErrorKind == ModelOperationErrorKind.CannotRemoveBundled);

        // Remove added model -> clears added, modelPersonas, order, startupModelId and deletes copy (keeps original & other keys).
        ModelOperationResult removed = await manager.RemoveModelAsync("alice");
        Check(removed.Succeeded);
        Check(!File.Exists(copiedPath), "Imported copy in characters/ must be deleted");
        Check(File.Exists(originalVrm), "Original source file must NOT be deleted");

        CharacterRosterSettings afterRemove = settingsStore.LoadCharacterSettings();
        Check(afterRemove.Added.Count == 0);
        Check(!afterRemove.Order.Contains("alice"));
        Check(afterRemove.StartupModelId == null);

        IReadOnlyDictionary<string, string> personasAfter = settingsStore.LoadModelPersonas();
        Check(!personasAfter.ContainsKey("alice"), "Removed model must be removed from modelPersonas");
        Check(personasAfter.TryGetValue("sendagaya-shino", out string shinoPersona) && shinoPersona == "shino");

        // Unrelated settings keys are preserved.
        Check(settingsStore.LoadImagePath() == "C:/wall/bg.png");
        JObject raw = JObject.Parse(File.ReadAllText(settingsPath, Encoding.UTF8));
        Check((int)raw["keepUnknown"]! == 123);

        // Last roster.set sent to Unity had empty entries and null startupModelId.
        RosterSetPayload lastSent = transport.SentPayloads[^1];
        Check(lastSent.Entries.Count == 0 && !lastSent.Order.Contains("alice") && lastSent.StartupModelId == null);
    });

    static void StartupModelSelectionAndOrdering()
    {
        string[] available = { "mogana", "sendagaya-shino", "custom-a" };

        // 1. startupModelId beats S2 savedModelId.
        Check(CharacterStartupModelSelector.Resolve(available, "custom-a", "sendagaya-shino") == "custom-a");
        Check(CharacterStartupModelSelector.Resolve(available, "sendagaya-shino", "custom-a") == "sendagaya-shino");

        // 2. Without startupModelId, uses S2 savedModelId.
        Check(CharacterStartupModelSelector.Resolve(available, null, "sendagaya-shino") == "sendagaya-shino");
        Check(CharacterStartupModelSelector.Resolve(available, "   ", "custom-a") == "custom-a");

        // 3. Without startupModelId and without valid savedModelId -> falls back to mogana.
        Check(CharacterStartupModelSelector.Resolve(available, null, null) == "mogana");
        Check(CharacterStartupModelSelector.Resolve(available, null, "deleted-model") == "mogana");

        // 4. When startupModelId failed to load / is unavailable -> falls back to mogana (NOT S2 savedModelId).
        Check(CharacterStartupModelSelector.Resolve(available, "failed-vrm", "sendagaya-shino") == "mogana");

        // 5. When mogana is not in the roster -> falls back to first available model.
        Check(CharacterStartupModelSelector.Resolve(new[] { "sendagaya-shino", "custom-a" }, "missing", null) == "sendagaya-shino");
        Check(CharacterStartupModelSelector.Resolve(Array.Empty<string>(), "mogana", "mogana") == null);

        // 6. BuildOrderedIds preserves requested order, skips unknown/duplicate IDs, and appends new bundled/added IDs.
        List<string> ordered = CharacterStartupModelSelector.BuildOrderedIds(
            bundledIds: new[] { "mogana", "sendagaya-shino" },
            addedIds: new[] { "custom-a", "custom-b" },
            requestedOrder: new[] { "sendagaya-shino", "unknown-x", "custom-a", "mogana", "custom-a" });
        Check(ordered.SequenceEqual(new[] { "sendagaya-shino", "custom-a", "mogana", "custom-b" }),
            "Unexpected order: " + string.Join(",", ordered));
    }

    static Task OfflineSyncActivePersonaResendAndStatusDisplay() => TemporaryAsync(async dir =>
    {
        var settingsStore = new SettingsStore(dir);
        var personaStore = new PersonaStore(dir);
        var transport = new FakeRosterTransport { Connected = false };
        var cmdBridge = new FakeCommandBridgeForU3();

        using var coordinator = new AgentCoordinator(
            cmdBridge,
            new PermissionManager(),
            personaStore,
            defaultPersonaId: "mogana",
            personaResolver: settingsStore.LoadPersonaResolver());

        using var manager = new CharacterRosterManager(
            dir,
            settingsStore,
            personaStore,
            transport,
            onPersonaResolverUpdated: (resolver, modelId) => coordinator.UpdatePersonaResolver(resolver, modelId));
        manager.Start();

        // 1. Add VRM while Unity is disconnected -> succeeds offline and shows "3D 表示が止まっています" note.
        string src = Path.Combine(dir, "sakura.vrm");
        File.WriteAllBytes(src, FakeGlbHeader(64));
        ModelOperationResult offlineAdd = await manager.AddModelAsync(src, "さくら");
        Check(offlineAdd.Succeeded && offlineAdd.ModelId == "sakura");
        Check(transport.SentPayloads.Count == 0);

        ModelsPersonasViewState offlineView = manager.GetViewState(SettingsStrings.Default);
        ModelRosterRowView sakuraRow = offlineView.Models.Single(m => m.ModelId == "sakura");
        Check(!sakuraRow.Bundled && sakuraRow.ShowUnityStoppedNote);
        ModelRosterRowView moganaRow = offlineView.Models.Single(m => m.ModelId == "mogana");
        Check(moganaRow.Bundled && !moganaRow.ShowUnityStoppedNote);

        // S-5 formatter resolves added model displayName.
        string resolvedName = manager.ResolveModelDisplayName("sakura", SettingsStrings.Default);
        Check(resolvedName == "さくら");
        StatusRowPresentation s5 = SettingsStatusFormatter.FormatPersonaAndModel("もがな", "sakura", SettingsStrings.Default, resolvedName);
        Check(s5.Text == "もがな / さくら");

        // 2. Unity connects and sends state.snapshot -> roster.set sent ONCE (second snapshot does NOT trigger a loop).
        transport.SetConnected(true);
        var initialSnapshot = new StatePayload
        {
            Character = new CharacterState { Action = CharacterActions.Idle, Expression = Expressions.Neutral, ControlledBy = ControlledBy.None, ModelId = "sakura", ObservedAt = 1 },
            Room = new RoomState { Id = "cozy", EditingFurniture = false, ObservedAt = 1 },
            Furniture = new List<FurnitureState>(),
            Models = new List<ModelState>
            {
                new ModelState { ModelId = "mogana", DisplayName = "もがな", Bundled = true, Loaded = true },
                new ModelState { ModelId = "sendagaya-shino", DisplayName = "千駄ヶ谷 篠", Bundled = true, Loaded = true }
            }
        };
        transport.PushSnapshot(initialSnapshot);
        await WaitUntil(() => transport.SentPayloads.Count == 1, "initial roster.set after snapshot");
        Check(transport.SentPayloads[0].Entries.Count == 1 && transport.SentPayloads[0].Entries[0].ModelId == "sakura");

        // Second snapshot (e.g. sent by Unity after applying roster.set) must NOT send another roster.set.
        transport.PushSnapshot(initialSnapshot);
        await Task.Delay(150);
        Check(transport.SentPayloads.Count == 1, "Second snapshot on same connection must not trigger roster.set loop");

        // 3. Changing persona of the currently active model resends session.start once (S2 behavior).
        var sessionStarts = new ConcurrentQueue<SessionStartPayload>();
        var (sys, agent) = InMemoryChannel.CreatePair();
        Task serveTask = coordinator.ServeChannelAsync(sys);
        Task agentTask = Task.Run(async () =>
        {
            Task read = agent.RunAsync(async env =>
            {
                if (env.Type == MessageTypes.SessionStart)
                {
                    SessionStartPayload p = env.ReadPayload<SessionStartPayload>();
                    sessionStarts.Enqueue(p);
                    await agent.RespondAsync(env, MessageTypes.SessionStartAck, new SessionStartAckPayload { PersonaId = p.PersonaId });
                }
            });
            await agent.RequestAsync(MessageTypes.Hello,
                new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current },
                TimeSpan.FromSeconds(5));
            await read;
        });

        await WaitUntil(() => coordinator.IsReady, "coordinator ready");
        cmdBridge.PushSnapshot(initialSnapshot);
        await Task.Delay(100);
        Check(sessionStarts.Count == 1 && coordinator.CurrentPersonaId == "mogana");

        // Change persona for inactive model ("mogana") -> must NOT resend session.start while "sakura" is displayed.
        Check(manager.SetModelPersona("mogana", "shino").Succeeded);
        await Task.Delay(120);
        Check(sessionStarts.Count == 1, "Changing inactive model persona must not resend session.start");

        // Change persona for currently displayed model ("sakura") -> resends session.start once!
        Check(manager.SetModelPersona("sakura", "shino").Succeeded);
        await WaitUntil(() => coordinator.CurrentPersonaId == "shino" && sessionStarts.Count == 2, "session.start resend for active model");
        Check(sessionStarts.ToArray()[1].PersonaId == "shino");

        await sys.DisposeAsync();
        await Task.WhenAll(serveTask, agentTask).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static void ModelSetContractAndSwitchPolicy()
    {
        // 1. Contract 1.3 model.set verb & args.modelId round-trip.
        Check(CommandVerbs.ModelSet == "model.set" && CommandVerbs.IsKnown(CommandVerbs.ModelSet));
        var cmdPayload = new CharacterCommandPayload
        {
            CommandId = "cmd-model-1",
            Verb = CommandVerbs.ModelSet,
            Args = new CharacterCommandArgs { ModelId = "custom-a" }
        };
        Envelope env = Envelope.Create(MessageKind.Command, MessageTypes.CharacterCommand, MessageSource.System, 1, cmdPayload);
        byte[] encoded = ContractJson.Encode(env);
        string json = Encoding.UTF8.GetString(encoded);
        Check(json.Contains("\"verb\":\"model.set\"", StringComparison.Ordinal), json);
        Check(json.Contains("\"modelId\":\"custom-a\"", StringComparison.Ordinal), json);

        CharacterCommandPayload decoded = ContractJson.Decode(encoded).ReadPayload<CharacterCommandPayload>();
        Check(decoded.CommandId == "cmd-model-1" && decoded.Verb == CommandVerbs.ModelSet && decoded.Args.ModelId == "custom-a");

        // 2. Unity-independent switch decision rules (CharacterModelSwitchPolicy.EvaluateModelSet).
        string[] loaded = { "mogana", "sendagaya-shino", "custom-a" };

        // Valid switch while standing idle.
        Check(CharacterModelSwitchPolicy.EvaluateModelSet("custom-a", "mogana", loaded, isSwitchInProgress: false, isStandingIdle: true)
            == ModelSetDecision.Switch);

        // Not in loaded roster / null / blank -> NotPossible.
        Check(CharacterModelSwitchPolicy.EvaluateModelSet("missing-vrm", "mogana", loaded, isSwitchInProgress: false, isStandingIdle: true)
            == ModelSetDecision.NotPossible);
        Check(CharacterModelSwitchPolicy.EvaluateModelSet(null, "mogana", loaded, isSwitchInProgress: false, isStandingIdle: true)
            == ModelSetDecision.NotPossible);
        Check(CharacterModelSwitchPolicy.EvaluateModelSet("   ", "mogana", loaded, isSwitchInProgress: false, isStandingIdle: true)
            == ModelSetDecision.NotPossible);

        // Already displayed -> AlreadyCurrent (even if not standing idle, per §5.8 "同じなら何もせず completed").
        Check(CharacterModelSwitchPolicy.EvaluateModelSet("mogana", "mogana", loaded, isSwitchInProgress: false, isStandingIdle: true)
            == ModelSetDecision.AlreadyCurrent);
        Check(CharacterModelSwitchPolicy.EvaluateModelSet("mogana", "mogana", loaded, isSwitchInProgress: false, isStandingIdle: false)
            == ModelSetDecision.AlreadyCurrent);

        // Switch/roster load in progress -> NotPossible (even for same model).
        Check(CharacterModelSwitchPolicy.EvaluateModelSet("custom-a", "mogana", loaded, isSwitchInProgress: true, isStandingIdle: true)
            == ModelSetDecision.NotPossible);
        Check(CharacterModelSwitchPolicy.EvaluateModelSet("mogana", "mogana", loaded, isSwitchInProgress: true, isStandingIdle: true)
            == ModelSetDecision.NotPossible);

        // Switching to a different model while not standing idle (same rule as key M) -> NotPossible.
        Check(CharacterModelSwitchPolicy.EvaluateModelSet("custom-a", "mogana", loaded, isSwitchInProgress: false, isStandingIdle: false)
            == ModelSetDecision.NotPossible);
    }

    static Task SelectModelPersistenceAndInitialActiveSnapshot() => TemporaryAsync(async dir =>
    {
        var settingsStore = new SettingsStore(dir);
        var personaStore = new PersonaStore(dir);
        var transport = new FakeRosterTransport { Connected = true };
        using var manager = new CharacterRosterManager(dir, settingsStore, personaStore, transport);
        manager.Start();

        transport.PushSnapshot(new StatePayload
        {
            Character = new CharacterState { Action = CharacterActions.Idle, Expression = Expressions.Neutral, ControlledBy = ControlledBy.None, ModelId = "mogana", ObservedAt = 1 },
            Room = new RoomState { Id = "cozy", EditingFurniture = false, ObservedAt = 1 },
            Furniture = new List<FurnitureState>(),
            Models = new List<ModelState>
            {
                new ModelState { ModelId = "mogana", DisplayName = "もがな", Bundled = true, Loaded = true },
                new ModelState { ModelId = "sendagaya-shino", DisplayName = "千駄ヶ谷 篠", Bundled = true, Loaded = true }
            }
        });

        // 1. Unity returns failed (not_possible) -> startupModelId MUST NOT be saved.
        transport.OnCommand = (verb, args) => new CommandResultPayload
        {
            CommandId = "c-fail",
            Status = ResultStatus.Failed,
            Reason = ResultReasons.NotPossible
        };
        ModelOperationResult failed = await manager.SelectModelAsync("sendagaya-shino");
        Check(!failed.Succeeded && failed.ErrorKind == ModelOperationErrorKind.ModelSwitchFailed && failed.FailureReason == ResultReasons.NotPossible);
        Check(transport.SentCommands.Count == 1 && transport.SentCommands[0].Verb == CommandVerbs.ModelSet && transport.SentCommands[0].Args.ModelId == "sendagaya-shino");
        Check(settingsStore.LoadCharacterSettings().StartupModelId == null, "Failed model.set must NOT save startupModelId");

        // 2. Unity returns completed -> startupModelId IS saved.
        transport.OnCommand = (verb, args) => new CommandResultPayload
        {
            CommandId = "c-ok",
            Status = ResultStatus.Completed
        };
        ModelOperationResult succeeded = await manager.SelectModelAsync("sendagaya-shino");
        Check(succeeded.Succeeded && !succeeded.SavedStartupOnlyOffline);
        Check(settingsStore.LoadCharacterSettings().StartupModelId == "sendagaya-shino", "Completed model.set must save startupModelId");

        // Key M (state.changed updating character.modelId) moves active & radio selection.
        transport.PushCharacterChange("mogana");
        ModelsPersonasViewState afterKeyM = manager.GetViewState(SettingsStrings.Default);
        Check(afterKeyM.Models.Single(m => m.ModelId == "mogana").IsActive);
        Check(afterKeyM.Models.Single(m => m.ModelId == "mogana").IsRadioSelected);
        Check(!afterKeyM.Models.Single(m => m.ModelId == "sendagaya-shino").IsRadioSelected);

        // 3. Offline radio selection saves startupModelId only and reports SavedStartupOnlyOffline.
        transport.SetConnected(false);
        ModelOperationResult offlineSelect = await manager.SelectModelAsync("mogana");
        Check(offlineSelect.Succeeded && offlineSelect.SavedStartupOnlyOffline);
        Check(settingsStore.LoadCharacterSettings().StartupModelId == "mogana");
        ModelsPersonasViewState offlineState = manager.GetViewState(SettingsStrings.Default);
        Check(!offlineState.Models.Any(m => m.IsActive));
        Check(offlineState.Models.Single(m => m.ModelId == "mogana").IsRadioSelected);

        // 4. Real Pipe B connection: very first state.snapshot right after hello immediately marks initial model IsActive == true.
        string pipeName = "Serene.Test.U3.InitActive." + Guid.NewGuid().ToString("N");
        await using var server = new RuntimeLinkServer(pipeName);
        using var realManager = new CharacterRosterManager(dir, settingsStore, personaStore, new RuntimeLinkRosterTransport(server));
        var activeSeen = new TaskCompletionSource<ModelsPersonasViewState>(TaskCreationOptions.RunContinuationsAsynchronously);
        realManager.RosterChanged += () =>
        {
            ModelsPersonasViewState vs = realManager.GetViewState(SettingsStrings.Default);
            if (vs.UnityConnected && vs.Models.Any(m => m.ModelId == "mogana" && m.IsActive && m.IsRadioSelected))
                activeSeen.TrySetResult(vs);
        };
        realManager.Start();
        server.Start();

        using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await clientPipe.ConnectAsync(5000);
        using var clientConn = new MessageConnection(clientPipe, MessageSource.Unity);
        Task clientLoop = clientConn.RunAsync(async env =>
        {
            if (env.Type == MessageTypes.RosterSet)
            {
                await clientConn.RespondAsync(env, MessageTypes.RosterSetResult,
                    new RosterSetResultPayload { Entries = new List<RosterEntryResult>() });
            }
        });

        Envelope ack = await clientConn.RequestAsync(
            MessageTypes.Hello,
            new HelloPayload { Role = PeerRoles.Unity, ContractVersion = ContractVersion.Current },
            TimeSpan.FromSeconds(5));
        Check(ack.Type == MessageTypes.HelloAck);

        // Send initial state.snapshot immediately after hello.ack with zero delay.
        await clientConn.SendAsync(MessageKind.Event, MessageTypes.StateSnapshot, new StatePayload
        {
            Character = new CharacterState { Action = CharacterActions.Idle, Expression = Expressions.Neutral, ControlledBy = ControlledBy.None, ModelId = "mogana", ObservedAt = 1 },
            Room = new RoomState { Id = "cozy", EditingFurniture = false, ObservedAt = 1 },
            Furniture = new List<FurnitureState>(),
            Models = new List<ModelState>
            {
                new ModelState { ModelId = "mogana", DisplayName = "もがな", Bundled = true, Loaded = true },
                new ModelState { ModelId = "sendagaya-shino", DisplayName = "千駄ヶ谷 篠", Bundled = true, Loaded = true }
            }
        });

        ModelsPersonasViewState initialView = await activeSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(initialView.Models.Single(m => m.ModelId == "mogana").IsActive);
        Check(initialView.Models.Single(m => m.ModelId == "mogana").IsRadioSelected);
        Check(!initialView.Models.Single(m => m.ModelId == "sendagaya-shino").IsActive);

        clientConn.Dispose();
        try { await clientLoop.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
    });
}
