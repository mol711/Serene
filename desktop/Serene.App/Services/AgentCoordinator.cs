#nullable enable
using System.Collections.Concurrent;
using System.IO;
using Serene.Agent.Core;
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal enum AgentSessionStatus
{
    Starting,
    Ready,
    Reconnecting,
    VersionMismatch,
    Failed,
    Stopped
}

// System Core's Pipe A protocol coordinator (message-contract 3.3, 5.1, 5.4, 6.4, 6.5, 7.1, 7.2, 8).
// Works identically over NamedPipeChannel and InMemoryChannel.
internal sealed class AgentCoordinator : IDisposable
{
    public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan SessionStartTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DialogueTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan TaskReportStandUpTimeout = TimeSpan.FromSeconds(10);

    private sealed class PendingTaskReport
    {
        public PendingTaskReport(string conversationId, string personaId)
        {
            ConversationId = conversationId;
            PersonaId = personaId;
        }

        public string ConversationId { get; }
        public string PersonaId { get; }
        public TaskCompletionSource<bool> Displayed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class PendingDialogue
    {
        private readonly object toolGate = new();
        private int activeToolCalls;
        private TaskCompletionSource<bool> toolIdleTcs = CreateCompletedTcs();

        public PendingDialogue(Envelope originalEnvelope, string conversationId, string text, long sentAt)
        {
            OriginalEnvelope = originalEnvelope;
            ConversationId = conversationId;
            Text = text;
            SentAt = sentAt;
        }

        public Envelope OriginalEnvelope { get; }
        public string MessageId => OriginalEnvelope.Id;
        public string ConversationId { get; }
        public string Text { get; }
        public long SentAt { get; }
        public int Resent;
        public TaskCompletionSource<DialogueReplyPayload> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsToolCallActive
        {
            get { lock (toolGate) return activeToolCalls > 0; }
        }

        public void BeginToolCall()
        {
            lock (toolGate)
            {
                activeToolCalls++;
                if (activeToolCalls == 1 && toolIdleTcs.Task.IsCompleted)
                    toolIdleTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public void EndToolCall()
        {
            TaskCompletionSource<bool>? toComplete = null;
            lock (toolGate)
            {
                if (activeToolCalls > 0) activeToolCalls--;
                if (activeToolCalls == 0) toComplete = toolIdleTcs;
            }
            toComplete?.TrySetResult(true);
        }

        public Task WaitForToolIdleAsync()
        {
            lock (toolGate) return toolIdleTcs.Task;
        }

        private static TaskCompletionSource<bool> CreateCompletedTcs()
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            tcs.TrySetResult(true);
            return tcs;
        }
    }

    private sealed class TrackedCommand
    {
        private const int StatePending = 0;
        private const int StateAccepted = 1;
        private const int StateTerminal = 2;

        private int state;

        public TrackedCommand(string decisionId, string? correlationId)
        {
            DecisionId = decisionId;
            CorrelationId = correlationId;
        }

        public string DecisionId { get; }
        public string? CorrelationId { get; }

        // Allows accepted to be forwarded at most once, and never after a terminal result.
        public bool TryClaimAccepted() =>
            Interlocked.CompareExchange(ref state, StateAccepted, StatePending) == StatePending;

        // Allows a terminal result (completed / cancelled / failed) to be forwarded at most once.
        public bool TryClaimTerminal() =>
            Interlocked.Exchange(ref state, StateTerminal) != StateTerminal;
    }

    private sealed class ProviderLease
    {
        private readonly object gate = new();
        private readonly bool ownsProvider;
        private int activeCount;
        private bool retired;
        private bool disposed;

        public ProviderLease(IModelProvider provider, bool ownsProvider)
        {
            Provider = provider;
            this.ownsProvider = ownsProvider;
        }

        public IModelProvider Provider { get; }

        public bool TryAcquire()
        {
            lock (gate)
            {
                if (retired) return false;
                activeCount++;
                return true;
            }
        }

        public void Release()
        {
            bool shouldDispose = false;
            lock (gate)
            {
                activeCount--;
                if (activeCount == 0 && retired && !disposed)
                {
                    disposed = true;
                    shouldDispose = ownsProvider;
                }
            }
            if (shouldDispose)
                Provider.Dispose();
        }

        public void Retire()
        {
            bool shouldDispose = false;
            lock (gate)
            {
                retired = true;
                if (activeCount == 0 && !disposed)
                {
                    disposed = true;
                    shouldDispose = ownsProvider;
                }
            }
            if (shouldDispose)
                Provider.Dispose();
        }
    }

    private readonly IRuntimeCommandBridge runtimeBridge;
    private readonly PermissionManager permissionManager;
    private readonly PersonaStore personaStore;
    private PersonaResolver personaResolver;
    private readonly IMcpToolHost? mcpToolHost;
    private readonly IAgentTaskHost? agentTaskHost;
    private readonly Func<string, string>? personaDisplayNameResolver;
    private readonly object providerGate = new();
    private ProviderLease activeProviderLease;
    private ProviderLease? pendingProviderLease;
    private readonly string defaultPersonaId;
    private readonly string defaultConversationId;
    private readonly Func<long> clock;
    private readonly Action<string> log;
    private readonly TimeSpan taskReportStandUpTimeout;
    private readonly CancellationTokenSource disposeCts = new();
    private readonly ConcurrentDictionary<string, PendingDialogue> pendingDialogues = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PendingTaskReport> pendingTaskReports = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TrackedCommand> activeCommands = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> activeModelRequests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string ConversationId, CancellationTokenSource Cts)> activeToolRequests = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim stateRelayGate = new(1, 1);
    private readonly SemaphoreSlim toolsRelayGate = new(1, 1);
    private readonly object personaGate = new();
    private int activeToolCallCount;
    private string activePersonaId;
    private string? pendingTargetPersonaId;
    private bool personaReloadRequested;
    private Task? activeSwitchTask;
    private int activeDialogueCount;
    private CancellationToken activeSessionToken;
    private IMessageChannel? activeChannel;
    private int disposed;

    public AgentCoordinator(
        IRuntimeCommandBridge runtimeBridge,
        PermissionManager permissionManager,
        PersonaStore personaStore,
        string defaultPersonaId = PersonaStore.DefaultPersonaId,
        string defaultConversationId = "main",
        Func<long>? clock = null,
        Action<string>? log = null,
        IModelProvider? modelProvider = null,
        PersonaResolver? personaResolver = null,
        bool ownsModelProvider = false,
        IMcpToolHost? mcpToolHost = null,
        Func<string, string>? personaDisplayNameResolver = null,
        IAgentTaskHost? agentTaskHost = null,
        TimeSpan? taskReportStandUpTimeout = null)
    {
        this.runtimeBridge = runtimeBridge ?? throw new ArgumentNullException(nameof(runtimeBridge));
        this.permissionManager = permissionManager ?? throw new ArgumentNullException(nameof(permissionManager));
        this.personaStore = personaStore ?? throw new ArgumentNullException(nameof(personaStore));
        this.defaultPersonaId = defaultPersonaId;
        this.personaResolver = personaResolver ?? new PersonaResolver(defaultPersonaId);
        this.mcpToolHost = mcpToolHost;
        this.agentTaskHost = agentTaskHost;
        this.personaDisplayNameResolver = personaDisplayNameResolver;
        this.taskReportStandUpTimeout = taskReportStandUpTimeout is { } customTimeout && customTimeout >= TimeSpan.Zero
            ? customTimeout
            : TaskReportStandUpTimeout;
        activePersonaId = defaultPersonaId;
        this.defaultConversationId = defaultConversationId;
        this.clock = clock ?? UnixTime.NowMilliseconds;
        this.log = log ?? (_ => { });
        if (modelProvider is null)
        {
            activeProviderLease = new ProviderLease(GeminiModelProvider.FromEnvironment(this.log), ownsProvider: true);
        }
        else
        {
            activeProviderLease = new ProviderLease(modelProvider, ownsProvider: ownsModelProvider);
        }

        runtimeBridge.StateSnapshotReceived += OnUnityStateSnapshot;
        runtimeBridge.StateChangedReceived += OnUnityStateChanged;
        runtimeBridge.CommandResultReceived += OnUnityCommandResult;
        runtimeBridge.ConnectionChanged += OnUnityConnectionChanged;
        if (mcpToolHost is not null)
            mcpToolHost.AvailableToolsChanged += OnMcpToolsChanged;
    }

