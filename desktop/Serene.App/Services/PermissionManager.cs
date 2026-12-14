#nullable enable
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal enum PermissionOutcome
{
    Allowed,
    Rejected,
    Duplicate
}

internal readonly record struct PermissionDecision(PermissionOutcome Outcome, string? Reason)
{
    public static PermissionDecision Allow() => new(PermissionOutcome.Allowed, null);
    public static PermissionDecision Reject(string reason) => new(PermissionOutcome.Rejected, reason);
    public static PermissionDecision Duplicate() => new(PermissionOutcome.Duplicate, null);
}

// Validates Action Intents before Command Translator converts them to Unity commands (message-contract 6.4, 7.1).
internal sealed class PermissionManager
{
    private readonly Func<long> clock;
    private readonly Func<bool>? isFurnitureEditing;
    private readonly Func<bool>? isTaskEnabled;
    private readonly Func<bool>? isTaskRunning;
    private readonly DuplicateFilter seenDecisions;

    public PermissionManager(
        Func<long>? clock = null,
        Func<bool>? isFurnitureEditing = null,
        DuplicateFilter? seenDecisions = null,
        Func<bool>? isTaskEnabled = null,
        Func<bool>? isTaskRunning = null)
    {
        this.clock = clock ?? UnixTime.NowMilliseconds;
        this.isFurnitureEditing = isFurnitureEditing;
        this.seenDecisions = seenDecisions ?? new DuplicateFilter();
        this.isTaskEnabled = isTaskEnabled;
        this.isTaskRunning = isTaskRunning;
    }

    public PermissionDecision Evaluate(ActionIntentPayload payload, StatePayload? state)
    {
        if (payload is null) return PermissionDecision.Reject(ResultReasons.UnknownIntent);

        // 7.1: deduplicate by decisionId so the same decision is never executed twice.
        if (!string.IsNullOrEmpty(payload.DecisionId) && !seenDecisions.TryAdd(payload.DecisionId))
            return PermissionDecision.Duplicate();

        // 6.4-1: check expiration.
        long now = clock();
        if (payload.ExpiresAt <= now)
            return PermissionDecision.Reject(ResultReasons.Expired);

        // 6.4-2: check intent vocabulary and argument values.
        ActionIntent? intent = payload.Intent;
        if (intent is null || !IntentNames.IsKnown(intent.Name))
            return PermissionDecision.Reject(ResultReasons.UnknownIntent);

        switch (intent.Name)
        {
            case IntentNames.Express:
                if (!Expressions.IsKnown(intent.Expression))
                    return PermissionDecision.Reject(ResultReasons.UnknownIntent);
                if (intent.DurationMs.HasValue && intent.DurationMs.Value <= 0)
                    return PermissionDecision.Reject(ResultReasons.UnknownIntent);
                break;
            case IntentNames.Idle:
            case IntentNames.MoveDisplay:
                break;
            case IntentNames.Gesture:
                if (!Gestures.IsKnown(intent.GestureName))
                    return PermissionDecision.Reject(ResultReasons.UnknownIntent);
                break;
            case IntentNames.Sit:
            case IntentNames.Work:
                // 6.4-3: if furnitureId is specified, verify it exists as a seat in the state copy.
                // When omitted, leave seat selection to Unity (6.3-3).
                if (!string.IsNullOrEmpty(intent.FurnitureId))
                {
                    FurnitureState? target = state?.Furniture?.FirstOrDefault(
                        f => string.Equals(f.FurnitureId, intent.FurnitureId, StringComparison.Ordinal));
                    bool isSeat = target?.Capabilities?.Contains(FurnitureCapabilities.Seat, StringComparer.Ordinal) == true;
                    if (!isSeat)
                        return PermissionDecision.Reject(ResultReasons.NotPossible);
                }
                break;
            case IntentNames.DelegateTask:
                // 5.10 / 5.11 / 6.1: summary (<= 200 chars), workspace ("default" or omitted),
                // optional kind ("task" / "search", omitted -> "task"), and query (required for "search", <= 100 chars).
                string? summary = intent.Summary?.Trim();
                if (string.IsNullOrEmpty(summary) || summary.Length > 200)
                    return PermissionDecision.Reject(ResultReasons.UnknownIntent);
                if (!string.IsNullOrEmpty(intent.Workspace) && !TaskWorkspaces.IsKnown(intent.Workspace))
                    return PermissionDecision.Reject(ResultReasons.UnknownIntent);
                string? kind = string.IsNullOrWhiteSpace(intent.Kind) ? TaskKinds.Task : intent.Kind.Trim();
                if (!TaskKinds.IsKnown(kind))
                    return PermissionDecision.Reject(ResultReasons.UnknownIntent);
                if (string.Equals(kind, TaskKinds.Search, StringComparison.Ordinal))
                {
                    if (!WebSearchResultParser.IsValidQuery(intent.Query))
                        return PermissionDecision.Reject(ResultReasons.UnknownIntent);
                }
                if (isTaskEnabled is not null && !isTaskEnabled())
                    return PermissionDecision.Reject(ResultReasons.Disabled);
                if (isTaskRunning is not null && isTaskRunning())
                    return PermissionDecision.Reject(ResultReasons.BusyTask);
                return PermissionDecision.Allow();
            default:
                return PermissionDecision.Reject(ResultReasons.UnknownIntent);
        }

        // 6.4-4: refuse body actions while the user is editing (dragging) furniture; express is allowed.
        bool editing = isFurnitureEditing is not null
            ? isFurnitureEditing()
            : state?.Room?.EditingFurniture == true;
        if (IsBodyIntent(intent.Name) && editing)
            return PermissionDecision.Reject(ResultReasons.Busy);

        // 6.4-5: refuse body actions while a background task is running; express is allowed (contract version 1.5).
        if (IsBodyIntent(intent.Name) && isTaskRunning is not null && isTaskRunning())
            return PermissionDecision.Reject(ResultReasons.BusyTask);

        return PermissionDecision.Allow();
    }

    private static bool IsBodyIntent(string? intentName) =>
        intentName is IntentNames.Idle or IntentNames.Sit or IntentNames.Work or IntentNames.Gesture;
}
