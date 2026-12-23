#nullable enable
using System.Collections.Concurrent;

namespace Serene.Desktop;

internal sealed record McpToolApprovalRequest(
    string RequestId,
    string ConversationId,
    string PersonaDisplayName,
    string ToolName,
    string ArgumentsDisplay);

internal enum McpToolApprovalOutcome
{
    Allowed,
    UserDenied,
    TimedOut,
    Cancelled
}

// Manages per-tool MCP authorization policies (U4 §2):
// - "ask" / "deny" are persisted in settings.json (mcp.toolPolicies).
// - "allow for this session" is held only in memory and cleared when Serene exits.
// - Unconfigured default: readOnlyHint == true -> Ask; otherwise -> Deny.
internal sealed class McpToolPolicyManager
{
    private readonly object gate = new();
    private readonly Dictionary<string, McpToolPolicy> savedPolicies = new(StringComparer.Ordinal);
    private readonly HashSet<string> sessionAllowed = new(StringComparer.Ordinal);

    public McpToolPolicyManager(IReadOnlyDictionary<string, string>? initialSavedPolicies = null)
    {
        LoadSavedPolicies(initialSavedPolicies);
    }

    public void LoadSavedPolicies(IReadOnlyDictionary<string, string>? policies)
    {
        lock (gate)
        {
            savedPolicies.Clear();
            if (policies is null) return;

            foreach (KeyValuePair<string, string> kv in policies)
            {
                string key = (kv.Key ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(key)) continue;
                if (McpPolicyValues.TryParseSaved(kv.Value, out McpToolPolicy parsed))
                {
                    savedPolicies[key] = parsed;
                }
            }
        }
    }

    public static McpToolPolicy GetDefaultPolicy(bool? readOnlyHint) =>
        readOnlyHint == true ? McpToolPolicy.Ask : McpToolPolicy.Deny;

    public McpToolPolicy ResolvePolicy(string qualifiedToolName, bool? readOnlyHint)
    {
        if (string.IsNullOrWhiteSpace(qualifiedToolName))
            return McpToolPolicy.Deny;

        string key = qualifiedToolName.Trim();
        lock (gate)
        {
            if (sessionAllowed.Contains(key))
                return McpToolPolicy.AllowForSession;

            if (savedPolicies.TryGetValue(key, out McpToolPolicy saved))
                return saved;
        }

        return GetDefaultPolicy(readOnlyHint);
    }

    public void SetPolicy(string qualifiedToolName, McpToolPolicy policy)
    {
        if (string.IsNullOrWhiteSpace(qualifiedToolName))
            return;

        string key = qualifiedToolName.Trim();
        lock (gate)
        {
            if (policy == McpToolPolicy.AllowForSession)
            {
                // Session-only allow is never written to savedPolicies / settings.json.
                sessionAllowed.Add(key);
            }
            else
            {
                sessionAllowed.Remove(key);
                savedPolicies[key] = policy;
            }
        }
    }

    public Dictionary<string, string> ExportSavedPolicies()
    {
        lock (gate)
        {
            var exported = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, McpToolPolicy> kv in savedPolicies)
            {
                string? raw = McpPolicyValues.ToSavedString(kv.Value);
                if (raw is not null)
                    exported[kv.Key] = raw;
            }
            return exported;
        }
    }

    public void RemoveServerPolicies(string serverName)
    {
        if (string.IsNullOrWhiteSpace(serverName))
            return;

        string prefix = serverName.Trim() + "/";
        lock (gate)
        {
            foreach (string key in savedPolicies.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
                savedPolicies.Remove(key);

            sessionAllowed.RemoveWhere(k => k.StartsWith(prefix, StringComparison.Ordinal));
        }
    }

    public void RenameServerPolicies(string oldServerName, string newServerName)
    {
        if (string.IsNullOrWhiteSpace(oldServerName) || string.IsNullOrWhiteSpace(newServerName))
            return;
        if (string.Equals(oldServerName.Trim(), newServerName.Trim(), StringComparison.Ordinal))
            return;

        string oldPrefix = oldServerName.Trim() + "/";
        string newPrefix = newServerName.Trim() + "/";
        lock (gate)
        {
            foreach (KeyValuePair<string, McpToolPolicy> kv in savedPolicies.Where(k => k.Key.StartsWith(oldPrefix, StringComparison.Ordinal)).ToList())
            {
                savedPolicies.Remove(kv.Key);
                savedPolicies[newPrefix + kv.Key[oldPrefix.Length..]] = kv.Value;
            }

            foreach (string key in sessionAllowed.Where(k => k.StartsWith(oldPrefix, StringComparison.Ordinal)).ToList())
            {
                sessionAllowed.Remove(key);
                sessionAllowed.Add(newPrefix + key[oldPrefix.Length..]);
            }
        }
    }
}