    public event Action<bool>? ReadyChanged;
    public event Action<ActionResultPayload>? ActionResultSent;
    public event Action<string>? VersionMismatchDetected;
    public event Action<string>? PersonaChanged;
    public event Action<ModelError?>? ModelGenerateCompleted;
    public event Action<bool>? ToolUsageChanged;
    public event Action<DialogueReplyPayload, string>? TaskReportReceived;
    public Func<DialogueReplyPayload, string, Task>? TaskReportPresenter { get; set; }

    public bool IsReady => Volatile.Read(ref activeChannel) is not null;
    public bool HasPendingDialogue => !pendingDialogues.IsEmpty || Volatile.Read(ref activeDialogueCount) > 0;
    public bool HasPendingPersonaSwitch
    {
        get
        {
            lock (personaGate)
            {
                return activeSwitchTask is not null || PendingSwitchNeeded();
            }
        }
    }
    public string CurrentPersonaId
    {
        get
        {
            lock (personaGate) return activePersonaId;
        }
    }

    // Updates the modelId -> personaId mapping at runtime (U3 §1).
    // If the currently displayed Unity model now maps to a different persona, resends session.start using S2 rules.
    public void UpdatePersonaResolver(PersonaResolver nextResolver, string? currentUnityModelId = null)
    {
        if (nextResolver is null) throw new ArgumentNullException(nameof(nextResolver));
        lock (personaGate)
        {
            personaResolver = nextResolver;
        }

        string? modelId = !string.IsNullOrWhiteSpace(currentUnityModelId)
            ? currentUnityModelId
            : runtimeBridge.State?.Character?.ModelId;
        if (!string.IsNullOrWhiteSpace(modelId))
            HandleUnityModelId(modelId);
    }

    // Replaces the active IModelProvider for subsequent turns (U2 §5).
    // Any in-flight dialogue or model.generate finishes on the previous provider, which is disposed once idle.
    public void ReplaceModelProvider(IModelProvider nextProvider, bool ownsProvider = true)
    {
        if (nextProvider is null) throw new ArgumentNullException(nameof(nextProvider));
        if (Volatile.Read(ref disposed) != 0)
        {
            if (ownsProvider) nextProvider.Dispose();
            return;
        }

        var nextLease = new ProviderLease(nextProvider, ownsProvider);
        ProviderLease? leaseToRetire = null;
        ProviderLease? supersededPending = null;
        bool queued;

        // Lock ordering: always personaGate -> providerGate.
        lock (personaGate)
        {
            lock (providerGate)
            {
                if (Volatile.Read(ref disposed) != 0)
                {
                    leaseToRetire = nextLease;
                    queued = false;
                }
                else if (activeDialogueCount > 0)
                {
                    supersededPending = pendingProviderLease;
                    pendingProviderLease = nextLease;
                    queued = true;
                }
                else
                {
                    supersededPending = pendingProviderLease;
                    pendingProviderLease = null;
                    leaseToRetire = activeProviderLease;
                    activeProviderLease = nextLease;
                    queued = false;
                }
            }
        }

        supersededPending?.Retire();
        leaseToRetire?.Retire();
        log(queued
            ? "Queued new model provider; in-flight dialogue will finish with the previous provider."
            : "Switched active model provider for subsequent turns.");
    }

