#nullable enable
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// System Core's end of Pipe B (message-contract 3.1, 3.3, 3.4, 5.2, 8). It listens on the fixed pipe name,
// accepts one Unity at a time, keeps a copy of Unity's state and sends character.command messages.
// Events fire on a background thread; the window marshals them to the UI thread.
[SupportedOSPlatform("windows")]
internal sealed class RuntimeLinkServer : IAsyncDisposable
{
    public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan AcceptTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultRosterSetTimeout = TimeSpan.FromSeconds(30);

    private readonly string pipeName;
    private readonly Action<string> log;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DuplicateFilter duplicates = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<CommandResultPayload>> firstResults = new(StringComparer.Ordinal);
    private readonly StateMirror state = new();
    private NamedPipeServerStream? listening;
    private MessageConnection? connection;
    private string? peerContractVersion;
    private Task? acceptLoop;
    private int disposed;

    public RuntimeLinkServer(string pipeName, Action<string>? log = null)
    {
        this.pipeName = pipeName;
        this.log = log ?? (_ => { });
    }

    public event Action<bool>? ConnectionChanged;
    public event Action? StateUpdated;
    public event Action<StatePayload>? StateSnapshotReceived;
    public event Action<StatePayload>? StateChangedReceived;
    // Every command.result, including completed / cancelled / failed after accepted.
    public event Action<CommandResultPayload>? CommandResultReceived;
    // room.touched (contract version 1.11): the user clicked the clock or the desk papers in the wallpaper.
    public event Action<RoomTouchedPayload>? RoomTouchedReceived;
    public event Action<string>? VersionMismatchDetected;

    public bool IsConnected => Volatile.Read(ref connection) is not null;
    public string? PeerContractVersion => Volatile.Read(ref peerContractVersion);
    public StatePayload? State => state.Read();

    // Creates the first pipe instance before returning, so a second running app is detected here (3.1).
    public void Start()
    {
        if (acceptLoop is not null) throw new InvalidOperationException("Already started.");
        try { listening = CreateInstance(); }
        catch (UnauthorizedAccessException ex) { throw new RuntimeLinkUnavailableException(pipeName, ex); }
        catch (IOException ex) { throw new RuntimeLinkUnavailableException(pipeName, ex); }
        acceptLoop = Task.Run(AcceptLoopAsync);
    }