// Coordinates interactive per-call user approval cards (C-4) with a 60-second timeout
// and immediate cancellation when the waiting conversation is cancelled (U4 §2).
internal sealed class McpToolApprovalGate
{
    public static readonly TimeSpan DefaultApprovalTimeout = TimeSpan.FromSeconds(60);

    private sealed class PendingApproval : IDisposable
    {
        public PendingApproval(McpToolApprovalRequest request)
        {
            Request = request;
        }

        public McpToolApprovalRequest Request { get; }
        public TaskCompletionSource<McpToolApprovalOutcome> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenSource CancelCts { get; } = new();

        public void Dispose() => CancelCts.Dispose();
    }

    private readonly TimeSpan approvalTimeout;
    private readonly Func<TimeSpan, CancellationToken, Task> delayAsync;
    private readonly ConcurrentDictionary<string, PendingApproval> pendingById = new(StringComparer.Ordinal);

    public McpToolApprovalGate(
        TimeSpan? approvalTimeout = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        this.approvalTimeout = approvalTimeout is { Ticks: > 0 } value ? value : DefaultApprovalTimeout;
        this.delayAsync = delayAsync ?? ((span, ct) => Task.Delay(span, ct));
    }

    public event Action<McpToolApprovalRequest>? ApprovalRequested;
    public event Action<string>? ApprovalClosed;

    public bool HasPendingApprovals => !pendingById.IsEmpty;

    public async Task<McpToolApprovalOutcome> RequestApprovalAsync(
        string conversationId,
        string personaDisplayName,
        string toolName,
        string? argumentsJson,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return McpToolApprovalOutcome.Cancelled;

        var request = new McpToolApprovalRequest(
            RequestId: Guid.NewGuid().ToString("N"),
            ConversationId: conversationId ?? string.Empty,
            PersonaDisplayName: string.IsNullOrWhiteSpace(personaDisplayName) ? "AI" : personaDisplayName.Trim(),
            ToolName: toolName ?? string.Empty,
            ArgumentsDisplay: McpToolResultFormatter.FormatArgumentsForApproval(argumentsJson));

        using var pending = new PendingApproval(request);
        pendingById[request.RequestId] = pending;
        try
        {
            ApprovalRequested?.Invoke(request);

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, pending.CancelCts.Token);
            Task delayTask = SafeDelayAsync(approvalTimeout, linkedCts.Token);
            Task finished = await Task.WhenAny(pending.Completion.Task, delayTask).ConfigureAwait(false);
            linkedCts.Cancel();

            if (finished == pending.Completion.Task)
                return await pending.Completion.Task.ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested || pending.CancelCts.IsCancellationRequested)
                return McpToolApprovalOutcome.Cancelled;

            return McpToolApprovalOutcome.TimedOut;
        }
        finally
        {
            pendingById.TryRemove(new KeyValuePair<string, PendingApproval>(request.RequestId, pending));
            ApprovalClosed?.Invoke(request.RequestId);
        }
    }

    public bool CompleteApproval(string requestId, bool allowed)
    {
        if (string.IsNullOrWhiteSpace(requestId))
            return false;

        if (pendingById.TryGetValue(requestId, out PendingApproval? pending))
        {
            return pending.Completion.TrySetResult(
                allowed ? McpToolApprovalOutcome.Allowed : McpToolApprovalOutcome.UserDenied);
        }
        return false;
    }

    public void CancelForConversation(string conversationId)
    {
        if (string.IsNullOrWhiteSpace(conversationId))
            return;

        foreach (KeyValuePair<string, PendingApproval> entry in pendingById.ToArray())
        {
            if (!string.Equals(entry.Value.Request.ConversationId, conversationId, StringComparison.Ordinal))
                continue;

            entry.Value.Completion.TrySetResult(McpToolApprovalOutcome.Cancelled);
            try { entry.Value.CancelCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    public void CancelAll()
    {
        foreach (KeyValuePair<string, PendingApproval> entry in pendingById.ToArray())
        {
            entry.Value.Completion.TrySetResult(McpToolApprovalOutcome.Cancelled);
            try { entry.Value.CancelCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task SafeDelayAsync(TimeSpan span, CancellationToken ct)
    {
        try
        {
            await delayAsync(span, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal when approval completes or is cancelled before timeout.
        }
    }
}
