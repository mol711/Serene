#nullable enable
using System.Collections.Concurrent;
using Serene.Agent.Core;
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal sealed record AgentTaskApprovalCardRequest(
    string RequestId,
    string PersonaDisplayName,
    string Summary,
    string WorkspacePath,
    string Kind = TaskKinds.Task,
    string? Query = null);

internal sealed record AgentTaskStatusSnapshot(
    bool IsVisible,
    bool IsRunning,
    string? TaskId,
    string Message,
    DateTimeOffset? StartedAt,
    string? FinalStatus);

internal enum AgentTaskDelegationState
{
    Rejected,
    Finished
}

internal sealed record AgentTaskDelegationResult(
    AgentTaskDelegationState State,
    string? RejectReason = null,
    AgentTaskRunResult? RunResult = null)
{
    public static AgentTaskDelegationResult Rejected(string reason) =>
        new(AgentTaskDelegationState.Rejected, RejectReason: reason);

    public static AgentTaskDelegationResult Finished(AgentTaskRunResult runResult) =>
        new(AgentTaskDelegationState.Finished, RunResult: runResult);
}

// System Core seam consumed by AgentCoordinator so Pipe A stays decoupled from ACP/process execution.
internal interface IAgentTaskHost
{
    bool IsTasksEnabled { get; }
    bool IsTaskBusy { get; }

    event Action<AgentTaskApprovalCardRequest>? TaskApprovalRequested;
    event Action<string>? TaskApprovalClosed;
    event Action<AgentTaskStatusSnapshot>? TaskStatusChanged;

    bool CompleteTaskApproval(string requestId, bool approved);
    void CancelActiveTask();
    void Shutdown(TimeSpan waitTimeout);

    Task<AgentTaskDelegationResult> ExecuteDelegatedTaskAsync(
        string decisionId,
        string summary,
        string personaDisplayName,
        Func<TaskStartedPayload, Task> onApprovedAndStartingAsync,
        CancellationToken cancellationToken,
        PersonaDocument? persona = null,
        string kind = TaskKinds.Task,
        string? query = null);

    Task<AgentTaskDelegationResult> TryExecuteAutoSearchAsync(
        string query,
        Func<TaskStartedPayload, Task> onStartingAsync,
        CancellationToken cancellationToken);
}

// Coordinates single-task concurrency, U4-style 60s user approval (reusing McpToolApprovalGate),
// status bar updates, user cancellation, and clean shutdown (T1 §2, §4).
internal sealed class AgentTaskManager : IAgentTaskHost, IDisposable
{
    private readonly AgentTaskRunner runner;
    private readonly Func<TaskSettings> taskSettingsProvider;
    private readonly Func<ChatStrings> stringsProvider;
    private readonly McpToolApprovalGate approvalGate;
    private readonly Action<string> log;
    private readonly ConcurrentDictionary<string, (string Summary, string WorkspacePath, string Kind, string? Query)> pendingMetadataByDecision = new(StringComparer.Ordinal);
    private readonly object activeGate = new();
    private CancellationTokenSource? activeTaskCts;
    private Task? activeRunTask;
    private int busyFlag;
    private int disposed;

    public AgentTaskManager(
        AgentTaskRunner runner,
        Func<TaskSettings> taskSettingsProvider,
        Func<ChatStrings>? stringsProvider = null,
        McpToolApprovalGate? approvalGate = null,
        Action<string>? log = null)
    {
        this.runner = runner ?? throw new ArgumentNullException(nameof(runner));
        this.taskSettingsProvider = taskSettingsProvider ?? throw new ArgumentNullException(nameof(taskSettingsProvider));
        this.stringsProvider = stringsProvider ?? (() => ChatStrings.Default);
        this.approvalGate = approvalGate ?? new McpToolApprovalGate();
        this.log = log ?? (_ => { });

        this.approvalGate.ApprovalRequested += OnGateApprovalRequested;
        this.approvalGate.ApprovalClosed += OnGateApprovalClosed;
    }

    public bool IsTasksEnabled => taskSettingsProvider().Enabled;
    public bool IsTaskBusy => Volatile.Read(ref busyFlag) != 0;

    public event Action<AgentTaskApprovalCardRequest>? TaskApprovalRequested;
    public event Action<string>? TaskApprovalClosed;
    public event Action<AgentTaskStatusSnapshot>? TaskStatusChanged;

    public bool CompleteTaskApproval(string requestId, bool approved) =>
        approvalGate.CompleteApproval(requestId, approved);

