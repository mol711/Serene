#nullable enable
using System.IO;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Agent Core engine (message-contract 3.3, 5.1, 5.4, 7.2, 8, 9).
// Depends only on IMessageChannel and IDialogueResponder; works identically over NamedPipeChannel and InMemoryChannel.
public sealed class AgentCoreHost : IDisposable
{
    public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(5);

    private const int MaxTrackedIntentFurniture = 32;

    private readonly IDialogueResponder responder;
    private readonly Func<long> clock;
    private readonly Func<bool> tasksEnabledProvider;
    private readonly Func<DateTimeOffset> localClock;
    private readonly Action<string> log;
    private readonly StateMirror state = new();
    private readonly SemaphoreSlim turnGate = new(1, 1);
    private readonly object sessionGate = new();
    private readonly object toolsGate = new();
    private readonly object actionStateGate = new();
    private readonly object backgroundTasksGate = new();
    private readonly HashSet<Task> activeBackgroundTasks = new();
    private readonly Dictionary<string, string> sentIntentFurniture = new(StringComparer.Ordinal);
    private readonly Queue<string> sentIntentDecisionOrder = new();
    private ActionResultPayload? pendingActionFailure;
    private string? activeTaskId;
    private readonly HashSet<string> autoTaskIds = new(StringComparer.Ordinal);
    private IReadOnlyList<ToolDescriptor> availableTools = Array.Empty<ToolDescriptor>();
    private string? activePersonaId;
    private string? activeConversationId;
    private PersonaDocument? activePersona;
    private ConversationStore? conversationStore;
    private PersonaKnowledgeBase? activeKnowledgeBase;
    private int disposed;

    public AgentCoreHost(
        IDialogueResponder? responder = null,
        Func<long>? clock = null,
        Action<string>? log = null,
        Func<bool>? tasksEnabledProvider = null,
        Func<DateTimeOffset>? localClock = null)
    {
        this.log = log ?? (_ => { });
        this.localClock = localClock ?? (() => DateTimeOffset.Now);
        this.responder = responder ?? DialogueResponderFactory.CreateFromEnvironment(log: this.log, localClock: this.localClock);
        this.clock = clock ?? UnixTime.NowMilliseconds;
        this.tasksEnabledProvider = tasksEnabledProvider ?? LlmDialogueResponder.ResolveTasksEnabledFromEnvironment;
    }

    public event Action<ActionResultPayload>? ActionResultReceived;
    public event Action<StatePayload?>? StateUpdated;
    public event Action<IReadOnlyList<ToolDescriptor>>? ToolsUpdated;
    public event Action<TaskStartedPayload>? TaskStartedReceived;
    public event Action<TaskFinishedPayload>? TaskFinishedReceived;

    public StatePayload? WorldState => state.Read();
    public string? ActivePersonaId { get { lock (sessionGate) return activePersonaId; } }
    public string? ActiveConversationId { get { lock (sessionGate) return activeConversationId; } }
    public bool HasActiveTask
    {
        get
        {
            lock (actionStateGate) return !string.IsNullOrEmpty(activeTaskId);
        }
    }
    public KbSnapshot ActiveKnowledgeBaseSnapshot
    {
        get
        {
            lock (sessionGate) return activeKnowledgeBase?.GetSnapshot() ?? KbSnapshot.Empty;
        }
    }
    public IReadOnlyList<ToolDescriptor> AvailableTools
    {
        get
        {
            lock (toolsGate) return availableTools;
        }
    }
    public ActionResultPayload? PendingActionFailure
    {
        get
        {
            lock (actionStateGate) return CopyActionResult(pendingActionFailure);
        }
    }

