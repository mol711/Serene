#nullable enable
using System.Runtime.Versioning;
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal readonly record struct TranslatedCommand(string Verb, CharacterCommandArgs Args);

// Converts permitted Action Intents to Unity character.command verbs/args and maps command.result back to action.result (message-contract 6.1, 6.5).
internal static class CommandTranslator
{
    public static TranslatedCommand Translate(ActionIntent intent)
    {
        if (intent is null) throw new ArgumentNullException(nameof(intent));
        return intent.Name switch
        {
            IntentNames.Express => new TranslatedCommand(
                CommandVerbs.ExpressionSet,
                new CharacterCommandArgs
                {
                    Expression = intent.Expression,
                    DurationMs = intent.DurationMs ?? Expressions.DefaultDurationMs
                }),
            IntentNames.Idle => new TranslatedCommand(
                CommandVerbs.ActionIdle,
                new CharacterCommandArgs()),
            IntentNames.Sit => new TranslatedCommand(
                CommandVerbs.ActionSitAt,
                new CharacterCommandArgs { FurnitureId = intent.FurnitureId }),
            IntentNames.Work => new TranslatedCommand(
                CommandVerbs.ActionWorkAt,
                new CharacterCommandArgs { FurnitureId = intent.FurnitureId }),
            IntentNames.Gesture => new TranslatedCommand(
                CommandVerbs.ActionGesture,
                new CharacterCommandArgs { Name = intent.GestureName }),
            IntentNames.MoveDisplay => new TranslatedCommand(
                CommandVerbs.MascotMoveDisplay,
                new CharacterCommandArgs()),
            _ => throw new ArgumentException($"Unsupported intent '{intent.Name}'.", nameof(intent))
        };
    }

    public static ActionResultPayload ToActionResult(string decisionId, CommandResultPayload result) => new()
    {
        DecisionId = decisionId,
        Status = result.Status,
        Reason = result.Reason,
        FurnitureId = result.FurnitureId
    };
}

// Pipe B surface consumed by AgentCoordinator, allowing tests to plug in either a real RuntimeLinkServer or a test double.
internal interface IRuntimeCommandBridge
{
    bool IsConnected { get; }
    StatePayload? State { get; }
    event Action<bool>? ConnectionChanged;
    event Action<StatePayload>? StateSnapshotReceived;
    event Action<StatePayload>? StateChangedReceived;
    event Action<CommandResultPayload>? CommandResultReceived;

    Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs? args, string? decisionId = null,
        string? correlationId = null, CancellationToken cancellationToken = default, string? commandId = null);
    Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default);
}

[SupportedOSPlatform("windows")]
internal sealed class RuntimeLinkCommandBridge : IRuntimeCommandBridge
{
    private readonly RuntimeLinkServer server;

    public RuntimeLinkCommandBridge(RuntimeLinkServer server)
    {
        this.server = server ?? throw new ArgumentNullException(nameof(server));
        server.ConnectionChanged += connected => ConnectionChanged?.Invoke(connected);
        server.StateSnapshotReceived += snapshot => StateSnapshotReceived?.Invoke(snapshot);
        server.StateChangedReceived += change => StateChangedReceived?.Invoke(change);
        server.CommandResultReceived += result => CommandResultReceived?.Invoke(result);
    }

    public bool IsConnected => server.IsConnected;
    public StatePayload? State => server.State;
    public event Action<bool>? ConnectionChanged;
    public event Action<StatePayload>? StateSnapshotReceived;
    public event Action<StatePayload>? StateChangedReceived;
    public event Action<CommandResultPayload>? CommandResultReceived;

    public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs? args, string? decisionId = null,
        string? correlationId = null, CancellationToken cancellationToken = default, string? commandId = null) =>
        server.SendCommandAsync(verb, args, decisionId, correlationId, cancellationToken, commandId);

    public Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default) =>
        server.SendAgentStoppedAsync(cancellationToken);
}