    public void CancelActiveTask()
    {
        approvalGate.CancelAll();
        CancellationTokenSource? cts;
        lock (activeGate) cts = activeTaskCts;
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    public async Task<AgentTaskDelegationResult> ExecuteDelegatedTaskAsync(
        string decisionId,
        string summary,
        string personaDisplayName,
        Func<TaskStartedPayload, Task> onApprovedAndStartingAsync,
        CancellationToken cancellationToken,
        PersonaDocument? persona = null,
        string kind = TaskKinds.Task,
        string? query = null)
    {
        if (Volatile.Read(ref disposed) != 0)
            return AgentTaskDelegationResult.Rejected(ResultReasons.Disabled);

        if (!IsTasksEnabled)
            return AgentTaskDelegationResult.Rejected(ResultReasons.Disabled);

        if (Interlocked.CompareExchange(ref busyFlag, 1, 0) != 0)
            return AgentTaskDelegationResult.Rejected(ResultReasons.BusyTask);

        try
        {
            string normalizedKind = string.IsNullOrWhiteSpace(kind) ? TaskKinds.Task : kind.Trim();
            bool isSearch = string.Equals(normalizedKind, TaskKinds.Search, StringComparison.Ordinal);
            string workspacePath = isSearch
                ? runner.ResolveCurrentSearchWorkspacePath()
                : runner.ResolveCurrentWorkspacePath();
            string cleanSummary = (summary ?? string.Empty).Trim();
            string? cleanQuery = isSearch ? WebSearchResultParser.NormalizeQuery(query) : null;
            pendingMetadataByDecision[decisionId] = (cleanSummary, workspacePath, normalizedKind, cleanQuery);

            McpToolApprovalOutcome outcome;
            try
            {
                outcome = await approvalGate.RequestApprovalAsync(
                    conversationId: decisionId,
                    personaDisplayName: personaDisplayName,
                    toolName: "delegate_task",
                    argumentsJson: null,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                pendingMetadataByDecision.TryRemove(decisionId, out _);
            }

            if (outcome != McpToolApprovalOutcome.Allowed)
            {
                log($"Task decision={decisionId} was not approved ({outcome}).");
                return AgentTaskDelegationResult.Rejected(ResultReasons.Denied);
            }

            string taskId = Envelope.NewId();
            DateTimeOffset startedAt = DateTimeOffset.UtcNow;
            var startedPayload = new TaskStartedPayload
            {
                TaskId = taskId,
                DecisionId = decisionId,
                Summary = cleanSummary
            };

            using var taskCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task<AgentTaskRunResult> runTask;
            lock (activeGate)
            {
                if (Volatile.Read(ref disposed) != 0)
                    return AgentTaskDelegationResult.Rejected(ResultReasons.Denied);
                activeTaskCts = taskCts;
            }

            try
            {
                await onApprovedAndStartingAsync(startedPayload).ConfigureAwait(false);

                ChatStrings strings = stringsProvider();
                TaskStatusChanged?.Invoke(new AgentTaskStatusSnapshot(
                    IsVisible: true,
                    IsRunning: true,
                    TaskId: taskId,
                    Message: strings.TaskProgressPreparing,
                    StartedAt: startedAt,
                    FinalStatus: null));

                runTask = runner.RunAsync(taskId, cleanSummary, taskCts.Token, progress =>
                {
                    TaskStatusChanged?.Invoke(new AgentTaskStatusSnapshot(
                        IsVisible: true,
                        IsRunning: true,
                        TaskId: taskId,
                        Message: progress,
                        StartedAt: startedAt,
                        FinalStatus: null));
                }, persona, kind: normalizedKind, query: cleanQuery, origin: SearchOrigins.User);

                lock (activeGate) activeRunTask = runTask;
                AgentTaskRunResult result = await runTask.ConfigureAwait(false);

                string finalMessage = FormatFinalStatusMessage(result.Status, result.Reason, stringsProvider());
                TaskStatusChanged?.Invoke(new AgentTaskStatusSnapshot(
                    IsVisible: true,
                    IsRunning: false,
                    TaskId: taskId,
                    Message: finalMessage,
                    StartedAt: startedAt,
                    FinalStatus: result.Status));

                return AgentTaskDelegationResult.Finished(result);
            }
            finally
            {
                lock (activeGate)
                {
                    if (ReferenceEquals(activeTaskCts, taskCts))
                        activeTaskCts = null;
                    activeRunTask = null;
                }
            }
        }
        finally
        {
            Volatile.Write(ref busyFlag, 0);
        }
    }

    // Runs an autonomous idle search without showing an approval card (K2 Part 2, message-contract §5.11).
    public async Task<AgentTaskDelegationResult> TryExecuteAutoSearchAsync(
        string query,
        Func<TaskStartedPayload, Task> onStartingAsync,
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0)
            return AgentTaskDelegationResult.Rejected(ResultReasons.Disabled);

        if (!taskSettingsProvider().IdleSearchEnabled)
            return AgentTaskDelegationResult.Rejected(ResultReasons.Disabled);

        string cleanQuery = WebSearchResultParser.NormalizeQuery(query);
        if (cleanQuery.Length == 0 || cleanQuery.Length > WebSearchResultParser.MaxQueryLength)
            return AgentTaskDelegationResult.Rejected(ResultReasons.UnknownIntent);

        if (Interlocked.CompareExchange(ref busyFlag, 1, 0) != 0)
            return AgentTaskDelegationResult.Rejected(ResultReasons.BusyTask);

        try
        {
            string taskId = Envelope.NewId();
            var startedPayload = new TaskStartedPayload
            {
                TaskId = taskId,
                DecisionId = null,
                Summary = cleanQuery
            };

            using var taskCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task<AgentTaskRunResult> runTask;
            lock (activeGate)
            {
                if (Volatile.Read(ref disposed) != 0)
                    return AgentTaskDelegationResult.Rejected(ResultReasons.Disabled);
                activeTaskCts = taskCts;
            }

            try
            {
                await onStartingAsync(startedPayload).ConfigureAwait(false);
                runTask = runner.RunAsync(
                    taskId,
                    cleanQuery,
                    taskCts.Token,
                    onProgress: null,
                    persona: null,
                    kind: TaskKinds.Search,
                    query: cleanQuery,
                    origin: SearchOrigins.Auto);

                lock (activeGate) activeRunTask = runTask;
                AgentTaskRunResult result = await runTask.ConfigureAwait(false);
                return AgentTaskDelegationResult.Finished(result);
            }
            finally
            {
                lock (activeGate)
                {
                    if (ReferenceEquals(activeTaskCts, taskCts))
                        activeTaskCts = null;
                    activeRunTask = null;
                }
            }
        }
        finally
        {
            Volatile.Write(ref busyFlag, 0);
        }
    }

    public void Shutdown(TimeSpan waitTimeout)
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        CancelActiveTask();
        Task? running;
        lock (activeGate) running = activeRunTask;
        if (running is not null)
        {
            try { running.Wait(waitTimeout); }
            catch (AggregateException) { }
        }
        approvalGate.ApprovalRequested -= OnGateApprovalRequested;
        approvalGate.ApprovalClosed -= OnGateApprovalClosed;
    }