    // Created through CreateNamedPipeW because .NET does not set PIPE_REJECT_REMOTE_CLIENTS (checked
    // 2026-12-04: a .NET server pipe accepted a client over \\localhost\pipe\...). The pipe refuses network
    // clients, grants access to the current user only (like PipeOptions.CurrentUserOnly) and refuses to share
    // its name with another process (FILE_FLAG_FIRST_PIPE_INSTANCE) (message-contract 3.1, 3.4).
    // Unity's Mono client cannot pass CurrentUserOnly itself, so the check lives here.
    private NamedPipeServerStream CreateInstance()
    {
        const uint PipeAccessDuplex = 0x3, FileFlagOverlapped = 0x40000000, FileFlagFirstPipeInstance = 0x80000;
        const uint PipeTypeByte = 0x0, PipeReadModeByte = 0x0, PipeWait = 0x0, PipeRejectRemoteClients = 0x8;
        const int ErrorAccessDenied = 5;
        SecurityIdentifier user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("No current user SID.");
        var descriptor = new RawSecurityDescriptor($"O:{user.Value}D:P(A;;GA;;;{user.Value})");
        byte[] binary = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(binary, 0);
        GCHandle pinned = GCHandle.Alloc(binary, GCHandleType.Pinned);
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = pinned.AddrOfPinnedObject(),
                InheritHandle = 0
            };
            SafePipeHandle handle = CreateNamedPipeW(@"\\.\pipe\" + pipeName,
                PipeAccessDuplex | FileFlagOverlapped | FileFlagFirstPipeInstance,
                PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients, 1, 0, 0, 0, ref attributes);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                if (error == ErrorAccessDenied) throw new UnauthorizedAccessException($"Pipe '{pipeName}' is owned by another process.");
                throw new IOException($"Could not create pipe '{pipeName}' (Win32 error {error}).", error);
            }
            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally { pinned.Free(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances,
        uint outBufferSize, uint inBufferSize, uint defaultTimeout, ref SecurityAttributes securityAttributes);

    private async Task AcceptLoopAsync()
    {
        CancellationToken stop = lifetime.Token;
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try { pipe = listening ?? CreateInstance(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log("Pipe B could not listen: " + ex.Message);
                try { await Task.Delay(1000, stop); } catch (OperationCanceledException) { return; }
                continue;
            }
            listening = null;
            try
            {
                await pipe.WaitForConnectionAsync(stop);
                await ServeAsync(pipe, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                log("Pipe B: " + ex.Message);
            }
            finally
            {
                await pipe.DisposeAsync();
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        var link = new MessageConnection(pipe, MessageSource.System, duplicates, log);
        var hello = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool greeted = false;
        string? greetedVersion = null;

        async Task OnMessage(Envelope message)
        {
            if (!greeted)
            {
                if (message.Type != MessageTypes.Hello)
                {
                    await link.SendErrorAsync(ErrorCodes.InvalidMessage, "Send hello first.", message.Id);
                    return;
                }
                HelloPayload peer = message.ReadPayload<HelloPayload>();
                if (peer.Role != PeerRoles.Unity || !ContractVersion.CanConnect(peer.ContractVersion))
                {
                    string mismatch = $"Unity speaks contract {peer.ContractVersion} as '{peer.Role}'; System Core speaks {ContractVersion.Current}.";
                    await link.SendErrorAsync(ErrorCodes.VersionMismatch, mismatch, message.Id);
                    VersionMismatchDetected?.Invoke(mismatch);
                    hello.TrySetResult(false);
                    return;
                }
                await link.RespondAsync(message, MessageTypes.HelloAck,
                    new HelloPayload { Role = MessageSource.System, ContractVersion = ContractVersion.Current });
                greetedVersion = peer.ContractVersion;
                greeted = true;
                // Publish connection before returning so an immediately following state.snapshot sees IsConnected == true.
                Volatile.Write(ref peerContractVersion, greetedVersion);
                Volatile.Write(ref connection, link);
                hello.TrySetResult(true);
                return;
            }
            switch (message.Type)
            {
                case MessageTypes.StateSnapshot:
                    StatePayload snapshot = message.ReadPayload<StatePayload>();
                    state.ApplySnapshot(message.Seq, snapshot);
                    StateUpdated?.Invoke();
                    StateSnapshotReceived?.Invoke(snapshot);
                    break;
                case MessageTypes.StateChanged:
                    StatePayload change = message.ReadPayload<StatePayload>();
                    if (state.ApplyChange(message.Seq, change))
                    {
                        StateUpdated?.Invoke();
                        StateChangedReceived?.Invoke(change);
                    }
                    else log($"Dropped state.changed #{message.Seq} that arrived before a snapshot.");
                    break;
                case MessageTypes.CommandResult:
                    CommandResultPayload result = message.ReadPayload<CommandResultPayload>();
                    if (result.CommandId is not null && firstResults.TryRemove(result.CommandId, out var waiter)) waiter.TrySetResult(result);
                    CommandResultReceived?.Invoke(result);
                    break;
                case MessageTypes.RoomTouched:
                    RoomTouchedReceived?.Invoke(message.ReadPayload<RoomTouchedPayload>());
                    break;
                case MessageTypes.Error:
                    ErrorPayload error = message.ReadPayload<ErrorPayload>();
                    log($"Unity reported {error.Code}: {error.Message}");
                    break;
                default:
                    await link.SendErrorAsync(ErrorCodes.InvalidMessage, $"System Core does not accept '{message.Type}' from Unity.", message.Id);
                    break;
            }
        }

        Task reading = link.RunAsync(OnMessage, stop);
        bool notifiedConnected = false;
        try
        {
            Task first = await Task.WhenAny(hello.Task, reading, Task.Delay(HelloTimeout, stop));
            if (first != hello.Task || !hello.Task.Result)
            {
                if (first != hello.Task) log("Unity did not send hello in time.");
                link.Dispose();
                await reading;
                return;
            }

            notifiedConnected = true;
            ConnectionChanged?.Invoke(true);
            await reading;
        }
        finally
        {
            Volatile.Write(ref connection, null);
            Volatile.Write(ref peerContractVersion, null);
            state.Clear();
            foreach (string id in firstResults.Keys)
                if (firstResults.TryRemove(id, out var waiter)) waiter.TrySetResult(Unavailable(id));
            link.Dispose();
            if (notifiedConnected)
            {
                ConnectionChanged?.Invoke(false);
                StateUpdated?.Invoke();
            }
        }
    }

    // Sends character.command and returns its first result (accepted, rejected or failed). Without Unity,
    // returns failed / unity_unavailable (8). Throws TimeoutException after AcceptTimeout (7.1).
    public async Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs? args, string? decisionId = null,
        string? correlationId = null, CancellationToken cancellationToken = default, string? commandId = null)
    {
        MessageConnection? link = Volatile.Read(ref connection);
        if (link is null) return Unavailable(commandId);
        var payload = new CharacterCommandPayload { DecisionId = decisionId, Verb = verb, Args = args ?? new CharacterCommandArgs() };
        Envelope command = link.Create(MessageKind.Command, MessageTypes.CharacterCommand, payload, correlationId);
        if (!string.IsNullOrEmpty(commandId)) command.Id = commandId;
        payload.CommandId = command.Id;
        command.Payload = ContractJson.ToPayload(payload);
        var result = new TaskCompletionSource<CommandResultPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        firstResults[command.Id] = result;
        try
        {
            try { await link.SendAsync(command, cancellationToken); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { return Unavailable(command.Id); }
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task finished = await Task.WhenAny(result.Task, Task.Delay(AcceptTimeout, timer.Token));
            timer.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            if (finished != result.Task) throw new TimeoutException($"Unity did not answer {verb} within {AcceptTimeout.TotalSeconds:0} s.");
            return await result.Task;
        }
        finally { firstResults.TryRemove(command.Id, out _); }
    }

    public async Task<bool> RequestStateAsync()
    {
        MessageConnection? link = Volatile.Read(ref connection);
        if (link is null) return false;
        try
        {
            await link.SendAsync(MessageKind.Request, MessageTypes.StateRequest, null);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { return false; }
    }

    public async Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default)
    {
        MessageConnection? link = Volatile.Read(ref connection);
        if (link is null) return false;
        try
        {
            await link.SendAsync(MessageKind.Event, MessageTypes.AgentStopped, null, cancellationToken: cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { return false; }
    }

    // Sends roster.set and waits for roster.set.result (message-contract 5.2, 5.8, contract version 1.3).
    public async Task<RosterSyncResponse> SendRosterSetAsync(
        RosterSetPayload payload,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        if (payload is null) throw new ArgumentNullException(nameof(payload));
        MessageConnection? link = Volatile.Read(ref connection);
        if (link is null)
            return new RosterSyncResponse(UnityUnavailable: true, Result: null, ProtocolError: null, TimedOut: false);

        try
        {
            Envelope reply = await link.RequestAsync(
                MessageTypes.RosterSet,
                payload,
                timeout ?? DefaultRosterSetTimeout,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (reply.Type == MessageTypes.RosterSetResult)
                return new RosterSyncResponse(false, reply.ReadPayload<RosterSetResultPayload>(), null, false);
            if (reply.Type == MessageTypes.Error)
                return new RosterSyncResponse(false, null, reply.ReadPayload<ErrorPayload>(), false);
            return new RosterSyncResponse(
                false,
                null,
                new ErrorPayload { Code = ErrorCodes.InvalidMessage, Message = $"Unexpected response '{reply.Type}'." },
                false);
        }
        catch (TimeoutException)
        {
            return new RosterSyncResponse(false, null, null, TimedOut: true);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return new RosterSyncResponse(UnityUnavailable: true, Result: null, ProtocolError: null, TimedOut: false);
        }
    }

    private static CommandResultPayload Unavailable(string? commandId) => new()
    {
        CommandId = commandId,
        Status = ResultStatus.Failed,
        Reason = ResultReasons.UnityUnavailable
    };

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        Volatile.Read(ref connection)?.Dispose();
        if (listening is not null) await listening.DisposeAsync();
        if (acceptLoop is not null)
        {
            try { await acceptLoop; }
            catch (OperationCanceledException) { }
        }
        lifetime.Dispose();
    }
}

// Result of a Pipe B roster.set request (message-contract 5.8).
internal sealed record RosterSyncResponse(
    bool UnityUnavailable,
    RosterSetResultPayload? Result,
    ErrorPayload? ProtocolError,
    bool TimedOut);

// Another app already owns Pipe B (3.1: the second app shows a message and exits).
internal sealed class RuntimeLinkUnavailableException : Exception
{
    public RuntimeLinkUnavailableException(string pipeName, Exception inner)
        : base($"Pipe '{pipeName}' is already in use. Another copy of the app may be running.", inner) { }
}