    // Serves one connected Pipe A channel from hello through disconnect.
    // Returns true if the session became ready (completed hello.ack + session.start.ack), false otherwise.
    public async Task<bool> ServeChannelAsync(IMessageChannel channel, CancellationToken cancellationToken = default)
    {
        if (channel is null) throw new ArgumentNullException(nameof(channel));

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var hello = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool greeted = false;
        bool becameReady = false;

        async Task OnMessage(Envelope message)
        {
            if (!greeted)
            {
                if (message.Type != MessageTypes.Hello)
                {
                    await channel.SendErrorAsync(ErrorCodes.InvalidMessage, "Send hello first.", message.Id, cancellationToken).ConfigureAwait(false);
                    return;
                }
                HelloPayload peer = message.ReadPayload<HelloPayload>();
                if (peer.Role != PeerRoles.Agent || !ContractVersion.CanConnect(peer.ContractVersion))
                {
                    string reason = $"Agent speaks contract {peer.ContractVersion} as '{peer.Role}'; System Core speaks {ContractVersion.Current}.";
                    await channel.SendErrorAsync(ErrorCodes.VersionMismatch, reason, message.Id, cancellationToken).ConfigureAwait(false);
                    log("Version mismatch: " + reason);
                    VersionMismatchDetected?.Invoke(reason);
                    hello.TrySetResult(false);
                    return;
                }
                await channel.RespondAsync(message, MessageTypes.HelloAck,
                    new HelloPayload { Role = MessageSource.System, ContractVersion = ContractVersion.Current },
                    cancellationToken).ConfigureAwait(false);
                greeted = true;
                hello.TrySetResult(true);
                return;
            }

            switch (message.Type)
            {
                case MessageTypes.DialogueReply:
                    HandleDialogueReply(message);
                    break;
                case MessageTypes.ModelGenerate:
                    HandleModelGenerate(channel, message, sessionCts.Token);
                    break;
                case MessageTypes.ModelCancel:
                    HandleModelCancel(message);
                    break;
                case MessageTypes.ToolCall:
                    HandleToolCall(channel, message, sessionCts.Token);
                    break;
                case MessageTypes.ActionIntent:
                    await HandleActionIntentAsync(channel, message, cancellationToken).ConfigureAwait(false);
                    break;
                case MessageTypes.Error:
                    HandleError(message.ReadPayload<ErrorPayload>());
                    break;
                default:
                    await channel.SendErrorAsync(ErrorCodes.InvalidMessage,
                        $"System Core does not accept '{message.Type}' from Agent.", message.Id, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        Task reading = channel.RunAsync(OnMessage, cancellationToken);
        try
        {
            using (var helloTimer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                Task first = await Task.WhenAny(hello.Task, reading, Task.Delay(HelloTimeout, helloTimer.Token)).ConfigureAwait(false);
                helloTimer.Cancel();
                if (first != hello.Task || !hello.Task.Result)
                {
                    if (first != hello.Task) log("Agent did not send hello in time.");
                    await channel.DisposeAsync().ConfigureAwait(false);
                    await reading.ConfigureAwait(false);
                    return false;
                }
            }

            string initialPersonaId;
            lock (personaGate)
            {
                initialPersonaId = activePersonaId;
            }

            string memoryPath = personaStore.EnsurePersonaDirectory(initialPersonaId);
            Envelope sessionReply = await channel.RequestAsync(
                MessageTypes.SessionStart,
                new SessionStartPayload
                {
                    PersonaId = initialPersonaId,
                    MemoryPath = memoryPath,
                    ConversationId = defaultConversationId
                },
                SessionStartTimeout,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (sessionReply.Type == MessageTypes.Error)
            {
                ErrorPayload error = sessionReply.ReadPayload<ErrorPayload>();
                log($"session.start failed: {error.Code}: {error.Message}");
                await channel.DisposeAsync().ConfigureAwait(false);
                await reading.ConfigureAwait(false);
                return false;
            }

            if (sessionReply.Type != MessageTypes.SessionStartAck)
            {
                log($"Unexpected response '{sessionReply.Type}' to session.start.");
                await channel.DisposeAsync().ConfigureAwait(false);
                await reading.ConfigureAwait(false);
                return false;
            }

            lock (personaGate)
            {
                activeSessionToken = sessionCts.Token;
                Volatile.Write(ref activeChannel, channel);
            }
            becameReady = true;
            log($"Agent session ready (persona={initialPersonaId}).");
            ReadyChanged?.Invoke(true);

            // 5.7: Send current available MCP tools immediately after session.start.ack.
            if (mcpToolHost is not null)
            {
                await SendToolsChangedAsync(channel, cancellationToken).ConfigureAwait(false);
            }

            // 8: Send Unity's current state copy to Agent on connect/reconnect.
            if (runtimeBridge.State is StatePayload snapshot)
            {
                await RelayStateAsync(channel, MessageTypes.StateSnapshot, snapshot, cancellationToken).ConfigureAwait(false);
                HandleUnityModelId(snapshot.Character?.ModelId);
            }

            // 7.2: Automatically resend any pending user message once with the exact same id.
            await ResendPendingDialoguesAsync(channel, cancellationToken).ConfigureAwait(false);

            // 5.4: Apply any persona switch requested by Unity while Agent Core was starting/reconnecting.
            TryStartPendingPersonaSwitch();

            await reading.ConfigureAwait(false);
            return becameReady;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
                log("Pipe A session ended: " + ex.Message);
            return becameReady;
        }
        finally
        {
            // 8: Cancel any in-flight model.generate and tool.call requests when Agent Core disconnects.
            try { sessionCts.Cancel(); } catch (ObjectDisposedException) { }
            CancelAllActiveModelRequests();
            CancelAllActiveToolRequests();
            CompleteAllPendingTaskReports(displayed: false);

            bool wasActive;
            lock (personaGate)
            {
                wasActive = Interlocked.CompareExchange(ref activeChannel, null, channel) == channel;
                if (wasActive) activeSessionToken = CancellationToken.None;
            }
            await channel.DisposeAsync().ConfigureAwait(false);
            try { await reading.ConfigureAwait(false); } catch { }
            if (wasActive)
            {
                ReadyChanged?.Invoke(false);
                // 8: Notify Unity that Agent stopped so Unity cancels AI-initiated actions/expressions.
                try { await runtimeBridge.SendAgentStoppedAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            }
        }
    }

    // Sends a user message and waits for its validated dialogue.reply (message-contract 5.4, 7.1, 7.2).
    // If a persona switch (session.start) is in flight, waits for session.start.ack before sending.
    // If Pipe A drops before the reply arrives, the pending request survives so ServeChannelAsync resends it once on reconnect.
    public async Task<DialogueReplyPayload> SendUserMessageAsync(string text, string? conversationId = null,
        CancellationToken cancellationToken = default, TimeSpan? timeout = null)
    {
        (DialogueReplyPayload reply, _) = await SendUserMessageWithPersonaAsync(text, conversationId, cancellationToken, timeout)
            .ConfigureAwait(false);
        return reply;
    }

    public async Task<(DialogueReplyPayload Reply, string PersonaId)> SendUserMessageWithPersonaAsync(
        string text, string? conversationId = null,
        CancellationToken cancellationToken = default, TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Message text cannot be empty.", nameof(text));
        string convId = string.IsNullOrWhiteSpace(conversationId) ? defaultConversationId : conversationId;

        IMessageChannel channel;
        string sentPersonaId;
        while (true)
        {
            Task? switchTask;
            lock (personaGate)
            {
                switchTask = activeSwitchTask;
                if (switchTask is null)
                {
                    IMessageChannel? current = Volatile.Read(ref activeChannel);
                    if (current is null)
                        throw new InvalidOperationException("AI が停止しています。再起動中…");
                    channel = current;
                    activeDialogueCount++;
                    sentPersonaId = activePersonaId;
                    break;
                }
            }

            if (Volatile.Read(ref activeChannel) is null)
                throw new InvalidOperationException("AI が停止しています。再起動中…");
            await switchTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        bool trackedDialogue = false;
        PendingDialogue? pending = null;
        try
        {
            Envelope request = channel.Create(
                MessageKind.Request,
                MessageTypes.DialogueUserMessage,
                new DialogueUserMessagePayload { ConversationId = convId, Text = text },
                correlationId: Envelope.NewId());

            pending = new PendingDialogue(request, convId, text, clock());
            if (!pendingDialogues.TryAdd(convId, pending))
                throw new InvalidOperationException("前の返事を待っています。");
            trackedDialogue = true;

            TimeSpan waitLimit = timeout ?? DialogueTimeout;
            if (runtimeBridge.IsConnected)
            {
                _ = SendAmbientPauseAsync(request.CorrelationId);
            }
            try
            {
                await channel.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                log($"Pipe A broke while sending user message {request.Id}; waiting for reconnect resend.");
            }

            TimeSpan remaining = waitLimit;
            while (true)
            {
                if (pending.IsToolCallActive)
                {
                    Task idleTask = pending.WaitForToolIdleAsync();
                    using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    Task finishedDuringTool = await Task.WhenAny(
                        pending.Completion.Task,
                        idleTask,
                        Task.Delay(Timeout.InfiniteTimeSpan, idleCts.Token)).ConfigureAwait(false);
                    idleCts.Cancel();
                    if (finishedDuringTool == pending.Completion.Task)
                        break;
                    cancellationToken.ThrowIfCancellationRequested();
                    remaining = waitLimit;
                    continue;
                }

                long stepStart = clock();
                using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                Task finished = await Task.WhenAny(
                    pending.Completion.Task,
                    Task.Delay(remaining, timer.Token)).ConfigureAwait(false);
                timer.Cancel();

                if (finished == pending.Completion.Task)
                    break;

                cancellationToken.ThrowIfCancellationRequested();
                if (pending.IsToolCallActive)
                    continue;

                long elapsed = Math.Max(0, clock() - stepStart);
                remaining -= TimeSpan.FromMilliseconds(elapsed);
                if (remaining <= TimeSpan.Zero)
                    throw new TimeoutException($"No dialogue.reply within {waitLimit.TotalSeconds:0.#} s.");
            }
            DialogueReplyPayload reply = await pending.Completion.Task.ConfigureAwait(false);
            return (reply, sentPersonaId);
        }
        finally
        {
            if (trackedDialogue && pending is not null)
            {
                pendingDialogues.TryRemove(new KeyValuePair<string, PendingDialogue>(convId, pending));
                if (!pending.Completion.Task.IsCompletedSuccessfully)
                {
                    CancelActiveToolCallsForConversation(convId);
                    mcpToolHost?.CancelPendingApprovalsForConversation(convId);
                }
            }

            bool triggerSwitch = false;
            ProviderLease? retiredProviderLease = null;
            lock (personaGate)
            {
                activeDialogueCount--;
                if (activeDialogueCount == 0)
                {
                    lock (providerGate)
                    {
                        if (pendingProviderLease is not null)
                        {
                            retiredProviderLease = activeProviderLease;
                            activeProviderLease = pendingProviderLease;
                            pendingProviderLease = null;
                        }
                    }

                    if (activeSwitchTask is null && PendingSwitchNeeded())
                    {
                        triggerSwitch = true;
                    }
                }
            }
            if (retiredProviderLease is not null)
            {
                retiredProviderLease.Retire();
                log("Applied queued model provider after in-flight dialogue finished.");
            }
            if (triggerSwitch)
                TryStartPendingPersonaSwitch();
        }
    }

    public void FailPendingDialogues(string reason)
    {
        foreach (KeyValuePair<string, PendingDialogue> entry in pendingDialogues.ToArray())
        {
            if (pendingDialogues.TryRemove(entry))
            {
                CancelActiveToolCallsForConversation(entry.Key);
                mcpToolHost?.CancelPendingApprovalsForConversation(entry.Key);
                entry.Value.Completion.TrySetException(new IOException(reason));
            }
        }
    }

    private async Task ResendPendingDialoguesAsync(IMessageChannel channel, CancellationToken cancellationToken)
    {
        foreach (KeyValuePair<string, PendingDialogue> entry in pendingDialogues.ToArray())
        {
            PendingDialogue pending = entry.Value;
            if (Interlocked.CompareExchange(ref pending.Resent, 1, 0) == 0)
            {
                log($"Resending dialogue.user_message {pending.MessageId} after reconnect.");
                Envelope resend = new()
                {
                    ContractVersion = ContractVersion.Current,
                    Id = pending.MessageId,
                    Kind = MessageKind.Request,
                    Type = MessageTypes.DialogueUserMessage,
                    CorrelationId = pending.OriginalEnvelope.CorrelationId,
                    Source = MessageSource.System,
                    Payload = ContractJson.ToPayload(new DialogueUserMessagePayload
                    {
                        ConversationId = pending.ConversationId,
                        Text = pending.Text
                    })
                };
                try
                {
                    await channel.SendAsync(resend, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    if (pendingDialogues.TryRemove(entry))
                        pending.Completion.TrySetException(new IOException("Failed to resend user message after reconnect.", ex));
                }
            }
            else
            {
                // Already retried once and disconnected again -> fail so UI preserves input for manual resend (7.2 step 4).
                if (pendingDialogues.TryRemove(entry))
                    pending.Completion.TrySetException(new IOException("Agent disconnected again after automatic resend."));
            }
        }
    }

    // 7.2 reply validation: verify replyTo, conversationId and non-empty text; accept only the first valid reply.
    private void HandleDialogueReply(Envelope message)
    {
        DialogueReplyPayload reply = message.ReadPayload<DialogueReplyPayload>();
        PendingDialogue? match = pendingDialogues.Values.FirstOrDefault(
            p => string.Equals(p.MessageId, message.ReplyTo, StringComparison.Ordinal));

        if (match is null)
        {
            if (!string.IsNullOrEmpty(message.ReplyTo) &&
                pendingTaskReports.TryRemove(message.ReplyTo, out PendingTaskReport? taskReport))
            {
                if (!string.Equals(reply.ConversationId, taskReport.ConversationId, StringComparison.Ordinal))
                {
                    log($"Ignored task report dialogue.reply for {message.ReplyTo}: conversationId '{reply.ConversationId}' != '{taskReport.ConversationId}'.");
                    taskReport.Displayed.TrySetResult(false);
                    return;
                }
                if (string.IsNullOrWhiteSpace(reply.Text))
                {
                    log($"Ignored empty task report dialogue.reply for {message.ReplyTo}.");
                    taskReport.Displayed.TrySetResult(false);
                    return;
                }
                _ = DeliverTaskReportAsync(taskReport, reply);
                return;
            }
            log($"Ignored dialogue.reply with unmatched replyTo={message.ReplyTo ?? "null"}.");
            return;
        }
        if (!string.Equals(reply.ConversationId, match.ConversationId, StringComparison.Ordinal))
        {
            log($"Ignored dialogue.reply for {match.MessageId}: conversationId '{reply.ConversationId}' != '{match.ConversationId}'.");
            return;
        }
        if (string.IsNullOrWhiteSpace(reply.Text))
        {
            log($"Rejected empty dialogue.reply for {match.MessageId}.");
            if (pendingDialogues.TryRemove(new KeyValuePair<string, PendingDialogue>(match.ConversationId, match)))
                match.Completion.TrySetException(new InvalidDataException("Agent returned an empty reply."));
            return;
        }
        if (pendingDialogues.TryRemove(new KeyValuePair<string, PendingDialogue>(match.ConversationId, match)))
            match.Completion.TrySetResult(reply);
        else
            log($"Ignored duplicate dialogue.reply for {match.MessageId}.");
    }

    private async Task DeliverTaskReportAsync(PendingTaskReport taskReport, DialogueReplyPayload reply)
    {
        try
        {
            Func<DialogueReplyPayload, string, Task>? presenter = TaskReportPresenter;
            if (presenter is not null)
                await presenter(reply, taskReport.PersonaId).ConfigureAwait(false);
            TaskReportReceived?.Invoke(reply, taskReport.PersonaId);
        }
        catch (Exception ex)
        {
            log($"Task report presentation failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            taskReport.Displayed.TrySetResult(true);
        }
    }

    private void CompleteAllPendingTaskReports(bool displayed)
    {
        foreach (KeyValuePair<string, PendingTaskReport> entry in pendingTaskReports.ToArray())
        {
            if (pendingTaskReports.TryRemove(entry))
                entry.Value.Displayed.TrySetResult(displayed);
        }
    }

    private void HandleError(ErrorPayload error)
    {
        log($"Agent reported {error.Code}: {error.Message}");
        if (string.IsNullOrEmpty(error.RelatedId)) return;
        PendingDialogue? match = pendingDialogues.Values.FirstOrDefault(
            p => string.Equals(p.MessageId, error.RelatedId, StringComparison.Ordinal));
        if (match is not null && pendingDialogues.TryRemove(new KeyValuePair<string, PendingDialogue>(match.ConversationId, match)))
        {
            match.Completion.TrySetException(new ContractErrorException(error));
            return;
        }
        if (pendingTaskReports.TryRemove(error.RelatedId, out PendingTaskReport? report))
            report.Displayed.TrySetResult(false);
    }

    private void HandleModelGenerate(IMessageChannel channel, Envelope message, CancellationToken sessionToken)
    {
        ModelGeneratePayload payload = message.ReadPayload<ModelGeneratePayload>();
        var requestCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        activeModelRequests[message.Id] = requestCts;

        // Run Model Provider in the background so Pipe A remains responsive to model.cancel and other messages.
        _ = ExecuteModelGenerateAsync(channel, message, payload, requestCts);
    }

    private ProviderLease? TryAcquireCurrentProviderLease()
    {
        lock (providerGate)
        {
            return activeProviderLease.TryAcquire() ? activeProviderLease : null;
        }
    }

    private async Task ExecuteModelGenerateAsync(
        IMessageChannel channel,
        Envelope message,
        ModelGeneratePayload payload,
        CancellationTokenSource requestCts)
    {
        ProviderLease? lease = TryAcquireCurrentProviderLease();
        if (lease is null)
        {
            activeModelRequests.TryRemove(new KeyValuePair<string, CancellationTokenSource>(message.Id, requestCts));
            requestCts.Dispose();
            return;
        }

        try
        {
            ModelGenerateResultPayload result = await lease.Provider
                .GenerateAsync(payload, requestCts.Token)
                .ConfigureAwait(false);

            if (result.Error is not null)
            {
                log($"model.generate {message.Id} error: code={result.Error.Code} providerCode={result.Error.ProviderCode ?? "-"}");
                if (!string.Equals(result.Error.Code, ModelErrorCodes.Cancelled, StringComparison.Ordinal))
                    ModelGenerateCompleted?.Invoke(result.Error);
            }
            else
            {
                ModelGenerateCompleted?.Invoke(null);
            }

            await channel.RespondAsync(message, MessageTypes.ModelGenerateResult, result, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Pipe closed before response could be delivered.
        }
        catch (Exception ex)
        {
            log($"Unexpected model.generate failure for {message.Id}: {ex.GetType().Name}");
            var unexpectedError = new ModelError
            {
                Code = ModelErrorCodes.ProviderError,
                ProviderCode = "internal_error",
                Message = "Model provider encountered an unexpected error."
            };
            ModelGenerateCompleted?.Invoke(unexpectedError);
            try
            {
                await channel.RespondAsync(
                    message,
                    MessageTypes.ModelGenerateResult,
                    new ModelGenerateResultPayload
                    {
                        Error = unexpectedError
                    },
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception sendEx) when (sendEx is IOException or ObjectDisposedException or OperationCanceledException) { }
        }
        finally
        {
            lease.Release();
            activeModelRequests.TryRemove(new KeyValuePair<string, CancellationTokenSource>(message.Id, requestCts));
            requestCts.Dispose();
        }
    }

    private void HandleModelCancel(Envelope message)
    {
        ModelCancelPayload payload = message.ReadPayload<ModelCancelPayload>();
        if (string.IsNullOrWhiteSpace(payload.TargetId)) return;
        if (activeModelRequests.TryGetValue(payload.TargetId, out CancellationTokenSource? cts))
        {
            log($"Cancelling model.generate {payload.TargetId}.");
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    private void CancelAllActiveModelRequests()
    {
        foreach (KeyValuePair<string, CancellationTokenSource> entry in activeModelRequests.ToArray())
        {
            try { entry.Value.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    private void HandleToolCall(IMessageChannel channel, Envelope message, CancellationToken sessionToken)
    {
        ToolCallPayload payload = message.ReadPayload<ToolCallPayload>();
        string convId = string.IsNullOrWhiteSpace(payload.ConversationId) ? defaultConversationId : payload.ConversationId;
        var requestCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        activeToolRequests[message.Id] = (convId, requestCts);

        // Run MCP approval + invocation in the background so Pipe A stays responsive.
        _ = ExecuteToolCallAsync(channel, message, payload, convId, requestCts);
    }

    private async Task ExecuteToolCallAsync(
        IMessageChannel channel,
        Envelope message,
        ToolCallPayload payload,
        string conversationId,
        CancellationTokenSource requestCts)
    {
        PendingDialogue? pending = pendingDialogues.TryGetValue(conversationId, out PendingDialogue? match) ? match : null;
        pending?.BeginToolCall();
        if (Interlocked.Increment(ref activeToolCallCount) == 1)
            ToolUsageChanged?.Invoke(true);

        try
        {
            ToolResultPayload result;
            if (mcpToolHost is null)
            {
                result = new ToolResultPayload
                {
                    Status = ToolResultStatus.Failed,
                    Reason = "mcp_unavailable"
                };
            }
            else
            {
                string personaId = CurrentPersonaId;
                string personaName = personaDisplayNameResolver is not null
                    ? personaDisplayNameResolver(personaId)
                    : personaStore.ResolveAssistantDisplayName(personaId);

                result = await mcpToolHost
                    .CallToolAsync(payload, personaName, requestCts.Token)
                    .ConfigureAwait(false);
            }

            await channel.RespondAsync(message, MessageTypes.ToolResult, result, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Pipe closed before response could be delivered.
        }
        catch (Exception ex)
        {
            log($"Unexpected tool.call failure for {message.Id}: {ex.GetType().Name}");
            try
            {
                await channel.RespondAsync(
                    message,
                    MessageTypes.ToolResult,
                    new ToolResultPayload
                    {
                        Status = ToolResultStatus.Failed,
                        Reason = "internal_error"
                    },
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception sendEx) when (sendEx is IOException or ObjectDisposedException or OperationCanceledException) { }
        }
        finally
        {
            if (Interlocked.Decrement(ref activeToolCallCount) == 0)
                ToolUsageChanged?.Invoke(false);
            pending?.EndToolCall();
            activeToolRequests.TryRemove(new KeyValuePair<string, (string, CancellationTokenSource)>(message.Id, (conversationId, requestCts)));
            requestCts.Dispose();
        }
    }

    private void CancelActiveToolCallsForConversation(string conversationId)
    {
        foreach (KeyValuePair<string, (string ConversationId, CancellationTokenSource Cts)> entry in activeToolRequests.ToArray())
        {
            if (!string.Equals(entry.Value.ConversationId, conversationId, StringComparison.Ordinal))
                continue;
            try { entry.Value.Cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    private void CancelAllActiveToolRequests()
    {
        foreach (KeyValuePair<string, (string ConversationId, CancellationTokenSource Cts)> entry in activeToolRequests.ToArray())
        {
            mcpToolHost?.CancelPendingApprovalsForConversation(entry.Value.ConversationId);
            try { entry.Value.Cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    private void OnMcpToolsChanged()
    {
        IMessageChannel? channel = Volatile.Read(ref activeChannel);
        if (channel is not null)
            _ = SendToolsChangedAsync(channel, CancellationToken.None);
    }

    private async Task SendToolsChangedAsync(IMessageChannel channel, CancellationToken cancellationToken)
    {
        if (mcpToolHost is null) return;
        await toolsRelayGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(Volatile.Read(ref activeChannel), channel)) return;
            IReadOnlyList<ToolDescriptor> tools = mcpToolHost.GetAvailableToolDescriptors();
            var payload = new ToolsChangedPayload { Tools = tools.ToList() };
            await channel.SendAsync(MessageKind.Event, MessageTypes.ToolsChanged, payload, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            log($"Could not send tools.changed to Agent: {ex.Message}");
        }
        finally
        {
            toolsRelayGate.Release();
        }
    }

    private async Task HandleActionIntentAsync(IMessageChannel channel, Envelope message, CancellationToken cancellationToken)
    {
        ActionIntentPayload payload = message.ReadPayload<ActionIntentPayload>();
        if (string.IsNullOrWhiteSpace(payload.DecisionId))
        {
            await channel.SendErrorAsync(ErrorCodes.InvalidMessage, "action.intent requires decisionId.", message.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        PermissionDecision decision = permissionManager.Evaluate(payload, runtimeBridge.State);
        if (decision.Outcome == PermissionOutcome.Duplicate)
        {
            log($"Ignored duplicate action.intent decisionId={payload.DecisionId}.");
            return;
        }
        if (decision.Outcome == PermissionOutcome.Rejected)
        {
            log($"Rejected action.intent decision={payload.DecisionId} intent={payload.Intent?.Name ?? "null"} reason={decision.Reason}.");
            var rejected = new ActionResultPayload
            {
                DecisionId = payload.DecisionId,
                Status = ResultStatus.Rejected,
                Reason = decision.Reason
            };
            await SendActionResultAsync(channel, rejected, message.CorrelationId, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(payload.Intent!.Name, IntentNames.DelegateTask, StringComparison.Ordinal))
        {
            if (agentTaskHost is null)
            {
                var disabled = new ActionResultPayload
                {
                    DecisionId = payload.DecisionId,
                    Status = ResultStatus.Rejected,
                    Reason = ResultReasons.Disabled
                };
                await SendActionResultAsync(channel, disabled, message.CorrelationId, cancellationToken).ConfigureAwait(false);
                return;
            }

            _ = ExecuteDelegateTaskAsync(payload, message.CorrelationId);
            return;
        }

        TranslatedCommand translated = CommandTranslator.Translate(payload.Intent!);
        string commandId = Envelope.NewId();
        var tracked = new TrackedCommand(payload.DecisionId, message.CorrelationId);
        activeCommands[commandId] = tracked;
        log($"Dispatching intent={payload.Intent!.Name} -> verb={translated.Verb} decision={payload.DecisionId} cmd={commandId}.");

        // Run Pipe B dispatch in the background so Pipe A stays responsive to other messages.
        _ = DispatchCommandAsync(channel, commandId, tracked, translated, cancellationToken);
    }

    private async Task ExecuteDelegateTaskAsync(ActionIntentPayload payload, string? correlationId)
    {
        string decisionId = payload.DecisionId;
        string summary = payload.Intent?.Summary?.Trim() ?? string.Empty;
        string kind = string.IsNullOrWhiteSpace(payload.Intent?.Kind) ? TaskKinds.Task : payload.Intent!.Kind!.Trim();
        string? query = payload.Intent?.Query?.Trim();
        string personaId = CurrentPersonaId;
        PersonaDocument? persona = personaStore.LoadPersonaDocument(personaId);
        string personaName = personaDisplayNameResolver is not null
            ? personaDisplayNameResolver(personaId)
            : personaStore.ResolveAssistantDisplayName(personaId);

        bool sentWorkAtToUnity = false;
        try
        {
            AgentTaskDelegationResult outcome = await agentTaskHost!.ExecuteDelegatedTaskAsync(
                decisionId,
                summary,
                personaName,
                onApprovedAndStartingAsync: async startedPayload =>
                {
                    IMessageChannel? currentChannel = Volatile.Read(ref activeChannel);
                    if (currentChannel is not null)
                    {
                        await SendActionResultAsync(
                            currentChannel,
                            new ActionResultPayload
                            {
                                DecisionId = decisionId,
                                Status = ResultStatus.Accepted
                            },
                            correlationId,
                            CancellationToken.None).ConfigureAwait(false);

                        try
                        {
                            await currentChannel.SendAsync(
                                MessageKind.Event,
                                MessageTypes.TaskStarted,
                                startedPayload,
                                correlationId,
                                CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
                        {
                            log($"Could not send task.started ({startedPayload.TaskId}): {ex.Message}");
                        }
                    }

                    if (runtimeBridge.IsConnected)
                    {
                        sentWorkAtToUnity = true;
                        _ = SendTaskUnityCommandAsync(
                            CommandVerbs.ActionWorkAt,
                            new CharacterCommandArgs { TaskId = startedPayload.TaskId },
                            decisionId,
                            correlationId);
                    }
                },
                CancellationToken.None,
                persona: persona,
                kind: kind,
                query: query).ConfigureAwait(false);

            IMessageChannel? finishChannel = Volatile.Read(ref activeChannel);
            if (outcome.State == AgentTaskDelegationState.Rejected)
            {
                if (finishChannel is not null)
                {
                    await SendActionResultAsync(
                        finishChannel,
                        new ActionResultPayload
                        {
                            DecisionId = decisionId,
                            Status = ResultStatus.Rejected,
                            Reason = outcome.RejectReason ?? ResultReasons.Denied
                        },
                        correlationId,
                        CancellationToken.None).ConfigureAwait(false);
                }
                return;
            }

            AgentTaskRunResult runResult = outcome.RunResult!;
            PendingTaskReport? pendingReport = null;
            if (finishChannel is not null)
            {
                var finishedPayload = new TaskFinishedPayload
                {
                    TaskId = runResult.TaskId,
                    Status = runResult.Status,
                    Text = runResult.Text,
                    Reason = runResult.Reason,
                    Search = runResult.Search
                };
                Envelope finishedEnvelope = finishChannel.Create(
                    MessageKind.Event,
                    MessageTypes.TaskFinished,
                    finishedPayload,
                    correlationId);

                var trackedReport = new PendingTaskReport(defaultConversationId, CurrentPersonaId);
                pendingTaskReports[finishedEnvelope.Id] = trackedReport;
                try
                {
                    await finishChannel.SendAsync(finishedEnvelope, CancellationToken.None).ConfigureAwait(false);
                    pendingReport = trackedReport;
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
                {
                    pendingTaskReports.TryRemove(finishedEnvelope.Id, out _);
                    trackedReport.Displayed.TrySetResult(false);
                    log($"Could not send task.finished ({runResult.TaskId}): {ex.Message}");
                }

                await SendActionResultAsync(
                    finishChannel,
                    new ActionResultPayload
                    {
                        DecisionId = decisionId,
                        Status = ResultStatus.Completed
                    },
                    correlationId,
                    CancellationToken.None).ConfigureAwait(false);
            }

            // Stand up only after the task report dialogue.reply has been displayed (up to 10s timeout).
            // On user cancellation or shutdown, keep the previous immediate behavior.
            bool shouldWaitForReport = sentWorkAtToUnity &&
                pendingReport is not null &&
                !string.Equals(runResult.Status, TaskFinishedStatus.Cancelled, StringComparison.Ordinal) &&
                Volatile.Read(ref disposed) == 0;

            if (shouldWaitForReport)
            {
                await WaitForTaskReportDisplayAsync(pendingReport!, runResult.TaskId).ConfigureAwait(false);
            }

            if (sentWorkAtToUnity && runtimeBridge.IsConnected &&
                !string.Equals(runtimeBridge.State?.Character?.ControlledBy, ControlledBy.User, StringComparison.Ordinal))
            {
                _ = SendTaskUnityCommandAsync(
                    CommandVerbs.ActionIdle,
                    new CharacterCommandArgs(),
                    decisionId,
                    correlationId);
            }
        }
        catch (Exception ex)
        {
            log($"Unexpected error executing delegate_task decision={decisionId}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // Runs an autonomous idle web search (origin: auto) without approval card or Unity work_at (message-contract §5.11).
    public async Task<bool> TryExecuteAutoSearchAsync(string query, CancellationToken cancellationToken = default)
    {
        if (agentTaskHost is null || !IsReady || HasPendingDialogue || HasPendingPersonaSwitch || agentTaskHost.IsTaskBusy)
            return false;

        try
        {
            AgentTaskDelegationResult outcome = await agentTaskHost.TryExecuteAutoSearchAsync(
                query,
                onStartingAsync: async startedPayload =>
                {
                    IMessageChannel? currentChannel = Volatile.Read(ref activeChannel);
                    if (currentChannel is not null)
                    {
                        try
                        {
                            await currentChannel.SendAsync(
                                MessageKind.Event,
                                MessageTypes.TaskStarted,
                                startedPayload,
                                correlationId: null,
                                CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
                        {
                            log($"Could not send auto search task.started ({startedPayload.TaskId}): {ex.Message}");
                        }
                    }
                },
                cancellationToken).ConfigureAwait(false);

            if (outcome.State != AgentTaskDelegationState.Finished || outcome.RunResult is null)
                return false;

            AgentTaskRunResult runResult = outcome.RunResult;
            IMessageChannel? finishChannel = Volatile.Read(ref activeChannel);
            if (finishChannel is not null)
            {
                var finishedPayload = new TaskFinishedPayload
                {
                    TaskId = runResult.TaskId,
                    Status = runResult.Status,
                    Text = runResult.Text,
                    Reason = runResult.Reason,
                    Search = runResult.Search
                };
                try
                {
                    await finishChannel.SendAsync(
                        MessageKind.Event,
                        MessageTypes.TaskFinished,
                        finishedPayload,
                        correlationId: null,
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
                {
                    log($"Could not send auto search task.finished ({runResult.TaskId}): {ex.Message}");
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            log($"Unexpected error executing auto search: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private async Task WaitForTaskReportDisplayAsync(PendingTaskReport pendingReport, string taskId)
    {
        if (pendingReport.Displayed.Task.IsCompleted)
            return;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(disposeCts.Token);
            Task delayTask = Task.Delay(taskReportStandUpTimeout, timeoutCts.Token);
            Task finished = await Task.WhenAny(pendingReport.Displayed.Task, delayTask).ConfigureAwait(false);
            timeoutCts.Cancel();
            if (finished != pendingReport.Displayed.Task && !disposeCts.IsCancellationRequested)
            {
                log($"Task {taskId}: timed out after {taskReportStandUpTimeout.TotalSeconds:0.#}s waiting for report display; sending action.idle.");
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down; proceed immediately.
        }
        catch (ObjectDisposedException)
        {
            // Shutting down; proceed immediately.
        }
    }

    private async Task SendAmbientPauseAsync(string? correlationId)
    {
        try
        {
            await runtimeBridge.SendCommandAsync(
                CommandVerbs.AmbientPause,
                new CharacterCommandArgs { Seconds = AmbientPauseRules.DefaultPauseSeconds },
                decisionId: null,
                correlationId: correlationId,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or OperationCanceledException)
        {
            log($"ambient.pause did not complete: {ex.Message}");
        }
    }

    private async Task SendTaskUnityCommandAsync(string verb, CharacterCommandArgs args, string decisionId, string? correlationId)
    {
        try
        {
            await runtimeBridge.SendCommandAsync(verb, args, decisionId, correlationId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or OperationCanceledException)
        {
            log($"Task Unity command '{verb}' did not complete: {ex.Message}");
        }
    }

    private async Task DispatchCommandAsync(IMessageChannel channel, string commandId, TrackedCommand tracked,
        TranslatedCommand translated, CancellationToken cancellationToken)
    {
        try
        {
            CommandResultPayload first = await runtimeBridge.SendCommandAsync(
                translated.Verb,
                translated.Args,
                tracked.DecisionId,
                tracked.CorrelationId,
                cancellationToken,
                commandId).ConfigureAwait(false);

            // Results from Unity itself are forwarded exclusively by OnUnityCommandResult.
            // DispatchCommandAsync only emits a terminal failure when Unity never answered
            // (local failed / unity_unavailable returned by SendCommandAsync).
            if (first.Status == ResultStatus.Failed && first.Reason == ResultReasons.UnityUnavailable)
            {
                if (tracked.TryClaimTerminal())
                {
                    activeCommands.TryRemove(commandId, out _);
                    await SendActionResultAsync(channel, CommandTranslator.ToActionResult(tracked.DecisionId, first),
                        tracked.CorrelationId, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch (TimeoutException ex)
        {
            log($"Command {commandId} timed out: {ex.Message}");
            if (tracked.TryClaimTerminal())
            {
                activeCommands.TryRemove(commandId, out _);
                var failed = new ActionResultPayload
                {
                    DecisionId = tracked.DecisionId,
                    Status = ResultStatus.Failed,
                    Reason = ResultReasons.UnityUnavailable
                };
                await SendActionResultAsync(channel, failed, tracked.CorrelationId, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            tracked.TryClaimTerminal();
            activeCommands.TryRemove(commandId, out _);
        }
    }

    private void OnUnityCommandResult(CommandResultPayload result)
    {
        if (string.IsNullOrEmpty(result.CommandId)) return;
        if (!activeCommands.TryGetValue(result.CommandId, out TrackedCommand? tracked)) return;

        bool shouldForward;
        if (result.Status == ResultStatus.Accepted)
        {
            shouldForward = tracked.TryClaimAccepted();
        }
        else if (ResultStatus.IsFinal(result.Status))
        {
            shouldForward = tracked.TryClaimTerminal();
            if (shouldForward)
                activeCommands.TryRemove(result.CommandId, out _);
        }
        else
        {
            return;
        }

        if (!shouldForward) return;

        ActionResultPayload actionResult = CommandTranslator.ToActionResult(tracked.DecisionId, result);
        IMessageChannel? channel = Volatile.Read(ref activeChannel);
        if (channel is not null)
            _ = SendActionResultAsync(channel, actionResult, tracked.CorrelationId, CancellationToken.None);
    }

    private void OnUnityConnectionChanged(bool connected)
    {
        if (connected) return;
        // Unity disconnected: atomically fail any unfinished commands once so Agent does not wait forever.
        IMessageChannel? channel = Volatile.Read(ref activeChannel);
        foreach (KeyValuePair<string, TrackedCommand> entry in activeCommands.ToArray())
        {
            if (!entry.Value.TryClaimTerminal()) continue;
            activeCommands.TryRemove(entry);
            if (channel is not null)
            {
                var failed = new ActionResultPayload
                {
                    DecisionId = entry.Value.DecisionId,
                    Status = ResultStatus.Failed,
                    Reason = ResultReasons.UnityUnavailable
                };
                _ = SendActionResultAsync(channel, failed, entry.Value.CorrelationId, CancellationToken.None);
            }
        }
    }

    private async Task SendActionResultAsync(IMessageChannel channel, ActionResultPayload result, string? correlationId,
        CancellationToken cancellationToken)
    {
        ActionResultSent?.Invoke(result);
        try
        {
            await channel.SendAsync(MessageKind.Event, MessageTypes.ActionResult, result, correlationId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            log($"Could not deliver action.result decision={result.DecisionId}: {ex.Message}");
        }
    }

    private void OnUnityStateSnapshot(StatePayload snapshot)
    {
        IMessageChannel? channel = Volatile.Read(ref activeChannel);
        if (channel is not null)
            _ = RelayStateAsync(channel, MessageTypes.StateSnapshot, snapshot, CancellationToken.None);
        HandleUnityModelId(snapshot?.Character?.ModelId);
    }

    private void OnUnityStateChanged(StatePayload change)
    {
        IMessageChannel? channel = Volatile.Read(ref activeChannel);
        if (channel is not null)
            _ = RelayStateAsync(channel, MessageTypes.StateChanged, change, CancellationToken.None);
        HandleUnityModelId(change?.Character?.ModelId);
    }

    // Resolves modelId -> personaId and schedules a session.start switch when the persona changes (message-contract §5.4).
    private void HandleUnityModelId(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return;

        PersonaResolver resolver;
        lock (personaGate) resolver = personaResolver;
        string targetPersonaId = resolver.ResolveForModel(modelId);
        if (!PersonaStore.IsValidPersonaId(targetPersonaId))
        {
            log($"Resolved invalid personaId for model '{modelId}'; ignoring.");
            return;
        }

        bool shouldStartSwitch = false;
        lock (personaGate)
        {
            if (string.Equals(targetPersonaId, activePersonaId, StringComparison.Ordinal) && activeSwitchTask is null)
            {
                // A reload of the same persona waiting for a reply to finish is kept.
                if (!personaReloadRequested) pendingTargetPersonaId = null;
                return;
            }
            pendingTargetPersonaId = targetPersonaId;
            if (activeSwitchTask is null && activeDialogueCount == 0 && Volatile.Read(ref activeChannel) is not null)
                shouldStartSwitch = true;
        }

        if (shouldStartSwitch)
            TryStartPendingPersonaSwitch();
    }

    // Persona settings page (2026-12-15): persona.json of the persona in use was edited. Agent Core reads it at
    // session.start, so the same persona is started again (after any reply in progress, like a persona switch).
    public void ReloadPersona(string personaId)
    {
        lock (personaGate)
        {
            if (!string.Equals(personaId, activePersonaId, StringComparison.Ordinal)) return;
            // A switch to another persona is already waiting: that session.start reads persona.json anyway.
            if (!string.IsNullOrEmpty(pendingTargetPersonaId) && !string.Equals(pendingTargetPersonaId, personaId, StringComparison.Ordinal)) return;
            pendingTargetPersonaId = personaId;
            personaReloadRequested = true;
        }
        TryStartPendingPersonaSwitch();
    }

    // Under personaGate: a session.start is needed (another persona, or a reload of the same one).
    private bool PendingSwitchNeeded() =>
        !string.IsNullOrEmpty(pendingTargetPersonaId) &&
        (personaReloadRequested || !string.Equals(pendingTargetPersonaId, activePersonaId, StringComparison.Ordinal));

    private void TryStartPendingPersonaSwitch()
    {
        TaskCompletionSource? completion = null;
        lock (personaGate)
        {
            if (activeSwitchTask is not null || activeDialogueCount > 0 || Volatile.Read(ref activeChannel) is null)
                return;
            if (!PendingSwitchNeeded())
            {
                pendingTargetPersonaId = null;
                personaReloadRequested = false;
                return;
            }

            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            activeSwitchTask = completion.Task;
        }

        _ = RunPersonaSwitchLoopAsync(completion).ContinueWith(
            t => log($"Persona switch loop failed: {t.Exception?.GetBaseException().Message}"),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private async Task RunPersonaSwitchLoopAsync(TaskCompletionSource completion)
    {
        try
        {
            while (true)
            {
                string targetPersonaId;
                IMessageChannel? channel;
                CancellationToken sessionToken;
                lock (personaGate)
                {
                    channel = Volatile.Read(ref activeChannel);
                    sessionToken = activeSessionToken;
                    if (channel is null || !PendingSwitchNeeded())
                    {
                        if (channel is not null) { pendingTargetPersonaId = null; personaReloadRequested = false; }
                        activeSwitchTask = null;
                        break;
                    }
                    targetPersonaId = pendingTargetPersonaId!;
                    // This session.start also reloads persona.json; a later reload request sets the flag again.
                    personaReloadRequested = false;
                }

                string memoryPath;
                try
                {
                    memoryPath = personaStore.EnsurePersonaDirectory(targetPersonaId);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    log($"Could not prepare persona '{targetPersonaId}': {ex.Message}");
                    lock (personaGate)
                    {
                        if (string.Equals(pendingTargetPersonaId, targetPersonaId, StringComparison.Ordinal))
                            pendingTargetPersonaId = null;
                        activeSwitchTask = null;
                    }
                    break;
                }

                log($"Switching persona to '{targetPersonaId}' via session.start.");
                Envelope reply;
                try
                {
                    reply = await channel.RequestAsync(
                        MessageTypes.SessionStart,
                        new SessionStartPayload
                        {
                            PersonaId = targetPersonaId,
                            MemoryPath = memoryPath,
                            ConversationId = defaultConversationId
                        },
                        SessionStartTimeout,
                        cancellationToken: sessionToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or OperationCanceledException)
                {
                    log($"Persona switch to '{targetPersonaId}' interrupted: {ex.Message}");
                    lock (personaGate)
                    {
                        // If the channel is still alive (e.g. timeout), stop retrying automatically; if disconnected, keep pending for reconnect.
                        if (ReferenceEquals(Volatile.Read(ref activeChannel), channel) &&
                            string.Equals(pendingTargetPersonaId, targetPersonaId, StringComparison.Ordinal))
                        {
                            pendingTargetPersonaId = null;
                        }
                        activeSwitchTask = null;
                    }
                    break;
                }

                if (reply.Type != MessageTypes.SessionStartAck)
                {
                    if (reply.Type == MessageTypes.Error)
                    {
                        ErrorPayload err = reply.ReadPayload<ErrorPayload>();
                        log($"session.start for '{targetPersonaId}' failed: {err.Code}: {err.Message}");
                    }
                    else
                    {
                        log($"Unexpected response '{reply.Type}' to session.start for '{targetPersonaId}'.");
                    }
                    lock (personaGate)
                    {
                        if (string.Equals(pendingTargetPersonaId, targetPersonaId, StringComparison.Ordinal))
                            pendingTargetPersonaId = null;
                        activeSwitchTask = null;
                    }
                    break;
                }

                string previousPersonaId;
                lock (personaGate)
                {
                    previousPersonaId = activePersonaId;
                    activePersonaId = targetPersonaId;
                    if (string.Equals(pendingTargetPersonaId, targetPersonaId, StringComparison.Ordinal))
                        pendingTargetPersonaId = null;
                }

                log(string.Equals(previousPersonaId, targetPersonaId, StringComparison.Ordinal)
                    ? $"Persona reloaded: {targetPersonaId}."
                    : $"Persona switched: {previousPersonaId} -> {targetPersonaId}.");
                if (mcpToolHost is not null)
                    await SendToolsChangedAsync(channel, sessionToken).ConfigureAwait(false);
                PersonaChanged?.Invoke(targetPersonaId);
            }
        }
        finally
        {
            lock (personaGate)
            {
                activeSwitchTask = null;
            }
            completion.TrySetResult();
        }
    }

    private async Task RelayStateAsync(IMessageChannel channel, string type, StatePayload payload, CancellationToken cancellationToken)
    {
        await stateRelayGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(Volatile.Read(ref activeChannel), channel)) return;
            await channel.SendAsync(MessageKind.Event, type, payload, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            log($"Could not relay {type} to Agent: {ex.Message}");
        }
        finally
        {
            stateRelayGate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { disposeCts.Cancel(); } catch (ObjectDisposedException) { }
        CompleteAllPendingTaskReports(displayed: false);
        runtimeBridge.StateSnapshotReceived -= OnUnityStateSnapshot;
        runtimeBridge.StateChangedReceived -= OnUnityStateChanged;
        runtimeBridge.CommandResultReceived -= OnUnityCommandResult;
        runtimeBridge.ConnectionChanged -= OnUnityConnectionChanged;
        if (mcpToolHost is not null)
            mcpToolHost.AvailableToolsChanged -= OnMcpToolsChanged;
        CancelAllActiveModelRequests();
        CancelAllActiveToolRequests();
        FailPendingDialogues("System Core is shutting down.");
        IMessageChannel? channelToDispose = Volatile.Read(ref activeChannel);
        if (channelToDispose is not null)
        {
            _ = channelToDispose.DisposeAsync().AsTask().ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
        disposeCts.Dispose();
        ProviderLease? activeToRetire;
        ProviderLease? pendingToRetire;
        lock (providerGate)
        {
            activeToRetire = activeProviderLease;
            pendingToRetire = pendingProviderLease;
            pendingProviderLease = null;
        }
        pendingToRetire?.Retire();
        activeToRetire?.Retire();
    }
}