    public void Dispose() => Shutdown(TimeSpan.FromSeconds(3));

    private void OnGateApprovalRequested(McpToolApprovalRequest raw)
    {
        (string summary, string workspace, string kind, string? query) = pendingMetadataByDecision.TryGetValue(raw.ConversationId, out var meta)
            ? meta
            : (string.Empty, runner.ResolveCurrentWorkspacePath(), TaskKinds.Task, null);
        var card = new AgentTaskApprovalCardRequest(raw.RequestId, raw.PersonaDisplayName, summary, workspace, kind, query);
        TaskApprovalRequested?.Invoke(card);
    }

    private void OnGateApprovalClosed(string requestId)
    {
        TaskApprovalClosed?.Invoke(requestId);
    }

    internal static string FormatFinalStatusMessage(string status, string? reason, ChatStrings strings) => status switch
    {
        TaskFinishedStatus.Completed => strings.TaskStatusCompleted,
        TaskFinishedStatus.Cancelled => strings.TaskStatusCancelled,
        TaskFinishedStatus.Timeout => strings.TaskStatusTimeout,
        TaskFinishedStatus.Failed when string.Equals(reason, TaskFailureReasons.CliNotFound, StringComparison.Ordinal) =>
            strings.TaskErrorCliNotFound,
        TaskFinishedStatus.Failed when string.Equals(reason, TaskFailureReasons.NotLoggedIn, StringComparison.Ordinal) =>
            strings.TaskErrorNotLoggedIn,
        TaskFinishedStatus.Failed when string.Equals(reason, TaskFailureReasons.GateUnavailable, StringComparison.Ordinal) =>
            strings.TaskErrorGateUnavailable,
        TaskFinishedStatus.Failed when string.Equals(reason, TaskFailureReasons.InvalidSearchResult, StringComparison.Ordinal) =>
            strings.TaskErrorInvalidSearchResult,
        _ => strings.TaskStatusFailed
    };
}
