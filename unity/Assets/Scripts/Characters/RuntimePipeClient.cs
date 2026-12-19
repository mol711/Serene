using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Serene.Characters;
using Serene.Shared;
using Serene.Shared.Contract;
using UnityEngine;

// Unity's end of Pipe B (message-contract 3, 5.2, 5.3, 8): connects to System Core, reports state and runs
// character.command. Pipe I/O runs on a background thread (RuntimeLinkClient); everything that touches
// Unity runs here in Update. Formerly CharacterExpressionPipe (same script GUID, so scenes keep the reference).
[DisallowMultipleComponent]
public sealed class RuntimePipeClient : MonoBehaviour
{
    private const int MaxIncomingMessages = 512;
    private const int MaxMessagesPerFrame = 64;

    private sealed class PipeConnectionState : IDisposable
    {
        public readonly RuntimeLinkClient Link;
        public readonly ConcurrentQueue<Envelope> IncomingMessages = new ConcurrentQueue<Envelope>();
        public readonly DuplicateFilter HandledCommands = new DuplicateFilter();
        public readonly Queue<Envelope> PendingRosterSets = new Queue<Envelope>();
        public Task SendChain = Task.CompletedTask;
        public bool SnapshotPending;
        public bool SnapshotSentOnConnection;
        public bool RosterSetInFlight;
        public string LastReportedSeatFurnitureId;
        private int connectedSignal;

        public PipeConnectionState()
        {
            Link = new RuntimeLinkClient(RuntimeContract.ResolvePipeName(), message => Debug.Log("[Pipe B] " + message));
            Link.Connected += MarkConnected;
            Link.MessageReceived += EnqueueMessage;
            Link.Start();
        }

        public bool IsConnected => Link != null && Link.IsConnected;

        public bool ConsumeConnected() => Interlocked.Exchange(ref connectedSignal, 0) != 0;

        private void MarkConnected() => Interlocked.Exchange(ref connectedSignal, 1);

        private void EnqueueMessage(Envelope message)
        {
            while (IncomingMessages.Count >= MaxIncomingMessages && IncomingMessages.TryDequeue(out _)) { }
            IncomingMessages.Enqueue(message);
        }

        public void Dispose()
        {
            Link.Connected -= MarkConnected;
            Link.MessageReceived -= EnqueueMessage;
            Link.Dispose();
            while (IncomingMessages.TryDequeue(out _)) { }
            PendingRosterSets.Clear();
            SnapshotPending = false;
            SnapshotSentOnConnection = false;
            RosterSetInFlight = false;
            LastReportedSeatFurnitureId = null;
        }
    }

    private sealed class PipeHandoff
    {
        public PipeHandoff(PipeConnectionState state, string modelId, FurnitureEditController furniture)
        {
            State = state;
            ModelId = modelId;
            Furniture = furniture;
        }

        public PipeConnectionState State { get; }
        public string ModelId { get; }
        public FurnitureEditController Furniture { get; }
    }

