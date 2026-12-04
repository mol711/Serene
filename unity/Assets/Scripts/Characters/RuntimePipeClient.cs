using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Serene.Shared;
using Serene.Shared.Contract;
using UnityEngine;

// Unity's end of Pipe B (message-contract 3, 5.2, 5.3, 8): connects to System Core, reports state and runs
// character.command. Pipe I/O runs on a background thread (RuntimeLinkClient); everything that touches
// Unity runs here in Update. Formerly CharacterExpressionPipe (same script GUID, so scenes keep the reference).
[DisallowMultipleComponent]
public sealed class RuntimePipeClient : MonoBehaviour
{
    [SerializeField] private MonoBehaviour expressionTarget;
    [Tooltip("Reported as character.modelId. Empty uses the character's root object name.")]
    [SerializeField] private string modelId = "";

    private readonly ConcurrentQueue<Action> mainThread = new ConcurrentQueue<Action>();
    private readonly DuplicateFilter handledCommands = new DuplicateFilter();
    private ICharacterExpressionTarget expressions;
    private CharacterActionController actions;
    private FurnitureEditController furniture;
    private RuntimeLinkClient link;
    private Task sendChain = Task.CompletedTask;
    private bool snapshotPending;
    private bool expressionByAgent;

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
        expressions.ExpressionChanged += SendCharacterChanged;
        if (actions != null) actions.StateChanged += SendCharacterChanged;

        var client = new RuntimeLinkClient(RuntimeContract.ResolvePipeName(), message => Debug.Log("[Pipe B] " + message));
        client.Connected += () => mainThread.Enqueue(() => snapshotPending = true);
        client.MessageReceived += message => mainThread.Enqueue(() => Handle(message));
        link = client;
        client.Start();
    }

    private void OnDisable()
    {
        if (expressions != null) expressions.ExpressionChanged -= SendCharacterChanged;
        if (actions != null) actions.StateChanged -= SendCharacterChanged;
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
                    // Only what the AI started is undone (message-contract 8). Body actions follow in A6.
                    if (expressionByAgent) expressions.TrySetExpression(Expressions.Neutral, null);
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
                if (!expressions.TrySetExpression(args.Expression, args.DurationMs))
                {
                    Result(message, command, ResultStatus.Failed, ResultReasons.NotPossible);
                    return;
                }
                expressionByAgent = command.DecisionId != null;
                // express completes as soon as the expression is set (message-contract 6.2).
                Result(message, command, ResultStatus.Accepted, null);
                Result(message, command, ResultStatus.Completed, null);
                return;
            default:
                // action.idle / sit_at / work_at are connected in A6.
                Result(message, command, ResultStatus.Failed, ResultReasons.NotPossible);
                return;
        }
    }

    private void Result(Envelope message, CharacterCommandPayload command, string status, string reason) =>
        Send(MessageTypes.CommandResult, new CommandResultPayload { CommandId = command.CommandId, Status = status, Reason = reason },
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
            _ => CharacterActions.Idle
        };
        var state = new StatePayload
        {
            Character = new CharacterState
            {
                Action = action,
                Expression = expressions.CurrentExpression,
                SeatFurnitureId = seat,
                // Until AI-started actions exist (A6), anything but standing idle was started by the user.
                ControlledBy = action == CharacterActions.Idle && seat == null ? ControlledBy.None : ControlledBy.User,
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
