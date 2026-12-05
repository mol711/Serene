using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
    private readonly struct SeatPose
    {
        public SeatPose(Vector3 hips, Vector3 approach, Vector3 forward)
        {
            Hips = hips;
            Approach = approach;
            Forward = forward;
        }

        public Vector3 Hips { get; }
        public Vector3 Approach { get; }
        public Vector3 Forward { get; }
    }

    [SerializeField] private MonoBehaviour expressionTarget;
    [Tooltip("Reported as character.modelId. Empty uses the character's root object name.")]
    [SerializeField] private string modelId = "";

    private readonly ConcurrentQueue<Action> mainThread = new ConcurrentQueue<Action>();
    private readonly DuplicateFilter handledCommands = new DuplicateFilter();
    private ICharacterExpressionTarget expressions;
    private CharacterActionController actions;
    private FurnitureEditController furniture;
    private GestureTable gestureTable;
    private RuntimeLinkClient link;
    private BodyCommandTracker bodyCommands;
    private Task sendChain = Task.CompletedTask;
    private bool snapshotPending;
    private bool expressionByAgent;
    private bool settingExpressionFromCommand;

    private void OnEnable()
    {
        expressions = expressionTarget as ICharacterExpressionTarget;
        if (expressions == null)
            foreach (MonoBehaviour component in GetComponents<MonoBehaviour>())
                if (component is ICharacterExpressionTarget candidate) { expressions = candidate; break; }
        if (expressions == null)
        {
            Debug.LogError("表情の制御対象が設定されていません。", this);
            enabled = false;
            return;
        }
        actions = GetComponent<CharacterActionController>();
        bodyCommands = new BodyCommandTracker(EmitBodyResult);
        expressions.ExpressionChanged += OnExpressionChanged;
        if (actions != null) actions.StateChanged += SendCharacterChanged;

        var client = new RuntimeLinkClient(RuntimeContract.ResolvePipeName(), message => Debug.Log("[Pipe B] " + message));
        client.Connected += () => mainThread.Enqueue(() => snapshotPending = true);
        client.MessageReceived += message => mainThread.Enqueue(() => Handle(message));
        link = client;
        client.Start();
    }

    private void OnDisable()
    {
        if (expressions != null) expressions.ExpressionChanged -= OnExpressionChanged;
        if (actions != null) actions.StateChanged -= SendCharacterChanged;
        bodyCommands?.Reset();
        bodyCommands = null;
        gestureTable = null;
        expressionByAgent = false;
        link?.Dispose();
        link = null;
        while (mainThread.TryDequeue(out _)) { }
        snapshotPending = false;
    }

    private void Update()
    {
        while (mainThread.TryDequeue(out Action action)) action();
        if (furniture == null) furniture = FindFirstObjectByType<FurnitureEditController>();
        // Send the snapshot once the saved layout has loaded, so it lists the furniture actually in the room.
        if (snapshotPending && (furniture == null || !furniture.IsLoadingLayout))
        {
            snapshotPending = false;
            Send(MessageTypes.StateSnapshot, BuildState(includeAll: true));
        }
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
                    snapshotPending = true;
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
        if (!handledCommands.TryAdd(command.CommandId)) return;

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
            default:
                Result(message, command, ResultStatus.Failed, ResultReasons.NotPossible);
                return;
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
        int token = bodyCommands.Begin(command.CommandId, message.CorrelationId, isAgent, null);
        if (!actions.TryStartGestureCommand(stateName, controller, (status, reason) => CompleteBodyCommand(token, status, reason)))
            bodyCommands.Fail(token, ResultReasons.NotPossible);
    }

    private void ExecuteChairAction(Envelope message, CharacterCommandPayload command, CharacterCommandArgs args, CharacterAction seatedAction)
    {
        if (actions == null || furniture == null || furniture.IsLoadingLayout || !actions.CanStartChairActions(seatedAction))
        {
            bodyCommands.FailImmediate(command.CommandId, message.CorrelationId, ResultReasons.NotPossible);
            return;
        }

        IReadOnlyList<EditableFurniture> activeFurniture = furniture.ActiveFurniture;
        var candidates = new List<SeatCandidate>(activeFurniture.Count);
        var chairById = new Dictionary<string, EditableFurniture>(StringComparer.Ordinal);
        var poseById = new Dictionary<string, SeatPose>(StringComparer.Ordinal);
        Vector3 startPosition = actions.PathStartPosition;
        string currentSeatId = actions.SeatFurnitureId;

        foreach (EditableFurniture item in activeFurniture)
        {
            if (item == null || !item.gameObject.activeInHierarchy || !item.isActiveAndEnabled || string.IsNullOrEmpty(item.FurnitureId))
                continue;
            if (chairById.ContainsKey(item.FurnitureId)) continue;

            bool hasSeat = item.TryGetComponent(out FurnitureSeat seat);
            bool hasValidPose = false;
            float distanceSq = float.PositiveInfinity;
            if (hasSeat && seat.TryGetPose(out Vector3 hips, out Vector3 approach, out Vector3 forward))
            {
                hasValidPose = true;
                distanceSq = (approach - startPosition).sqrMagnitude;
                poseById.Add(item.FurnitureId, new SeatPose(hips, approach, forward));
            }
            bool occupied = item.FurnitureId == currentSeatId;

            chairById.Add(item.FurnitureId, item);
            candidates.Add(new SeatCandidate(item.FurnitureId, hasSeat, hasValidPose, occupied, distanceSq));
        }

        Vector3[] matchedCorners = null;
        bool CanReach(string id)
        {
            if (!poseById.TryGetValue(id, out SeatPose pose)) return false;
            if (!actions.TryFindPathFromStart(pose.Approach, activeFurniture, out Vector3[] corners)) return false;
            matchedCorners = corners;
            return true;
        }

        bool stayIfAlreadySeated = seatedAction == CharacterAction.Sitting && actions.IsSeatedIdle;
        SeatSelectionResult selection = SeatCandidateSelector.Select(candidates, args.FurnitureId, CanReach,
            currentSeatId, stayIfAlreadySeated);
        if (!selection.Succeeded)
        {
            bodyCommands.FailImmediate(command.CommandId, message.CorrelationId, selection.FailureReason);
            return;
        }

        bool isAgent = !string.IsNullOrEmpty(command.DecisionId);
        string controller = isAgent ? ControlledBy.Agent : ControlledBy.User;
        if (selection.AlreadySeated)
        {
            actions.AdoptSeatedCommand(controller);
            int stayToken = bodyCommands.Begin(command.CommandId, message.CorrelationId, isAgent, selection.SelectedFurnitureId);
            bodyCommands.Complete(stayToken);
            return;
        }

        EditableFurniture targetChair = chairById[selection.SelectedFurnitureId];
        SeatPose targetPose = poseById[selection.SelectedFurnitureId];
        FurnitureStatusDisplay workDisplay = seatedAction == CharacterAction.Working
            ? furniture.FindNearestStatusDisplay(targetChair)
            : null;

        int token = bodyCommands.Begin(command.CommandId, message.CorrelationId, isAgent, selection.SelectedFurnitureId);
        if (!actions.TryStartChairCommand(targetChair, seatedAction, matchedCorners, targetPose.Hips, targetPose.Approach,
            targetPose.Forward, activeFurniture, () => furniture != null && furniture.IsDraggingFurniture,
            workDisplay, controller, (status, reason) => CompleteBodyCommand(token, status, reason)))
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
        if (link == null || !link.IsConnected || snapshotPending) return;
        Send(MessageTypes.StateChanged, BuildState(includeAll: false));
    }

    private StatePayload BuildState(bool includeAll)
    {
        long now = UnixTime.NowMilliseconds();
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
                ModelId = string.IsNullOrWhiteSpace(modelId) ? transform.root.name.ToLowerInvariant() : modelId,
                ObservedAt = now
            }
        };
        if (!includeAll) return state;

        state.Room = new RoomState { Id = RoomTemplate.LoadSelection().Id, ObservedAt = now };
        state.Furniture = new List<FurnitureState>();
        if (furniture != null)
        {
            foreach (EditableFurniture item in furniture.ActiveFurniture)
            {
                if (item == null || !item.gameObject.activeInHierarchy || string.IsNullOrEmpty(item.FurnitureId)) continue;
                var capabilities = new List<string>();
                if (item.TryGetComponent<FurnitureSeat>(out _)) capabilities.Add(FurnitureCapabilities.Seat);
                if (item.Function == FurnitureFunction.StatusDisplay) capabilities.Add(FurnitureCapabilities.StatusDisplay);
                state.Furniture.Add(new FurnitureState
                {
                    FurnitureId = item.FurnitureId,
                    Capabilities = capabilities,
                    Occupied = item.FurnitureId == seat,
                    ObservedAt = now
                });
            }
        }
        return state;
    }

    private void Send(string type, object payload, string correlationId = null)
    {
        RuntimeLinkClient client = link;
        if (client == null) return;
        string kind = MessageCatalog.TryGet(type, out MessageCatalog.Entry entry) ? entry.Kind : MessageKind.Event;
        // Chained so results and state reach System Core in the order they were produced.
        sendChain = sendChain.ContinueWith(_ => client.TrySendAsync(kind, type, payload, correlationId), TaskScheduler.Default)
            .Unwrap()
            .ContinueWith(task =>
            {
                if (task.IsFaulted) Debug.LogException(task.Exception);
            }, TaskScheduler.Default);
    }

    private void SendError(string code, string text, string relatedId) =>
        Send(MessageTypes.Error, new ErrorPayload { Code = code, Message = text, RelatedId = relatedId });
}
