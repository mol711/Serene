using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Characters;
using Serene.Desktop;
using Serene.Shared.Contract;

// Ticket I1 (serene-idle-behavior §4, §6, §7; message-contract §5.3, §5.12, version 1.9):
// - Contract 1.9: ambient.pause verb & args.seconds range/type validation, character.activity round-trip & StateMirror.
// - AmbientActivityPicker: §4.1 availability, env settings, day/night weights, no repeat, read hook, doze PC idle >= 180s,
//   10-minute ban for failed furniture, pause/unpause, duration bounds.
// - Desktop & Agent Core: AgentCoordinator sends ambient.pause (300s) on user message; LlmDialogueResponder adds Japanese activity line.
static class AmbientBehaviorTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("i1 contract 1.9 ambient.pause and character.activity round trip, validation and 1.8 compatibility", Sync(Contract19AndValidation)),
        ("i1 ambient picker availability checks all §4.1 conditions and env settings", Sync(PickerAvailabilityAndEnv)),
        ("i1 ambient picker day and night weights, no repeat, read hook and doze 180s gate", Sync(PickerWeightsAndGates)),
        ("i1 ambient picker 10-minute furniture ban, pause timer and duration bounds", Sync(PickerBanPauseAndDuration)),
        ("i1 agent prompt formats character.activity line and omits when null or unknown", Sync(PromptActivityLine)),
        ("i1 system core sends ambient.pause (300s) when sending user message while connected", CoordinatorSendsAmbientPause),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(20);
        }
    }

    static void Contract19AndValidation()
    {
        Check(ContractVersion.Major == 1 && ContractVersion.Minor == 10 && ContractVersion.Current == "1.10");
        Check(ContractVersion.Check("1.8") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.8"));
        Check(CommandVerbs.IsKnown(CommandVerbs.AmbientPause) && CommandVerbs.AmbientPause == "ambient.pause");
        Check(AmbientActivities.IsKnown(AmbientActivities.Read) &&
              AmbientActivities.IsKnown(AmbientActivities.Doze) &&
              AmbientActivities.IsKnown(AmbientActivities.SitBed) &&
              AmbientActivities.IsKnown(AmbientActivities.SitChair));
        Check(!AmbientActivities.IsKnown(null) && !AmbientActivities.IsKnown("") && !AmbientActivities.IsKnown("sleep"));

        // ambient.pause round-trip
        var pauseCmd = new CharacterCommandPayload
        {
            CommandId = "cmd-pause-1",
            Verb = CommandVerbs.AmbientPause,
            Args = new CharacterCommandArgs { Seconds = AmbientPauseRules.DefaultPauseSeconds }
        };
        Envelope pauseEnv = Envelope.Create(MessageKind.Command, MessageTypes.CharacterCommand, MessageSource.System, 1, pauseCmd);
        byte[] encoded = ContractJson.Encode(pauseEnv);
        string json = Encoding.UTF8.GetString(encoded);
        Check(json.Contains("\"verb\":\"ambient.pause\"") && json.Contains("\"seconds\":300"), json);
        Envelope decodedEnv = ContractJson.Decode(encoded);
        CharacterCommandPayload decodedCmd = decodedEnv.ReadPayload<CharacterCommandPayload>();
        Check(decodedCmd.Verb == CommandVerbs.AmbientPause && decodedCmd.Args.Seconds == 300);
        Check(AmbientPauseRules.TryValidate(decodedEnv.Payload, decodedCmd.Args.Seconds, out int validSec) && validSec == 300);

        // Range & strict integer checks
        Check(AmbientPauseRules.TryValidate(JObject.Parse("{\"args\":{\"seconds\":0}}"), 0, out validSec) && validSec == 0);
        Check(AmbientPauseRules.TryValidate(JObject.Parse("{\"args\":{\"seconds\":3600}}"), 3600, out validSec) && validSec == 3600);
        Check(!AmbientPauseRules.TryValidate(JObject.Parse("{\"args\":{\"seconds\":-1}}"), -1, out _), "negative rejected");
        Check(!AmbientPauseRules.TryValidate(JObject.Parse("{\"args\":{\"seconds\":3601}}"), 3601, out _), "above 3600 rejected");
        Check(!AmbientPauseRules.TryValidate(JObject.Parse("{\"args\":{}}"), null, out _), "missing rejected");
        Check(!AmbientPauseRules.TryValidate(JObject.Parse("{\"args\":{\"seconds\":\"300\"}}"), 300, out _), "string rejected");
        Check(!AmbientPauseRules.TryValidate(JObject.Parse("{\"args\":{\"seconds\":300.0}}"), 300, out _), "float rejected");
        Check(!AmbientPauseRules.TryValidate(JObject.Parse("{}"), 300, out _), "missing args rejected");

        // character.activity round-trip, omission when null, and StateMirror propagation
        var activeState = new StatePayload
        {
            Character = new CharacterState
            {
                Action = CharacterActions.Sitting,
                Expression = Expressions.Neutral,
                SeatFurnitureId = "bed-01",
                ControlledBy = ControlledBy.None,
                Activity = AmbientActivities.Doze,
                ModelId = "mogana",
                ObservedAt = 10
            },
            Room = new RoomState { Id = "cozy", DisplayMode = DisplayModes.Room, ObservedAt = 10 }
        };
        string activeJson = Encoding.UTF8.GetString(ContractJson.Encode(
            Envelope.Create(MessageKind.Event, MessageTypes.StateSnapshot, MessageSource.Unity, 1, activeState)));
        Check(activeJson.Contains("\"activity\":\"doze\""), activeJson);

        var mirror = new StateMirror();
        mirror.ApplySnapshot(1, activeState);
        Check(mirror.Read().Character.Activity == AmbientActivities.Doze);

        var clearedChange = new StatePayload
        {
            Character = new CharacterState
            {
                Action = CharacterActions.Sitting,
                Expression = Expressions.Neutral,
                SeatFurnitureId = "bed-01",
                ControlledBy = ControlledBy.None,
                Activity = null,
                ModelId = "mogana",
                ObservedAt = 20
            }
        };
        string clearedJson = Encoding.UTF8.GetString(ContractJson.Encode(
            Envelope.Create(MessageKind.Event, MessageTypes.StateChanged, MessageSource.Unity, 2, clearedChange)));
        Check(!clearedJson.Contains("\"activity\""), "null activity must be omitted: " + clearedJson);
        Check(mirror.ApplyChange(2, clearedChange));
        Check(mirror.Read().Character.Activity == null);

        // 1.8 peer without activity field reads cleanly as null
        string v18 = """
            {"contractVersion":"1.8","id":"v18","kind":"event","type":"state.changed","source":"unity","seq":3,"sentAt":100,
             "payload":{"character":{"action":"idle","expression":"neutral","controlledBy":"none","modelId":"mogana","observedAt":100}}}
            """;
        StatePayload v18State = ContractJson.Decode(Encoding.UTF8.GetBytes(v18)).ReadPayload<StatePayload>();
        Check(v18State.Character.Activity == null);
    }

    static void PickerAvailabilityAndEnv()
    {
        Check(AmbientActivityPicker.IsEnabledFromEnv(null));
        Check(AmbientActivityPicker.IsEnabledFromEnv(""));
        Check(AmbientActivityPicker.IsEnabledFromEnv("1"));
        Check(AmbientActivityPicker.IsEnabledFromEnv("true"));
        Check(!AmbientActivityPicker.IsEnabledFromEnv("0"));
        Check(!AmbientActivityPicker.IsEnabledFromEnv(" 0 "));
        Check(!AmbientActivityPicker.IsEnabledFromEnv("false"));

        Check(AmbientActivityPicker.StartSecondsFromEnv(null) == 90.0);
        Check(AmbientActivityPicker.StartSecondsFromEnv("15") == 15.0);
        Check(AmbientActivityPicker.StartSecondsFromEnv("0") == 0.0);
        Check(AmbientActivityPicker.StartSecondsFromEnv("-5") == 90.0);
        Check(AmbientActivityPicker.StartSecondsFromEnv("abc") == 90.0);

        double now = 100.0;
        var picker = new AmbientActivityPicker(monotonicClock: () => now);

        AmbientAvailability BaseFree(
            bool enabled = true,
            string display = DisplayModes.Room,
            string controlledBy = ControlledBy.None,
            string action = CharacterActions.Idle,
            bool transitioning = false,
            bool dragging = false,
            bool editMode = false,
            bool loading = false) =>
            new(enabled, display, controlledBy, action, transitioning, dragging, editMode, loading);

        Check(picker.IsFree(BaseFree()), "room idle none");
        Check(picker.IsFree(BaseFree(display: DisplayModes.Wallpaper)), "wallpaper allowed");
        Check(picker.IsFree(BaseFree(action: CharacterActions.Sitting)), "settled sitting allowed");

        Check(!picker.IsFree(BaseFree(enabled: false)), "disabled");
        Check(!picker.IsFree(BaseFree(display: DisplayModes.Mascot)), "mascot forbidden");
        Check(!picker.IsFree(BaseFree(controlledBy: ControlledBy.Agent)), "agent active");
        Check(!picker.IsFree(BaseFree(controlledBy: ControlledBy.User)), "user active");
        Check(!picker.IsFree(BaseFree(action: CharacterActions.Walking)), "walking");
        Check(!picker.IsFree(BaseFree(action: CharacterActions.Working)), "working");
        Check(!picker.IsFree(BaseFree(action: CharacterActions.Gesturing)), "gesturing");
        Check(!picker.IsFree(BaseFree(transitioning: true)), "standing up or settling");
        Check(!picker.IsFree(BaseFree(dragging: true)), "dragging furniture");
        Check(!picker.IsFree(BaseFree(editMode: true)), "edit panel open");
        Check(!picker.IsFree(BaseFree(loading: true)), "loading layout");

        picker.Pause(300);
        Check(picker.IsPaused && !picker.IsFree(BaseFree()), "paused blocks free");
        now = 399.9;
        Check(picker.IsPaused && !picker.IsFree(BaseFree()), "still paused");
        now = 400.0;
        Check(!picker.IsPaused && picker.IsFree(BaseFree()), "pause expired");
    }

    static void PickerWeightsAndGates()
    {
        double now = 0.0;
        DateTime local = new(2026, 12, 16, 14, 0, 0); // Day
        double rand = 0.0;
        var picker = new AmbientActivityPicker(() => now, () => local, () => rand);

        // Day vs night boundary check (night = 22..6)
        Check(!AmbientActivityPicker.IsNight(new DateTime(2026, 12, 16, 6, 0, 0)));
        Check(!AmbientActivityPicker.IsNight(new DateTime(2026, 12, 16, 21, 59, 0)));
        Check(AmbientActivityPicker.IsNight(new DateTime(2026, 12, 16, 22, 0, 0)));
        Check(AmbientActivityPicker.IsNight(new DateTime(2026, 12, 16, 0, 0, 0)));
        Check(AmbientActivityPicker.IsNight(new DateTime(2026, 12, 16, 5, 59, 0)));

        // Day, no read motion, pcIdle < 180s -> sit_bed (3) + sit_chair (2) = total 5
        rand = 0.0;
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 179.9, hasReadMotion: false, out AmbientPick p));
        Check(p.Activity == AmbientActivities.SitBed && p.TargetFurnitureId == "bed-1");

        rand = 0.59; // 0.59 * 5 = 2.95 < 3 -> sit_bed
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 179.9, hasReadMotion: false, out p));
        Check(p.Activity == AmbientActivities.SitBed);

        rand = 0.61; // 0.61 * 5 = 3.05 >= 3 -> sit_chair
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 179.9, hasReadMotion: false, out p));
        Check(p.Activity == AmbientActivities.SitChair && p.TargetFurnitureId == "chair-1");

        // Day, no read motion, pcIdle >= 180s -> sit_bed (3), doze (1), sit_chair (2) = total 6
        rand = 3.5 / 6.0; // falls in doze [3, 4)
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 180.0, hasReadMotion: false, out p));
        Check(p.Activity == AmbientActivities.Doze && p.TargetFurnitureId == "bed-1");

        // Night (23:00), no read motion, pcIdle >= 180s -> sit_bed (2), doze (4), sit_chair (1) = total 7
        local = new DateTime(2026, 12, 16, 23, 0, 0);
        rand = 2.1 / 7.0; // falls in doze [2, 6)
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 200.0, hasReadMotion: false, out p));
        Check(p.Activity == AmbientActivities.Doze);
        rand = 5.9 / 7.0; // still in doze [2, 6)
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 200.0, hasReadMotion: false, out p));
        Check(p.Activity == AmbientActivities.Doze);
        rand = 6.1 / 7.0; // falls in sit_chair [6, 7)
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 200.0, hasReadMotion: false, out p));
        Check(p.Activity == AmbientActivities.SitChair);

        // No repeat: recording sit_bed prevents picking sit_bed next
        picker.RecordStarted(AmbientActivities.SitBed);
        rand = 0.0;
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 0.0, hasReadMotion: false, out p));
        Check(p.Activity == AmbientActivities.SitChair, "must not repeat sit_bed");

        // If only sit_bed is possible and lastActivity is sit_bed -> no pick
        Check(!picker.TryPick("bed-1", null, pcIdleSeconds: 0.0, hasReadMotion: false, out _),
            "must return false rather than repeat when no other activity exists");

        // Read hook: excluded when hasReadMotion=false, picked when hasReadMotion=true (bed preferred, chair fallback)
        local = new DateTime(2026, 12, 16, 12, 0, 0);
        var readPicker = new AmbientActivityPicker(() => now, () => local, () => rand);
        // Day with read motion, pcIdle=0: sit_bed (3), sit_chair (2), read (4) = total 9 -> read is [5, 9)
        rand = 5.1 / 9.0;
        Check(readPicker.TryPick("bed-1", "chair-1", pcIdleSeconds: 0.0, hasReadMotion: true, out p));
        Check(p.Activity == AmbientActivities.Read && p.TargetFurnitureId == "bed-1", "read prefers bed");

        // Bed missing -> read falls back to chair
        rand = 2.1 / 6.0; // sit_chair (2), read (4) = total 6
        Check(readPicker.TryPick(null, "chair-1", pcIdleSeconds: 0.0, hasReadMotion: true, out p));
        Check(p.Activity == AmbientActivities.Read && p.TargetFurnitureId == "chair-1", "read falls back to chair");

        // Wake from doze check
        Check(AmbientActivityPicker.ShouldWakeFromDoze(0.0));
        Check(AmbientActivityPicker.ShouldWakeFromDoze(179.9));
        Check(!AmbientActivityPicker.ShouldWakeFromDoze(180.0));
    }

    static void PickerBanPauseAndDuration()
    {
        double now = 1000.0;
        DateTime local = new(2026, 12, 16, 15, 0, 0);
        var rolls = new Queue<double>();
        var picker = new AmbientActivityPicker(() => now, () => local, () => rolls.Count > 0 ? rolls.Dequeue() : 0.0);

        // Ban bed-1 for 10 minutes (600 s)
        picker.BanFurniture("bed-1");
        Check(picker.IsFurnitureBanned("bed-1"));
        rolls.Enqueue(0.0); rolls.Enqueue(0.0);
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 300.0, hasReadMotion: false, out AmbientPick p));
        Check(p.Activity == AmbientActivities.SitChair && p.TargetFurnitureId == "chair-1", "banned bed skipped");

        now = 1599.0;
        Check(picker.IsFurnitureBanned("bed-1"), "still banned before 600s");
        now = 1600.0;
        Check(!picker.IsFurnitureBanned("bed-1"), "ban expired at 600s");

        // Duration bounds: sit_bed 120..240, doze 180..360
        rolls.Enqueue(0.0); rolls.Enqueue(0.0); // sit_bed min
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 300.0, hasReadMotion: false, out p));
        Check(p.Activity == AmbientActivities.SitBed && Math.Abs(p.DurationSeconds - 120.0) < 1e-6);

        rolls.Enqueue(0.0); rolls.Enqueue(0.999999); // sit_bed max
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 300.0, hasReadMotion: false, out p));
        Check(p.Activity == AmbientActivities.SitBed && p.DurationSeconds > 239.9 && p.DurationSeconds <= 240.0);

        rolls.Enqueue(3.5 / 6.0); rolls.Enqueue(0.5); // doze midpoint = 270s
        Check(picker.TryPick("bed-1", "chair-1", pcIdleSeconds: 300.0, hasReadMotion: false, out p));
        Check(p.Activity == AmbientActivities.Doze && Math.Abs(p.DurationSeconds - 270.0) < 1e-6);

        // Pause(0) clears an active pause immediately
        picker.Pause(300);
        Check(picker.IsPaused);
        picker.Pause(0);
        Check(!picker.IsPaused);
    }

    static void PromptActivityLine()
    {
        var persona = new PersonaDocument { PersonaId = "mogana", Name = "もがな" };
        var expected = new (string Activity, string Text)[]
        {
            (AmbientActivities.Read, "本を読んでいる"),
            (AmbientActivities.Doze, "うとうとしている"),
            (AmbientActivities.SitBed, "ベッドに座って休んでいる"),
            (AmbientActivities.SitChair, "机の椅子に座って休んでいる"),
        };

        foreach (var entry in expected)
        {
            var state = new StatePayload
            {
                Character = new CharacterState
                {
                    Action = CharacterActions.Sitting,
                    Expression = Expressions.Neutral,
                    SeatFurnitureId = "bed-01",
                    ControlledBy = ControlledBy.None,
                    Activity = entry.Activity,
                    ObservedAt = 100
                }
            };
            string prompt = LlmDialogueResponder.BuildSystemPrompt("mogana", persona, state);
            Check(prompt.Contains(entry.Text, StringComparison.Ordinal),
                $"Expected '{entry.Text}' for activity '{entry.Activity}':\n{prompt}");
        }

        foreach (string absent in new[] { null, "", "unknown_activity" })
        {
            var state = new StatePayload
            {
                Character = new CharacterState
                {
                    Action = CharacterActions.Idle,
                    Expression = Expressions.Neutral,
                    ControlledBy = ControlledBy.None,
                    Activity = absent,
                    ObservedAt = 100
                }
            };
            string prompt = LlmDialogueResponder.BuildSystemPrompt("mogana", persona, state);
            Check(!prompt.Contains("character.activity", StringComparison.Ordinal),
                $"Unexpected activity line for '{absent ?? "null"}':\n{prompt}");
        }
    }

    sealed class RecordingBridge : IRuntimeCommandBridge
    {
        public bool Connected { get; set; } = true;
        public readonly ConcurrentQueue<(string Verb, CharacterCommandArgs Args, string DecisionId)> Commands = new();

        public bool IsConnected => Connected;
        public StatePayload State { get; set; }
        public event Action<bool> ConnectionChanged { add { } remove { } }
        public event Action<StatePayload> StateSnapshotReceived { add { } remove { } }
        public event Action<StatePayload> StateChangedReceived { add { } remove { } }
        public event Action<CommandResultPayload> CommandResultReceived;

        public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs args, string decisionId = null,
            string correlationId = null, CancellationToken cancellationToken = default, string commandId = null)
        {
            string id = commandId ?? Envelope.NewId();
            Commands.Enqueue((verb, args, decisionId));
            var accepted = new CommandResultPayload { CommandId = id, Status = ResultStatus.Accepted };
            var completed = new CommandResultPayload { CommandId = id, Status = ResultStatus.Completed };
            CommandResultReceived?.Invoke(accepted);
            CommandResultReceived?.Invoke(completed);
            return Task.FromResult(accepted);
        }

        public Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default) => Task.FromResult(Connected);
    }

    static async Task CoordinatorSendsAmbientPause()
    {
        string dir = Path.Combine(Path.GetTempPath(), "serene-ambient-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var bridge = new RecordingBridge
            {
                State = new StatePayload
                {
                    Character = new CharacterState
                    {
                        Action = CharacterActions.Sitting,
                        Expression = Expressions.Neutral,
                        SeatFurnitureId = "bed-01",
                        ControlledBy = ControlledBy.None,
                        Activity = AmbientActivities.Doze,
                        ModelId = "mogana",
                        ObservedAt = 1
                    }
                }
            };
            using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), new PersonaStore(dir));
            var (sys, agent) = InMemoryChannel.CreatePair();
            var host = new AgentCoreHost(new DummyDialogueResponder());
            var actionResults = new ConcurrentQueue<ActionResultPayload>();
            host.ActionResultReceived += actionResults.Enqueue;

            Task sysTask = coordinator.ServeChannelAsync(sys);
            Task agentTask = host.RunAsync(agent);
            await WaitUntil(() => coordinator.IsReady, "coordinator ready");

            // Connected: sending user message sends ambient.pause (300s, decisionId: null)
            await coordinator.SendUserMessageAsync("おはよう");
            await WaitUntil(() => bridge.Commands.Any(c => c.Verb == CommandVerbs.AmbientPause), "ambient.pause sent");
            var pause = bridge.Commands.First(c => c.Verb == CommandVerbs.AmbientPause);
            Check(pause.Args?.Seconds == AmbientPauseRules.DefaultPauseSeconds, "seconds must be 300");
            Check(pause.DecisionId == null, "ambient.pause is not an AI decision");

            // Disconnected: must not send ambient.pause
            int pauseCountBefore = bridge.Commands.Count(c => c.Verb == CommandVerbs.AmbientPause);
            bridge.Connected = false;
            await coordinator.SendUserMessageAsync("またね");
            await Task.Delay(100);
            Check(bridge.Commands.Count(c => c.Verb == CommandVerbs.AmbientPause) == pauseCountBefore,
                "disconnected bridge must not receive ambient.pause");

            await sys.DisposeAsync();
            await Task.WhenAll(sysTask, agentTask).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