    private static PipeHandoff pendingHandoff;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        pendingHandoff = null;
    }

    [SerializeField] private MonoBehaviour expressionTarget;
    [Tooltip("Reported as character.modelId. Empty uses the character's root object name.")]
    [SerializeField] private string modelId = "";

    private ICharacterExpressionTarget expressions;
    private CharacterActionController actions;
    private AmbientBehavior ambient;
    private FurnitureEditController furniture;
    private GestureTable gestureTable;
    private PipeConnectionState connectionState;
    private BodyCommandTracker bodyCommands;
    private bool expressionByAgent;
    private bool settingExpressionFromCommand;

    internal string CurrentModelId => string.IsNullOrWhiteSpace(modelId)
        ? transform.root.name.ToLowerInvariant()
        : modelId.Trim();

    internal void SetModelId(string newModelId, bool notifyIfConnected = false)
    {
        modelId = newModelId ?? "";
        if (notifyIfConnected) SendCharacterChanged();
    }

    internal void NotifyModelChanged() => SendCharacterChanged();

    internal static RuntimePipeClient AttachWithHandoff(
        GameObject target,
        RuntimePipeClient source,
        string newModelId,
        FurnitureEditController furnitureController)
    {
        if (target == null) return null;

        FurnitureEditController boundFurniture = furnitureController != null
            ? furnitureController
            : (source != null ? source.furniture : null);
        PipeConnectionState detached = source != null ? source.DetachForHandoff() : null;

        RuntimePipeClient existing = target.GetComponent<RuntimePipeClient>();
        if (existing != null) existing.enabled = false;

        pendingHandoff = new PipeHandoff(detached, newModelId, boundFurniture);
        try
        {
            if (existing != null)
            {
                existing.enabled = true;
                return existing;
            }
            return target.AddComponent<RuntimePipeClient>();
        }
        finally
        {
            if (pendingHandoff != null)
            {
                pendingHandoff.State?.Dispose();
                pendingHandoff = null;
            }
        }
    }

    private PipeConnectionState DetachForHandoff()
    {
        if (expressions != null) expressions.ExpressionChanged -= OnExpressionChanged;
        if (actions != null) actions.StateChanged -= SendCharacterChanged;
        if (ambient != null) ambient.ActivityChanged -= SendCharacterChanged;
        DisplayModeController.Changed -= OnDisplayChanged;
        MascotWindow.HoverChanged -= OnDisplayChanged;
        WallpaperTouch.Touched -= OnRoomTouched;
        UnbindFurniture();
        bodyCommands?.CancelActive(ResultReasons.Superseded);
        bodyCommands?.Reset();
        bodyCommands = null;
        gestureTable = null;
        expressionByAgent = false;
        PipeConnectionState detached = connectionState;
        connectionState = null;
        enabled = false;
        return detached;
    }

    private void OnEnable()
    {
        PipeHandoff handoff = pendingHandoff;
        pendingHandoff = null;

        expressions = expressionTarget as ICharacterExpressionTarget;
        if (expressions == null)
            foreach (MonoBehaviour component in GetComponents<MonoBehaviour>())
                if (component is ICharacterExpressionTarget candidate) { expressions = candidate; break; }
        if (expressions == null)
        {
            handoff?.State?.Dispose();
            Debug.LogError("表情の制御対象が設定されていません。", this);
            enabled = false;
            return;
        }
        actions = GetComponent<CharacterActionController>();
        ambient = GetComponent<AmbientBehavior>();
        if (ambient == null && actions != null) ambient = gameObject.AddComponent<AmbientBehavior>();
        bodyCommands = new BodyCommandTracker(EmitBodyResult);
        expressions.ExpressionChanged += OnExpressionChanged;
        if (actions != null) actions.StateChanged += SendCharacterChanged;
        if (ambient != null) ambient.ActivityChanged += SendCharacterChanged;
        DisplayModeController.Changed += OnDisplayChanged;
        MascotWindow.HoverChanged += OnDisplayChanged;
        WallpaperTouch.Touched += OnRoomTouched;

        if (handoff != null)
        {
            modelId = handoff.ModelId ?? "";
            connectionState = handoff.State ?? new PipeConnectionState();
            if (handoff.Furniture != null) BindFurniture(handoff.Furniture, resyncSnapshot: false);
        }
        else
        {
            connectionState = new PipeConnectionState();
        }
    }

    private void OnDisable()
    {
        if (expressions != null) expressions.ExpressionChanged -= OnExpressionChanged;
        if (actions != null) actions.StateChanged -= SendCharacterChanged;
        if (ambient != null) ambient.ActivityChanged -= SendCharacterChanged;
        DisplayModeController.Changed -= OnDisplayChanged;
        MascotWindow.HoverChanged -= OnDisplayChanged;
        WallpaperTouch.Touched -= OnRoomTouched;
        UnbindFurniture();
        bodyCommands?.CancelActive(ResultReasons.Superseded);
        bodyCommands?.Reset();
        bodyCommands = null;
        gestureTable = null;
        expressionByAgent = false;
        connectionState?.Dispose();
        connectionState = null;
    }

    private void Update()
    {
        PipeConnectionState state = connectionState;
        if (state == null) return;

        if (state.ConsumeConnected())
        {
            state.SnapshotPending = true;
            state.SnapshotSentOnConnection = false;
        }
        int processed = 0;
        while (processed < MaxMessagesPerFrame &&
               connectionState == state &&
               state.IncomingMessages.TryDequeue(out Envelope message))
        {
            Handle(message);
            processed++;
        }
        if (connectionState != state) return;
        if (furniture == null)
        {
            FurnitureEditController found = FindFirstObjectByType<FurnitureEditController>();
            if (found != null) BindFurniture(found, resyncSnapshot: true);
        }
        // Send the snapshot once the saved layout has loaded, so it lists the furniture actually in the room.
        if (state.SnapshotPending && (furniture == null || !furniture.IsLoadingLayout))
        {
            state.SnapshotPending = false;
            SendSnapshot();
        }
    }

    private void BindFurniture(FurnitureEditController controller, bool resyncSnapshot)
    {
        if (ReferenceEquals(furniture, controller)) return;
        UnbindFurniture();
        furniture = controller;
        if (furniture == null) return;
        furniture.FurnitureDraggingChanged += OnFurnitureDraggingChanged;
        furniture.FurnitureLayoutChanged += OnFurnitureLayoutChanged;
        if (resyncSnapshot && connectionState != null && connectionState.SnapshotSentOnConnection && connectionState.IsConnected)
            connectionState.SnapshotPending = true;
    }

    private void UnbindFurniture()
    {
        if (furniture == null) return;
        furniture.FurnitureDraggingChanged -= OnFurnitureDraggingChanged;
        furniture.FurnitureLayoutChanged -= OnFurnitureLayoutChanged;
        furniture = null;
    }

    private void OnFurnitureDraggingChanged(bool editing)
    {
        // Only send room state.changed once at drag start and drag end (message-contract 5.3).
        if (connectionState == null || !connectionState.IsConnected || connectionState.SnapshotPending) return;
        Send(MessageTypes.StateChanged, new StatePayload
        {
            Room = BuildRoomState(editing, UnixTime.NowMilliseconds())
        });
    }

    // The shown display mode changed (the user's choice, or a window over the wallpaper): Serene sets or restores
    // the Windows wallpaper and the speech bubble from it.
    private void OnDisplayChanged()
    {
        if (connectionState == null || !connectionState.IsConnected || connectionState.SnapshotPending) return;
        Send(MessageTypes.StateChanged, new StatePayload
        {
            Room = BuildRoomState(furniture != null && furniture.IsDraggingFurniture, UnixTime.NowMilliseconds())
        });
    }

    // room.touched (contract version 1.11): a click on the clock or the desk papers in the wallpaper.
    private void OnRoomTouched(string target)
    {
        if (connectionState == null || !connectionState.IsConnected) return;
        Send(MessageTypes.RoomTouched, new RoomTouchedPayload { Target = target, ObservedAt = UnixTime.NowMilliseconds() });
    }

    private void OnFurnitureLayoutChanged()
    {
        if (connectionState == null || !connectionState.IsConnected) return;
        if (connectionState.SnapshotPending || (furniture != null && furniture.IsLoadingLayout))
        {
            connectionState.SnapshotPending = true;
            return;
        }
        SendSnapshot();
    }

    private void SendSnapshot()
    {
        if (connectionState == null || !connectionState.IsConnected) return;
        StatePayload snapshot = BuildState(includeAll: true);
        connectionState.LastReportedSeatFurnitureId = snapshot.Character?.SeatFurnitureId;
        connectionState.SnapshotSentOnConnection = true;
        Send(MessageTypes.StateSnapshot, snapshot);
    }

    private void OnExpressionChanged()
    {
        if (!settingExpressionFromCommand || expressions.CurrentExpression == Expressions.Neutral)
            expressionByAgent = false;
        SendCharacterChanged();
    }

    private void Handle(Envelope message)
    {
        try
        {
            switch (message.Type)
            {
                case MessageTypes.CharacterCommand:
                    Execute(message, message.ReadPayload<CharacterCommandPayload>());
                    break;
                case MessageTypes.StateRequest:
                    if (connectionState != null) connectionState.SnapshotPending = true;
                    break;
                case MessageTypes.RosterSet:
                    EnqueueRosterSet(message);
                    break;
                case MessageTypes.AgentStopped:
                    // Only what the AI started is undone (message-contract 8).
                    if (expressionByAgent)
                    {
                        settingExpressionFromCommand = true;
                        try { expressions.TrySetExpression(Expressions.Neutral, null); }
                        finally { settingExpressionFromCommand = false; }
                        expressionByAgent = false;
                    }
                    if (actions != null && actions.CurrentControlledBy == ControlledBy.Agent)
                    {
                        // message-contract 8 does not define a dedicated reason for agent.stopped;
                        // superseded is used per A6.
                        bodyCommands?.CancelActiveIfAgent(ResultReasons.Superseded);
                        actions.StopAgentAction();
                    }
                    break;
                case MessageTypes.Error:
                    ErrorPayload error = message.ReadPayload<ErrorPayload>();
                    Debug.LogWarning($"[Pipe B] System Core reported {error.Code}: {error.Message}", this);
                    break;
                default:
                    SendError(ErrorCodes.InvalidMessage, $"Unity does not accept '{message.Type}'.", message.Id);
                    break;
            }
        }
        catch (ContractFormatException ex)
        {
            SendError(ErrorCodes.InvalidMessage, ex.Message, message.Id);
        }
    }

    private void Execute(Envelope message, CharacterCommandPayload command)
    {
        if (string.IsNullOrEmpty(command.CommandId))
        {
            SendError(ErrorCodes.InvalidMessage, "character.command needs commandId.", message.Id);
            return;
        }
        if (connectionState == null || !connectionState.HandledCommands.TryAdd(command.CommandId)) return;

        CharacterCommandArgs args = command.Args ?? new CharacterCommandArgs();
        switch (command.Verb)
        {
            case CommandVerbs.ExpressionSet:
                bool applied;
                settingExpressionFromCommand = true;
                try { applied = expressions.TrySetExpression(args.Expression, args.DurationMs); }
                finally { settingExpressionFromCommand = false; }
                if (!applied)
                {
                    Result(message, command, ResultStatus.Failed, ResultReasons.NotPossible);
                    return;
                }
                expressionByAgent = !string.IsNullOrEmpty(command.DecisionId) && args.Expression != Expressions.Neutral;
                if (!string.IsNullOrEmpty(command.DecisionId) || args.Expression != Expressions.Neutral)
                    actions?.RequestFaceCamera();
                // express completes as soon as the expression is set (message-contract 6.2).
                Result(message, command, ResultStatus.Accepted, null);
                Result(message, command, ResultStatus.Completed, null);
                return;
            case CommandVerbs.ActionIdle:
                ExecuteIdle(message, command);
                return;
            case CommandVerbs.ActionSitAt:
                ExecuteChairAction(message, command, args, CharacterAction.Sitting);
                return;
            case CommandVerbs.ActionWorkAt:
                ExecuteChairAction(message, command, args, CharacterAction.Working);
                return;
            case CommandVerbs.ActionGesture:
                ExecuteGesture(message, command, args);
                return;
            case CommandVerbs.ModelSet:
                ExecuteModelSet(message, command, args);
                return;
            case CommandVerbs.DisplaySet:
                DisplayModeController display = DisplayModeController.Current;
                if (display == null || !Serene.Display.DisplayLaunchOptions.TryParse(args.DisplayMode, out Serene.Display.DisplayMode mode))
                {
                    Result(message, command, ResultStatus.Failed, ResultReasons.NotPossible);
                    return;
                }
                display.Request(mode, args.AutoMascot);
                Result(message, command, ResultStatus.Accepted, null);
                Result(message, command, ResultStatus.Completed, null);
                return;
            case CommandVerbs.MascotMoveDisplay:
                // The mascot, or the wallpaper (contract 1.10), moves to the next monitor; in the room window, or with
                // one monitor, there is nowhere to go.
                MascotWindow window = MascotRuntime.IsActive ? MascotWindow.Current : null;
                DisplayModeController shown = DisplayModeController.Current;
                bool moved = window != null ? window.MoveToNextMonitor()
                    : shown != null && shown.MoveWallpaperToNextMonitor();
                if (!moved)
                {
                    Result(message, command, ResultStatus.Failed, ResultReasons.NotPossible);
                    return;
                }
                Result(message, command, ResultStatus.Accepted, null);
                Result(message, command, ResultStatus.Completed, null);
                return;
            case CommandVerbs.SpeechMouth:
                ExecuteSpeechMouth(message, command, args);
                return;
            case CommandVerbs.AmbientPause:
                ExecuteAmbientPause(message, command, args);
                return;
            default:
                Result(message, command, ResultStatus.Failed, ResultReasons.NotPossible);
                return;
        }
    }

    // speech.mouth (contract version 1.7): not an AI action, so it leaves controlledBy and the body commands alone.
    private void ExecuteSpeechMouth(Envelope message, CharacterCommandPayload command, CharacterCommandArgs args)
    {
        List<float> levels = args.MouthLevels ?? new List<float>();
        if (SpeechMouthRules.Validate(args.MouthFrameMs, levels) != null || GetComponent<UniVRM10.Vrm10Instance>() == null)
        {
            Result(message, command, ResultStatus.Failed, ResultReasons.NotPossible);
            return;
        }
        LipSyncController lipSync = GetComponent<LipSyncController>();
        if (lipSync == null) lipSync = gameObject.AddComponent<LipSyncController>();
        lipSync.Play(args.MouthFrameMs ?? SpeechMouthRules.FrameMs, levels);
        Result(message, command, ResultStatus.Accepted, null);
        Result(message, command, ResultStatus.Completed, null);
    }

    // ambient.pause (contract version 1.9, message-contract 5.12):
    // not an AI action, so it leaves controlledBy, body commands and expressions alone.
    private void ExecuteAmbientPause(Envelope message, CharacterCommandPayload command, CharacterCommandArgs args)
    {
        if (!AmbientPauseRules.TryValidate(message?.Payload, args?.Seconds, out int seconds))
        {
            Result(message, command, ResultStatus.Failed, ResultReasons.NotPossible);
            return;
        }
        if (ambient == null) ambient = GetComponent<AmbientBehavior>();
        ambient?.Pause(seconds);
        if (seconds > 0) actions?.RequestFaceCamera();
        Result(message, command, ResultStatus.Accepted, null);
        Result(message, command, ResultStatus.Completed, null);
    }

    private void ExecuteModelSet(Envelope message, CharacterCommandPayload command, CharacterCommandArgs args)
    {
        PipeConnectionState state = connectionState;
        if (state == null) return;

        FurnitureEditController activeFurniture = furniture != null
            ? furniture
            : FindFirstObjectByType<FurnitureEditController>();
        CharacterModelSwitcher switcher = activeFurniture != null ? activeFurniture.ModelSwitcher : null;
        if (switcher == null)
        {
            Result(message, command, ResultStatus.Failed, ResultReasons.NotPossible);
            return;
        }

        ModelSetDecision decision = switcher.TrySwitchToModelId(args != null ? args.ModelId : null, out CharacterActionController updatedActions);
        if (decision == ModelSetDecision.NotPossible)
        {
            SendOnState(state, MessageTypes.CommandResult, new CommandResultPayload
            {
                CommandId = command.CommandId,
                Status = ResultStatus.Failed,
                Reason = ResultReasons.NotPossible
            }, message.CorrelationId);
            return;
        }

        SendOnState(state, MessageTypes.CommandResult, new CommandResultPayload
        {
            CommandId = command.CommandId,
            Status = ResultStatus.Completed
        }, message.CorrelationId);

        if (decision == ModelSetDecision.Switch)
        {
            RuntimePipeClient liveClient = updatedActions != null ? updatedActions.GetComponent<RuntimePipeClient>() : null;
            if (liveClient != null)
                liveClient.SendSnapshot();
        }
    }

    private void ExecuteIdle(Envelope message, CharacterCommandPayload command)
    {
        if (actions == null || !actions.CanPlayAction(CharacterAction.Idle))
        {
            bodyCommands.FailImmediate(command.CommandId, message.CorrelationId, ResultReasons.NotPossible);
            return;
        }

        bool isAgent = !string.IsNullOrEmpty(command.DecisionId);
        string controller = isAgent ? ControlledBy.Agent : ControlledBy.User;
        int token = bodyCommands.Begin(command.CommandId, message.CorrelationId, isAgent, null);
        if (!actions.TryStartIdleCommand(controller, (status, reason) => CompleteBodyCommand(token, status, reason)))
            bodyCommands.Fail(token, ResultReasons.NotPossible);
    }

    private void ExecuteGesture(Envelope message, CharacterCommandPayload command, CharacterCommandArgs args)
    {
        if (actions == null)
        {
            bodyCommands.FailImmediate(command.CommandId, message.CorrelationId, ResultReasons.NotPossible);
            return;
        }

        if (gestureTable == null) gestureTable = GestureTable.LoadDefault();
        if (gestureTable == null ||
            !gestureTable.TryGetStateName(args.Name, out string stateName) ||
            !actions.CanPlayGesture(stateName))
        {
            bodyCommands.FailImmediate(command.CommandId, message.CorrelationId, ResultReasons.NotPossible);
            return;
        }

        bool isAgent = !string.IsNullOrEmpty(command.DecisionId);
        string controller = isAgent ? ControlledBy.Agent : ControlledBy.User;
        // A wave over work must not supersede the outstanding work_at command.
        if (actions.CurrentAction == CharacterAction.Working)
        {
            if (actions.TryStartGestureCommand(stateName, controller, (status, reason) => Result(message, command, status, reason)))
                Result(message, command, ResultStatus.Accepted, null);
            else
                bodyCommands.FailImmediate(command.CommandId, message.CorrelationId, ResultReasons.NotPossible);
            return;
        }
        int token = bodyCommands.Begin(command.CommandId, message.CorrelationId, isAgent, null);
        if (!actions.TryStartGestureCommand(stateName, controller, (status, reason) => CompleteBodyCommand(token, status, reason)))
            bodyCommands.Fail(token, ResultReasons.NotPossible);
    }

    private void ExecuteChairAction(Envelope message, CharacterCommandPayload command, CharacterCommandArgs args, CharacterAction seatedAction)
    {
        // Mascot mode does not show the room, so walking to a chair is not offered.
        if (MascotRuntime.IsActive || actions == null || furniture == null || furniture.IsLoadingLayout ||
            !actions.CanStartChairActions(seatedAction))
        {
            bodyCommands.FailImmediate(command.CommandId, message.CorrelationId, ResultReasons.NotPossible);
            return;
        }

        IReadOnlyList<EditableFurniture> activeFurniture = furniture.ActiveFurniture;
        ResolvedSeatPlan plan = SeatPathResolver.Resolve(actions, activeFurniture, args.FurnitureId,
            stayIfAlreadySeated: actions.CanChangeSeatActivity, preferDeskChair: seatedAction == CharacterAction.Working);
        if (!plan.Succeeded)
        {
            bodyCommands.FailImmediate(command.CommandId, message.CorrelationId, plan.FailureReason);
            return;
        }

        bool isAgent = !string.IsNullOrEmpty(command.DecisionId);
        string controller = isAgent ? ControlledBy.Agent : ControlledBy.User;
        if (plan.AlreadySeated && seatedAction == CharacterAction.Sitting && actions.IsSettledOnSeat)
        {
            actions.AdoptSeatedCommand(controller);
            int stayToken = bodyCommands.Begin(command.CommandId, message.CorrelationId, isAgent, plan.FurnitureId);
            bodyCommands.Complete(stayToken);
            return;
        }

        FurnitureStatusDisplay workDisplay = seatedAction == CharacterAction.Working
            ? furniture.FindNearestStatusDisplay(plan.Chair)
            : null;

        bool keepWorkingUntilInterrupted = seatedAction == CharacterAction.Working && !string.IsNullOrEmpty(args.TaskId);
        int token = bodyCommands.Begin(command.CommandId, message.CorrelationId, isAgent, plan.FurnitureId);
        if (!actions.TryStartChairCommand(plan.Chair, seatedAction, plan.Corners, plan.Hips, plan.Approach,
            plan.Forward, activeFurniture, () => furniture != null && furniture.IsDraggingFurniture,
            workDisplay, controller, (status, reason) => CompleteBodyCommand(token, status, reason),
            keepWorkingUntilInterrupted))
        {
            bodyCommands.Fail(token, ResultReasons.NotPossible);
        }
    }

    private void CompleteBodyCommand(int token, string status, string reason)
    {
        if (bodyCommands == null) return;
        switch (status)
        {
            case ResultStatus.Completed:
                bodyCommands.Complete(token);
                break;
            case ResultStatus.Cancelled:
                bodyCommands.Cancel(token, reason);
                break;
            default:
                bodyCommands.Fail(token, reason ?? ResultReasons.NotPossible);
                break;
        }
    }

    private void EmitBodyResult(BodyCommandResult result) =>
        Send(MessageTypes.CommandResult,
            new CommandResultPayload
            {
                CommandId = result.CommandId,
                Status = result.Status,
                Reason = result.Reason,
                FurnitureId = result.FurnitureId
            },
            result.CorrelationId);

    private void Result(Envelope message, CharacterCommandPayload command, string status, string reason, string furnitureId = null) =>
        Send(MessageTypes.CommandResult, new CommandResultPayload { CommandId = command.CommandId, Status = status, Reason = reason, FurnitureId = furnitureId },
            message.CorrelationId);

    private void SendCharacterChanged()
    {
        // Changes before the snapshot would be dropped by System Core anyway (message-contract 7.1).
        if (connectionState == null || !connectionState.IsConnected || connectionState.SnapshotPending) return;
        long now = UnixTime.NowMilliseconds();
        StatePayload state = BuildState(includeAll: false, observedAt: now);
        Send(MessageTypes.StateChanged, state);

        // When seated/stood up, report the single furniture item whose occupied flag changed (message-contract 5.3).
        string currentSeat = state.Character?.SeatFurnitureId;
        string previousSeat = connectionState.LastReportedSeatFurnitureId;
        if (!string.Equals(previousSeat, currentSeat, StringComparison.Ordinal))
        {
            connectionState.LastReportedSeatFurnitureId = currentSeat;
            if (!string.IsNullOrEmpty(previousSeat))
                SendFurnitureOccupiedChanged(previousSeat, occupied: false, now);
            if (!string.IsNullOrEmpty(currentSeat))
                SendFurnitureOccupiedChanged(currentSeat, occupied: true, now);
        }
    }

    private void SendFurnitureOccupiedChanged(string furnitureId, bool occupied, long observedAt)
    {
        EditableFurniture item = FindActiveFurnitureById(furnitureId);
        if (item == null) return;
        Send(MessageTypes.StateChanged, new StatePayload
        {
            Furniture = new List<FurnitureState> { BuildFurnitureState(item, occupied, observedAt) }
        });
    }

    private EditableFurniture FindActiveFurnitureById(string furnitureId)
    {
        if (furniture == null || string.IsNullOrEmpty(furnitureId)) return null;
        foreach (EditableFurniture item in furniture.ActiveFurniture)
        {
            if (item != null && item.gameObject.activeInHierarchy &&
                string.Equals(item.FurnitureId, furnitureId, StringComparison.Ordinal))
                return item;
        }
        return null;
    }

    private StatePayload BuildState(bool includeAll, long? observedAt = null)
    {
        long now = observedAt ?? UnixTime.NowMilliseconds();
        string seat = actions != null ? actions.SeatFurnitureId : null;
        string action = actions == null ? CharacterActions.Idle : actions.CurrentAction switch
        {
            CharacterAction.Walking => CharacterActions.Walking,
            CharacterAction.Sitting => CharacterActions.Sitting,
            CharacterAction.Working => CharacterActions.Working,
            CharacterAction.Gesturing => CharacterActions.Gesturing,
            _ => CharacterActions.Idle
        };
        var state = new StatePayload
        {
            Character = new CharacterState
            {
                Action = action,
                Expression = expressions.CurrentExpression,
                SeatFurnitureId = seat,
                ControlledBy = actions != null ? actions.CurrentControlledBy : ControlledBy.None,
                Activity = ambient != null ? ambient.CurrentActivity : null,
                ModelId = CurrentModelId,
                ObservedAt = now
            }
        };
        if (!includeAll) return state;

        state.Room = BuildRoomState(furniture != null && furniture.IsDraggingFurniture, now);
        state.Furniture = new List<FurnitureState>();
        if (furniture != null)
        {
            foreach (EditableFurniture item in furniture.ActiveFurniture)
            {
                if (item == null || !item.gameObject.activeInHierarchy || string.IsNullOrEmpty(item.FurnitureId)) continue;
                state.Furniture.Add(BuildFurnitureState(item, string.Equals(item.FurnitureId, seat, StringComparison.Ordinal), now));
            }
        }
        state.Models = BuildModelStates();
        return state;
    }

    private List<ModelState> BuildModelStates()
    {
        CharacterModelSwitcher switcher = furniture != null ? furniture.ModelSwitcher : null;
        if (switcher != null) return switcher.BuildModelStates();

        CharacterRoster roster = CharacterRoster.LoadDefault();
        List<CharacterRoster.Entry> valid = roster != null ? roster.CollectValidEntries() : new List<CharacterRoster.Entry>();
        var models = new List<ModelState>(valid.Count);
        for (int i = 0; i < valid.Count; i++)
        {
            CharacterRoster.Entry entry = valid[i];
            models.Add(new ModelState
            {
                ModelId = entry.modelId,
                DisplayName = string.IsNullOrWhiteSpace(entry.displayName) ? entry.modelId : entry.displayName.Trim(),
                Bundled = true,
                Loaded = entry.prefab != null
            });
        }
        return models;
    }

    private void EnqueueRosterSet(Envelope message)
    {
        PipeConnectionState state = connectionState;
        if (state == null) return;
        state.PendingRosterSets.Clear();
        state.PendingRosterSets.Enqueue(message);
        if (!state.RosterSetInFlight)
            _ = ProcessRosterSetQueueAsync(state, furniture);
    }

    private static async Task ProcessRosterSetQueueAsync(PipeConnectionState state, FurnitureEditController boundFurniture)
    {
        state.RosterSetInFlight = true;
        try
        {
            while (state.PendingRosterSets.Count > 0)
            {
                Envelope request = state.PendingRosterSets.Dequeue();
                RosterSetPayload payload;
                try
                {
                    payload = request.ReadPayload<RosterSetPayload>();
                }
                catch (ContractFormatException ex)
                {
                    SendOnState(state, MessageTypes.Error, new ErrorPayload
                    {
                        Code = ErrorCodes.InvalidMessage,
                        Message = ex.Message,
                        RelatedId = request.Id
                    });
                    continue;
                }

                FurnitureEditController activeFurniture = boundFurniture != null
                    ? boundFurniture
                    : FindFirstObjectByType<FurnitureEditController>();
                CharacterModelSwitcher switcher = activeFurniture != null ? activeFurniture.ModelSwitcher : null;
                if (switcher == null)
                {
                    var fallbackResults = new List<RosterEntryResult>();
                    if (payload != null && payload.Entries != null)
                    {
                        for (int i = 0; i < payload.Entries.Count; i++)
                        {
                            RosterEntry entry = payload.Entries[i];
                            if (entry == null) continue;
                            fallbackResults.Add(new RosterEntryResult
                            {
                                ModelId = entry.ModelId ?? string.Empty,
                                Status = RosterResultStatus.Failed,
                                Reason = RosterFailureReasons.InvalidVrm
                            });
                        }
                    }
                    RespondOnState(state, request, MessageTypes.RosterSetResult, new RosterSetResultPayload { Entries = fallbackResults });
                    continue;
                }

                CharacterModelSwitcher.RosterApplyOutcome outcome = await switcher.ApplyRosterSetAsync(payload);
                RespondOnState(state, request, MessageTypes.RosterSetResult, outcome.Result);

                if (outcome.RosterChanged)
                {
                    CharacterActionController currentActions = switcher.CurrentActions;
                    RuntimePipeClient liveClient = currentActions != null ? currentActions.GetComponent<RuntimePipeClient>() : null;
                    if (liveClient != null)
                        liveClient.SendSnapshot();
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        finally
        {
            state.RosterSetInFlight = false;
        }
    }

    private static void SendOnState(PipeConnectionState state, string type, object payload, string correlationId = null)
    {
        RuntimeLinkClient client = state != null ? state.Link : null;
        if (client == null) return;
        string kind = MessageCatalog.TryGet(type, out MessageCatalog.Entry entry) ? entry.Kind : MessageKind.Event;
        state.SendChain = state.SendChain.ContinueWith(_ => client.TrySendAsync(kind, type, payload, correlationId), TaskScheduler.Default)
            .Unwrap()
            .ContinueWith(task =>
            {
                if (task.IsFaulted) Debug.LogException(task.Exception);
            }, TaskScheduler.Default);
    }

    private static void RespondOnState(PipeConnectionState state, Envelope request, string type, object payload)
    {
        RuntimeLinkClient client = state != null ? state.Link : null;
        if (client == null || request == null) return;
        state.SendChain = state.SendChain.ContinueWith(_ => client.TryRespondAsync(request, type, payload), TaskScheduler.Default)
            .Unwrap()
            .ContinueWith(task =>
            {
                if (task.IsFaulted) Debug.LogException(task.Exception);
            }, TaskScheduler.Default);
    }

    private static RoomState BuildRoomState(bool editingFurniture, long observedAt) => new RoomState
    {
        Id = RoomTemplate.LoadSelection().Id,
        EditingFurniture = editingFurniture,
        DisplayMode = Serene.Display.DisplayLaunchOptions.Name(DisplayModeController.ShownMode),
        StillImagePath = DisplayModeController.ShownMode == Serene.Display.DisplayMode.Mascot ? DisplayModeController.StillImagePath : null,
        MascotHover = DisplayModeController.ShownMode == Serene.Display.DisplayMode.Mascot ? MascotHoverNow(out _) : (bool?)null,
        MascotBox = DisplayModeController.ShownMode == Serene.Display.DisplayMode.Mascot && MascotHoverNow(out Serene.Mascot.MascotRect box)
            ? new ScreenRect { X = box.X, Y = box.Y, Width = box.Width, Height = box.Height }
            : null,
        MascotDragging = DisplayModeController.ShownMode == Serene.Display.DisplayMode.Mascot
            ? MascotWindow.Current != null && MascotWindow.Current.IsDragging
            : (bool?)null,
        WallpaperMonitor = DisplayModeController.ShownWallpaperMonitor is Serene.Mascot.MascotRect monitor
            ? new ScreenRect { X = monitor.X, Y = monitor.Y, Width = monitor.Width, Height = monitor.Height }
            : null,
        ObservedAt = observedAt
    };

    private static bool MascotHoverNow(out Serene.Mascot.MascotRect box)
    {
        MascotWindow mascot = MascotWindow.Current;
        if (mascot != null) return mascot.TryGetCursorOnCharacter(out box);
        box = default;
        return false;
    }

    private static FurnitureState BuildFurnitureState(EditableFurniture item, bool occupied, long observedAt)
    {
        var capabilities = new List<string>();
        if (item.TryGetComponent<FurnitureSeat>(out _)) capabilities.Add(FurnitureCapabilities.Seat);
        if (item.Function == FurnitureFunction.StatusDisplay) capabilities.Add(FurnitureCapabilities.StatusDisplay);
        string displayName = string.IsNullOrWhiteSpace(item.name) ? null : item.name.Trim();
        return new FurnitureState
        {
            FurnitureId = item.FurnitureId,
            DisplayName = displayName,
            Capabilities = capabilities,
            Occupied = occupied,
            ObservedAt = observedAt
        };
    }

    private void Send(string type, object payload, string correlationId = null)
    {
        PipeConnectionState state = connectionState;
        RuntimeLinkClient client = state != null ? state.Link : null;
        if (client == null) return;
        string kind = MessageCatalog.TryGet(type, out MessageCatalog.Entry entry) ? entry.Kind : MessageKind.Event;
        // Chained so results and state reach System Core in the order they were produced.
        state.SendChain = state.SendChain.ContinueWith(_ => client.TrySendAsync(kind, type, payload, correlationId), TaskScheduler.Default)
            .Unwrap()
            .ContinueWith(task =>
            {
                if (task.IsFaulted) Debug.LogException(task.Exception);
            }, TaskScheduler.Default);
    }

    private void SendError(string code, string text, string relatedId) =>
        Send(MessageTypes.Error, new ErrorPayload { Code = code, Message = text, RelatedId = relatedId });
}