    // Connects with hello/hello.ack and serves messages until the channel closes or cancellation is requested.
    public async Task RunAsync(IMessageChannel channel, CancellationToken cancellationToken = default)
    {
        if (channel is null) throw new ArgumentNullException(nameof(channel));

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var modelClient = new PipeModelClient(channel, log);
        var toolClient = new PipeToolClient(channel, log: log);
        Task readLoop = channel.RunAsync(
            envelope => HandleMessageAsync(channel, modelClient, toolClient, envelope, sessionCts.Token),
            sessionCts.Token);
        try
        {
            Envelope helloReply = await channel.RequestAsync(
                MessageTypes.Hello,
                new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current },
                HelloTimeout,
                cancellationToken: sessionCts.Token).ConfigureAwait(false);

            if (helloReply.Type == MessageTypes.Error)
                throw new ContractErrorException(helloReply.ReadPayload<ErrorPayload>());
            if (helloReply.Type != MessageTypes.HelloAck)
                throw new InvalidDataException($"Expected hello.ack, received '{helloReply.Type}'.");

            HelloPayload ack = helloReply.ReadPayload<HelloPayload>();
            if (!ContractVersion.CanConnect(ack.ContractVersion))
                throw new InvalidDataException($"System Core speaks contract {ack.ContractVersion}; Agent Core speaks {ContractVersion.Current}.");

            log($"Connected to System Core (contract {ack.ContractVersion}).");
            await readLoop.ConfigureAwait(false);
        }
        catch
        {
            sessionCts.Cancel();
            await channel.DisposeAsync().ConfigureAwait(false);
            try { await readLoop.ConfigureAwait(false); } catch { }
            throw;
        }
        finally
        {
            sessionCts.Cancel();
            await WaitForBackgroundTasksAsync().ConfigureAwait(false);
        }
    }

    private async Task HandleMessageAsync(IMessageChannel channel, IModelClient modelClient, IToolClient toolClient, Envelope message, CancellationToken cancellationToken)
    {
        switch (message.Type)
        {
            case MessageTypes.SessionStart:
                await HandleSessionStartAsync(channel, message, cancellationToken).ConfigureAwait(false);
                break;
            case MessageTypes.DialogueUserMessage:
                await HandleUserMessageAsync(channel, modelClient, toolClient, message, cancellationToken).ConfigureAwait(false);
                break;
            case MessageTypes.ToolsChanged:
                HandleToolsChanged(message.ReadPayload<ToolsChangedPayload>());
                break;
            case MessageTypes.StateSnapshot:
                state.ApplySnapshot(message.Seq, message.ReadPayload<StatePayload>());
                StateUpdated?.Invoke(state.Read());
                break;
            case MessageTypes.StateChanged:
                if (state.ApplyChange(message.Seq, message.ReadPayload<StatePayload>()))
                    StateUpdated?.Invoke(state.Read());
                else
                    log($"Dropped stale state.changed #{message.Seq}.");
                break;
            case MessageTypes.ActionResult:
                ActionResultPayload result = message.ReadPayload<ActionResultPayload>();
                log($"action.result decision={result.DecisionId} status={result.Status} reason={result.Reason ?? "-"} furniture={result.FurnitureId ?? "-"}");
                RecordActionResult(result);
                ActionResultReceived?.Invoke(result);
                break;
            case MessageTypes.TaskStarted:
                HandleTaskStarted(message.ReadPayload<TaskStartedPayload>());
                break;
            case MessageTypes.TaskFinished:
                HandleTaskFinished(channel, message, cancellationToken);
                break;
            case MessageTypes.Error:
                ErrorPayload error = message.ReadPayload<ErrorPayload>();
                log($"System Core reported {error.Code}: {error.Message}");
                break;
            default:
                await channel.SendErrorAsync(ErrorCodes.InvalidMessage,
                    $"Agent Core does not accept '{message.Type}'.", message.Id, cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private async Task HandleSessionStartAsync(IMessageChannel channel, Envelope message, CancellationToken cancellationToken)
    {
        SessionStartPayload payload = message.ReadPayload<SessionStartPayload>();
        if (string.IsNullOrWhiteSpace(payload.PersonaId) ||
            string.IsNullOrWhiteSpace(payload.MemoryPath) ||
            string.IsNullOrWhiteSpace(payload.ConversationId))
        {
            await channel.SendErrorAsync(ErrorCodes.InvalidMessage,
                "session.start requires personaId, memoryPath and conversationId.", message.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        string memoryRoot;
        ConversationStore store;
        PersonaDocument? persona;
        PersonaKnowledgeBase kb;
        try
        {
            memoryRoot = MemoryPathGuard.NormalizeRoot(payload.MemoryPath);
            Directory.CreateDirectory(memoryRoot);
            store = new ConversationStore(memoryRoot, payload.PersonaId, log);
            persona = PersonaDocument.TryLoad(memoryRoot, log);
            kb = PersonaKnowledgeBase.Load(memoryRoot, localClock, log);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            await channel.SendErrorAsync(ErrorCodes.InvalidMessage,
                $"session.start failed to prepare memoryPath ({ex.GetType().Name}).", message.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        string startedPersonaId;
        string startedConversationId;
        bool switchingSession;
        lock (sessionGate)
        {
            switchingSession = conversationStore is not null;
            activePersonaId = payload.PersonaId;
            activeConversationId = payload.ConversationId;
            activePersona = persona;
            conversationStore = store;
            activeKnowledgeBase = kb;
            startedPersonaId = activePersonaId;
            startedConversationId = activeConversationId;
        }
        if (switchingSession)
        {
            lock (actionStateGate)
            {
                pendingActionFailure = null;
                activeTaskId = null;
                autoTaskIds.Clear();
                sentIntentFurniture.Clear();
                sentIntentDecisionOrder.Clear();
            }
        }

        log($"Session started: persona={startedPersonaId} conversation={startedConversationId} history={store.Count}");
        await channel.RespondAsync(message, MessageTypes.SessionStartAck,
            new SessionStartAckPayload { PersonaId = startedPersonaId }, cancellationToken).ConfigureAwait(false);
    }

    private void HandleToolsChanged(ToolsChangedPayload payload)
    {
        List<ToolDescriptor> next = payload?.Tools is { Count: > 0 }
            ? payload.Tools
                .Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Name))
                .Select(t => new ToolDescriptor
                {
                    Name = t.Name,
                    Description = t.Description,
                    InputSchema = t.InputSchema is not null ? (Newtonsoft.Json.Linq.JObject)t.InputSchema.DeepClone() : null
                })
                .ToList()
            : new List<ToolDescriptor>();

        lock (toolsGate)
        {
            availableTools = next;
        }
        log($"tools.changed received ({next.Count} tools).");
        ToolsUpdated?.Invoke(next);
    }

    private async Task HandleUserMessageAsync(IMessageChannel channel, IModelClient modelClient, IToolClient toolClient, Envelope message, CancellationToken cancellationToken)
    {
        string? personaId;
        PersonaDocument? persona;
        ConversationStore? store;
        PersonaKnowledgeBase? kb;
        lock (sessionGate)
        {
            personaId = activePersonaId;
            persona = activePersona;
            store = conversationStore;
            kb = activeKnowledgeBase;
        }

        if (store is null || string.IsNullOrEmpty(personaId))
        {
            await channel.SendErrorAsync(ErrorCodes.InvalidMessage,
                "Send session.start before dialogue.user_message.", message.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        DialogueUserMessagePayload payload = message.ReadPayload<DialogueUserMessagePayload>();
        if (string.IsNullOrWhiteSpace(payload.ConversationId) || string.IsNullOrWhiteSpace(payload.Text))
        {
            await channel.SendErrorAsync(ErrorCodes.InvalidMessage,
                "dialogue.user_message requires conversationId and non-empty text.", message.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        // message-contract 7.2 step 3: if this message id was already saved, replay the saved reply without regenerating.
        if (store.TryGetReply(message.Id, out DialogueReplyPayload? savedReply) && savedReply is not null)
        {
            log($"Replaying saved reply for resent message {message.Id}.");
            await channel.RespondAsync(message, MessageTypes.DialogueReply, savedReply, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Offload turn execution so the channel read loop stays free to receive model.generate.result, tool.result and state updates.
        TrackBackgroundTask(ProcessUserMessageAsync(channel, modelClient, toolClient, message, payload, personaId, persona, store, kb, cancellationToken));
    }

    private async Task ProcessUserMessageAsync(
        IMessageChannel channel,
        IModelClient modelClient,
        IToolClient toolClient,
        Envelope message,
        DialogueUserMessagePayload payload,
        string personaId,
        PersonaDocument? persona,
        ConversationStore store,
        PersonaKnowledgeBase? kb,
        CancellationToken cancellationToken)
    {
        bool acquired = false;
        try
        {
            await turnGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;

            if (store.TryGetReply(message.Id, out DialogueReplyPayload? savedReply) && savedReply is not null)
            {
                log($"Replaying saved reply for resent message {message.Id}.");
                await channel.RespondAsync(message, MessageTypes.DialogueReply, savedReply, cancellationToken).ConfigureAwait(false);
                return;
            }

            IReadOnlyList<ToolDescriptor> toolsSnapshot;
            lock (toolsGate) toolsSnapshot = availableTools;

            ActionResultPayload? lastActionFailure;
            lock (actionStateGate) lastActionFailure = pendingActionFailure;

            bool tasksEnabled = tasksEnabledProvider();
            bool isTaskRunning = HasActiveTask;

            var request = new DialogueRequest(
                personaId,
                persona,
                payload.ConversationId,
                payload.Text,
                state.Read(),
                store.GetHistory(payload.ConversationId),
                modelClient,
                message.CorrelationId,
                toolsSnapshot,
                toolClient,
                CopyActionResult(lastActionFailure),
                TasksEnabled: tasksEnabled,
                IsTaskRunning: isTaskRunning,
                KnowledgeBase: kb?.GetSnapshot());

            DialogueDecision decision;
            try
            {
                decision = await responder.RespondAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (ModelGenerationException ex)
            {
                string code = ModelErrorCodes.IsKnown(ex.Error.Code) ? ex.Error.Code : ModelErrorCodes.ProviderError;
                string detail = string.IsNullOrWhiteSpace(ex.Error.Message) ? code : ex.Error.Message;
                log($"model.generate failed for {message.Id}: code={code} providerCode={ex.Error.ProviderCode ?? "-"}");
                await channel.SendErrorAsync(code, detail, message.Id, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // T1 §3: Never start a second task while one is already running; tell the user instead.
            ActionIntent? effectiveIntent = decision.Intent;
            string effectiveReplyText = decision.ReplyText;
            if (effectiveIntent is not null && string.Equals(effectiveIntent.Name, IntentNames.DelegateTask, StringComparison.Ordinal))
            {
                if (HasActiveTask)
                {
                    log("Suppressed second delegate_task while a task is already running.");
                    effectiveIntent = null;
                    if (!effectiveReplyText.Contains("作業中", StringComparison.Ordinal))
                        effectiveReplyText = "今は別の作業中です。終わってからもう一度頼んでください。";
                }
                else if (!tasksEnabled)
                {
                    log("Suppressed delegate_task because tasks are disabled.");
                    effectiveIntent = null;
                }
            }

            // S3: Last action failure is shown only for the next single reply once a reply is produced.
            if (lastActionFailure is not null)
            {
                lock (actionStateGate)
                {
                    if (ReferenceEquals(pendingActionFailure, lastActionFailure))
                        pendingActionFailure = null;
                }
            }

            var reply = new DialogueReplyPayload
            {
                ConversationId = payload.ConversationId,
                Text = effectiveReplyText,
                Emotion = decision.Emotion
            };

            // Atomically persist before replying so a reconnect resend finds the saved reply (message-contract 5.4, 7.2).
            store.SaveTurn(message.Id, payload.ConversationId, payload.Text, reply, clock());
            if (kb is not null && decision.KbUpdates is { Count: > 0 })
            {
                // A KB failure must never block the reply that is already saved.
                try
                {
                    kb.ApplyUpdates(decision.KbUpdates, message.Id, payload.Text);
                }
                catch (Exception ex)
                {
                    log($"Failed to apply kbUpdates: {ex.GetType().Name}: {ex.Message}");
                }
            }
            await channel.RespondAsync(message, MessageTypes.DialogueReply, reply, cancellationToken).ConfigureAwait(false);

            if (effectiveIntent is not null)
            {
                var intentPayload = new ActionIntentPayload
                {
                    DecisionId = Envelope.NewId(),
                    ExpiresAt = clock() + ActionIntentPayload.DefaultLifetimeMs,
                    Intent = effectiveIntent
                };
                TrackSentIntentFurniture(intentPayload.DecisionId, effectiveIntent.FurnitureId);
                await channel.SendAsync(MessageKind.Command, MessageTypes.ActionIntent, intentPayload,
                    message.CorrelationId, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
                log($"Turn {message.Id} stopped: {ex.Message}");
        }
        catch (Exception ex)
        {
            log($"Unexpected error handling {message.Id}: {ex.GetType().Name}");
            try
            {
                await channel.SendErrorAsync(ModelErrorCodes.ProviderError,
                    "Unexpected error while generating reply.", message.Id, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception sendEx) when (sendEx is IOException or ObjectDisposedException or OperationCanceledException) { }
        }
        finally
        {
            if (acquired) turnGate.Release();
        }
    }

    private void HandleTaskStarted(TaskStartedPayload payload)
    {
        if (payload is null) return;
        lock (actionStateGate)
        {
            string taskId = string.IsNullOrWhiteSpace(payload.TaskId) ? "active" : payload.TaskId.Trim();
            activeTaskId = taskId;
            if (string.IsNullOrWhiteSpace(payload.DecisionId))
                autoTaskIds.Add(taskId);
        }
        log($"task.started taskId={payload.TaskId ?? "-"} decisionId={payload.DecisionId ?? "-"}");
        TaskStartedReceived?.Invoke(payload);
    }

    private void HandleTaskFinished(
        IMessageChannel channel,
        Envelope message,
        CancellationToken cancellationToken)
    {
        TaskFinishedPayload payload = message.ReadPayload<TaskFinishedPayload>();
        bool isAuto;
        lock (actionStateGate)
        {
            string? trimmedId = string.IsNullOrWhiteSpace(payload.TaskId) ? null : payload.TaskId.Trim();
            if (trimmedId is null || string.Equals(activeTaskId, trimmedId, StringComparison.Ordinal))
                activeTaskId = null;
            bool trackedAuto = trimmedId is not null && autoTaskIds.Remove(trimmedId);
            isAuto = trackedAuto || string.Equals(payload.Search?.Origin, SearchOrigins.Auto, StringComparison.Ordinal);
        }
        log($"task.finished taskId={payload.TaskId ?? "-"} status={payload.Status ?? "-"} reason={payload.Reason ?? "-"}");
        TaskFinishedReceived?.Invoke(payload);

        string? personaId;
        string? conversationId;
        ConversationStore? store;
        PersonaKnowledgeBase? kb;
        lock (sessionGate)
        {
            personaId = activePersonaId;
            conversationId = activeConversationId;
            store = conversationStore;
            kb = activeKnowledgeBase;
        }
        if (store is null || string.IsNullOrEmpty(personaId) || string.IsNullOrEmpty(conversationId))
            return;

        TrackBackgroundTask(ProcessTaskFinishedAsync(channel, message, payload, conversationId, store, kb, isAuto, cancellationToken));
    }

    private async Task ProcessTaskFinishedAsync(
        IMessageChannel channel,
        Envelope message,
        TaskFinishedPayload payload,
        string conversationId,
        ConversationStore store,
        PersonaKnowledgeBase? kb,
        bool isAuto,
        CancellationToken cancellationToken)
    {
        bool acquired = false;
        try
        {
            await turnGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;

            if (kb is not null &&
                string.Equals(payload.Status, TaskFinishedStatus.Completed, StringComparison.Ordinal) &&
                payload.Search is not null)
            {
                try
                {
                    string? noteId = kb.ApplySearchResult(payload.Search);
                    if (noteId is not null)
                        log($"Saved web search story note '{noteId}' to KB.");
                }
                catch (Exception ex)
                {
                    log($"Failed to save web search result to KB: {ex.GetType().Name}: {ex.Message}");
                }
            }

            // message-contract 5.11: auto idle collection writes to KB without sending a report reply.
            if (isAuto)
                return;

            TaskReportMessage report = TaskReportFormatter.Build(payload);
            var reply = new DialogueReplyPayload
            {
                ConversationId = conversationId,
                Text = report.Text,
                Emotion = report.Emotion
            };

            // Persist the task report as an assistant turn so follow-up questions have the report in memory.
            store.SaveAssistantMessage(message.Id, conversationId, reply, clock());
            await channel.RespondAsync(message, MessageTypes.DialogueReply, reply, cancellationToken).ConfigureAwait(false);

            // Emit only the facial expression derived from the task status; never parse result text for intents.
            var expressIntent = new ActionIntentPayload
            {
                DecisionId = Envelope.NewId(),
                ExpiresAt = clock() + ActionIntentPayload.DefaultLifetimeMs,
                Intent = new ActionIntent
                {
                    Name = IntentNames.Express,
                    Expression = report.Expression
                }
            };
            await channel.SendAsync(MessageKind.Command, MessageTypes.ActionIntent, expressIntent,
                message.CorrelationId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
                log($"Task report {message.Id} stopped: {ex.Message}");
        }
        catch (Exception ex)
        {
            log($"Unexpected error reporting task.finished {message.Id}: {ex.GetType().Name}");
        }
        finally
        {
            if (acquired) turnGate.Release();
        }
    }

    private void TrackSentIntentFurniture(string? decisionId, string? furnitureId)
    {
        if (string.IsNullOrWhiteSpace(decisionId) || string.IsNullOrWhiteSpace(furnitureId))
            return;
        lock (actionStateGate)
        {
            string trimmedId = decisionId.Trim();
            sentIntentFurniture[trimmedId] = furnitureId.Trim();
            sentIntentDecisionOrder.Enqueue(trimmedId);
            while (sentIntentDecisionOrder.Count > MaxTrackedIntentFurniture)
            {
                string oldest = sentIntentDecisionOrder.Dequeue();
                sentIntentFurniture.Remove(oldest);
            }
        }
    }

    private void RecordActionResult(ActionResultPayload result)
    {
        if (result is null) return;
        lock (actionStateGate)
        {
            string? trackedFurnitureId = null;
            if (!string.IsNullOrWhiteSpace(result.DecisionId))
                sentIntentFurniture.TryGetValue(result.DecisionId.Trim(), out trackedFurnitureId);

            if (string.Equals(result.Status, ResultStatus.Failed, StringComparison.Ordinal) ||
                string.Equals(result.Status, ResultStatus.Rejected, StringComparison.Ordinal))
            {
                string? furnitureId = !string.IsNullOrWhiteSpace(result.FurnitureId)
                    ? result.FurnitureId.Trim()
                    : trackedFurnitureId;
                pendingActionFailure = new ActionResultPayload
                {
                    DecisionId = result.DecisionId,
                    Status = result.Status,
                    Reason = result.Reason,
                    FurnitureId = furnitureId
                };
            }
            else if (string.Equals(result.Status, ResultStatus.Completed, StringComparison.Ordinal))
            {
                pendingActionFailure = null;
            }

            if (ResultStatus.IsFinal(result.Status) && !string.IsNullOrWhiteSpace(result.DecisionId))
                sentIntentFurniture.Remove(result.DecisionId.Trim());
        }
    }

    private void TrackBackgroundTask(Task task)
    {
        lock (backgroundTasksGate)
            activeBackgroundTasks.Add(task);
        _ = task.ContinueWith(t =>
        {
            lock (backgroundTasksGate)
                activeBackgroundTasks.Remove(t);
            _ = t.Exception;
        }, TaskScheduler.Default);
    }

    private async Task WaitForBackgroundTasksAsync()
    {
        Task[] snapshot;
        lock (backgroundTasksGate)
            snapshot = activeBackgroundTasks.ToArray();
        if (snapshot.Length == 0) return;
        try { await Task.WhenAll(snapshot).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        turnGate.Dispose();
    }

    private static ActionResultPayload? CopyActionResult(ActionResultPayload? value) =>
        value is null
            ? null
            : new ActionResultPayload
            {
                DecisionId = value.DecisionId,
                Status = value.Status,
                Reason = value.Reason,
                FurnitureId = value.FurnitureId
            };
}
