using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using Newtonsoft.Json.Linq;
using Serene.Desktop;
using Serene.Shared.Contract;

// Pipe B over real named pipes: the System Core server (desktop) against the Unity-side client logic
// (message-contract 3, 5.2, 5.3, 7, 8). Unity itself is checked separately with the Editor.
static class RuntimeLinkTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("link duplicate filter keeps 1,000 ids for 10 minutes", Sync(DuplicateFilterLimits)),
        ("link state mirror drops stale changes and merges furniture", Sync(StateMirrorRules)),
        ("link connection answers bad, unknown and duplicate messages", ConnectionErrors),
        ("link connection keeps frames and seq intact under concurrent sends", ConcurrentSends),
        ("link connection request times out and fails on close", RequestTimeoutAndClose),
        ("link Unity client and System Core exchange hello, state and commands", EndToEnd),
        ("link reconnect replaces the state and second app cannot listen", ReconnectAndSecondInstance),
        ("link client keeps retrying until System Core starts", ClientRetries),
        ("link server refuses another major version and requires hello first", HandshakeRules),
        ("link command without Unity fails and unanswered command times out", CommandFailures),
        ("link server delivers agent.stopped event to Unity", AgentStoppedDelivery),
        ("link server refuses a client that comes over the network path", RemoteClientRefused),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }
    static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); } catch (T ex) { return ex; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    static string NewPipeName() => "roomapp-tests-" + Guid.NewGuid().ToString("N");

    static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(20);
        }
    }

    static StatePayload Snapshot(string expression = Expressions.Neutral, string seat = null) => new()
    {
        Character = new CharacterState { Action = seat == null ? CharacterActions.Idle : CharacterActions.Sitting, Expression = expression, SeatFurnitureId = seat, ControlledBy = ControlledBy.None, ModelId = "sendagaya-shino", ObservedAt = 1 },
        Room = new RoomState { Id = "cozy", ObservedAt = 1 },
        Furniture = new List<FurnitureState>
        {
            new() { FurnitureId = "chair-01", Capabilities = new List<string> { FurnitureCapabilities.Seat }, Occupied = seat == "chair-01", ObservedAt = 1 },
            new() { FurnitureId = "desk-01", Capabilities = new List<string>(), ObservedAt = 1 },
        }
    };

    static void DuplicateFilterLimits()
    {
        long now = 0;
        var filter = new DuplicateFilter(3, 1000, () => now);
        Check(filter.TryAdd("a") && filter.TryAdd("b") && !filter.TryAdd("a"));
        Check(filter.TryAdd("c") && filter.TryAdd("d") && filter.Count == 3, "Capacity bounds the memory");
        Check(filter.TryAdd("a"), "The oldest id is forgotten past capacity");
        now = 1001;
        Check(filter.TryAdd("b") && filter.Count == 1, "Ids older than the lifetime are forgotten");
        var defaults = new DuplicateFilter();
        for (int i = 0; i < 1000; i++) Check(defaults.TryAdd("id" + i));
        Check(!defaults.TryAdd("id0") && defaults.TryAdd("id1000") && defaults.TryAdd("id0"));
    }

    static void StateMirrorRules()
    {
        var mirror = new StateMirror();
        var changed = new StatePayload { Character = new CharacterState { Expression = Expressions.Happy } };
        Check(!mirror.ApplyChange(3, changed) && !mirror.HasState, "A change before any snapshot is dropped");
        mirror.ApplySnapshot(5, Snapshot());
        Check(!mirror.ApplyChange(4, changed) && mirror.Read().Character.Expression == Expressions.Neutral, "Older change is dropped");
        Check(mirror.ApplyChange(6, changed));
        StatePayload state = mirror.Read();
        Check(state.Character.Expression == Expressions.Happy && state.Room.Id == "cozy" && state.Furniture.Count == 2, "Only the character group was replaced");
        mirror.ApplyChange(7, new StatePayload { Furniture = new List<FurnitureState> { new() { FurnitureId = "chair-01", Occupied = true }, new() { FurnitureId = "lamp-01" } } });
        state = mirror.Read();
        Check(state.Furniture.Count == 3 && state.Furniture.Single(f => f.FurnitureId == "chair-01").Occupied && state.Furniture[0].FurnitureId == "chair-01");
        state.Character.Expression = "mutated";
        Check(mirror.Read().Character.Expression == Expressions.Happy, "Readers get a copy");
        mirror.ApplySnapshot(1, Snapshot());
        Check(mirror.Read().Furniture.Count == 2, "A snapshot replaces everything");
        mirror.Clear();
        Check(!mirror.HasState && mirror.Read() == null && !mirror.ApplyChange(9, changed));
    }

    // A connected server/client pipe pair, each wrapped in a MessageConnection.
    sealed class Pair : IAsyncDisposable
    {
        public NamedPipeServerStream ServerPipe;
        public NamedPipeClientStream ClientPipe;
        public MessageConnection Server;
        public MessageConnection Client;

        public static async Task<Pair> Create()
        {
            string name = NewPipeName();
            var pair = new Pair { ServerPipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous) };
            Task wait = pair.ServerPipe.WaitForConnectionAsync();
            pair.ClientPipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pair.ClientPipe.ConnectAsync(5000);
            await wait;
            pair.Server = new MessageConnection(pair.ServerPipe, MessageSource.System);
            pair.Client = new MessageConnection(pair.ClientPipe, MessageSource.Unity);
            return pair;
        }

        public ValueTask DisposeAsync()
        {
            Server.Dispose();
            Client.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    static async Task ConnectionErrors()
    {
        await using Pair pair = await Pair.Create();
        var serverGot = new ConcurrentQueue<Envelope>();
        var clientGot = new ConcurrentQueue<Envelope>();
        Task serverLoop = pair.Server.RunAsync(e => { serverGot.Enqueue(e); return Task.CompletedTask; });
        Task clientLoop = pair.Client.RunAsync(e => { clientGot.Enqueue(e); return Task.CompletedTask; });

        // Raw frames from the "client" side: not JSON, unknown type, wrong kind for a known type.
        await MessageFraming.WriteAsync(pair.ClientPipe, Encoding.UTF8.GetBytes("not json"));
        Envelope unknown = Envelope.Create(MessageKind.Event, "character.gesture_started", MessageSource.Unity, 1, null);
        await MessageFraming.WriteAsync(pair.ClientPipe, ContractJson.Encode(unknown));
        Envelope wrongKind = Envelope.Create(MessageKind.Request, MessageTypes.StateSnapshot, MessageSource.Unity, 2, Snapshot());
        await MessageFraming.WriteAsync(pair.ClientPipe, ContractJson.Encode(wrongKind));
        // The same event twice: handled once.
        Envelope state = Envelope.Create(MessageKind.Event, MessageTypes.StateChanged, MessageSource.Unity, 3, new StatePayload());
        await MessageFraming.WriteAsync(pair.ClientPipe, ContractJson.Encode(state));
        await MessageFraming.WriteAsync(pair.ClientPipe, ContractJson.Encode(state));

        await WaitUntil(() => clientGot.Count >= 3 && serverGot.Count >= 1, "error replies");
        await Task.Delay(200);
        var errors = clientGot.Select(e => e.ReadPayload<ErrorPayload>()).ToList();
        Check(clientGot.All(e => e.Type == MessageTypes.Error && e.Source == MessageSource.System));
        Check(errors.Count == 3, "Exactly three errors: " + errors.Count);
        Check(errors[0].Code == ErrorCodes.InvalidMessage && errors[0].RelatedId == null);
        Check(errors[1].Code == ErrorCodes.UnknownType && errors[1].RelatedId == unknown.Id);
        Check(errors[2].Code == ErrorCodes.InvalidMessage && errors[2].RelatedId == wrongKind.Id);
        Check(serverGot.Count == 1 && serverGot.Single().Id == state.Id, "Duplicate delivered once");
        Check(!serverLoop.IsCompleted && !clientLoop.IsCompleted, "Errors keep the connection open");
    }

    static async Task ConcurrentSends()
    {
        await using Pair pair = await Pair.Create();
        var got = new ConcurrentQueue<Envelope>();
        Task loop = pair.Server.RunAsync(e => { got.Enqueue(e); return Task.CompletedTask; });
        const int Writers = 8, PerWriter = 200;
        await Task.WhenAll(Enumerable.Range(0, Writers).Select(w => Task.Run(async () =>
        {
            for (int i = 0; i < PerWriter; i++)
                await pair.Client.SendAsync(MessageKind.Event, MessageTypes.StateChanged,
                    new StatePayload { Room = new RoomState { Id = $"{w}-{i}-" + new string('x', i % 10 == 0 ? 300_000 : i * 7 % 3000) } });
        })));
        await WaitUntil(() => got.Count == Writers * PerWriter, "all messages", 30000);
        long[] seqs = got.Select(e => e.Seq).ToArray();
        Check(seqs.SequenceEqual(Enumerable.Range(1, Writers * PerWriter).Select(i => (long)i)), "seq is 1..N in arrival order");
        foreach (int w in Enumerable.Range(0, Writers))
        {
            var mine = got.Select(e => e.ReadPayload<StatePayload>().Room.Id).Where(id => id.StartsWith(w + "-")).Select(id => int.Parse(id.Split('-')[1])).ToList();
            Check(mine.SequenceEqual(Enumerable.Range(0, PerWriter)), "Each writer's messages stay in order");
        }
    }

    static async Task RequestTimeoutAndClose()
    {
        await using Pair pair = await Pair.Create();
        Task serverLoop = pair.Server.RunAsync(_ => Task.CompletedTask); // never answers
        Task clientLoop = pair.Client.RunAsync(_ => Task.CompletedTask);
        await ThrowsAsync<TimeoutException>(() => pair.Client.RequestAsync(MessageTypes.Hello, new HelloPayload(), TimeSpan.FromMilliseconds(200)));
        Task<Envelope> waiting = pair.Client.RequestAsync(MessageTypes.Hello, new HelloPayload(), TimeSpan.FromSeconds(10));
        await Task.Delay(100);
        pair.Server.Dispose();
        await ThrowsAsync<IOException>(() => waiting);
        await clientLoop; // the other end closed: the loop ends normally
        await ThrowsAsync<ObjectDisposedException>(() => pair.Server.SendAsync(MessageKind.Event, MessageTypes.AgentStopped, null));
    }

    // A stand-in for Unity: answers commands the way RuntimePipeClient does and sends state on connect.
    sealed class FakeUnity : IDisposable
    {
        public readonly RuntimeLinkClient Link;
        public readonly ConcurrentQueue<Envelope> Received = new();
        public volatile string Expression = Expressions.Neutral;
        public volatile bool Silent;
        public int Connects;

        public FakeUnity(string pipe, int[] delays = null)
        {
            Link = new RuntimeLinkClient(pipe, null, delays ?? new[] { 50, 100 });
            Link.Connected += () =>
            {
                Interlocked.Increment(ref Connects);
                _ = Link.TrySendAsync(MessageKind.Event, MessageTypes.StateSnapshot, Snapshot(Expression));
            };
            Link.MessageReceived += message =>
            {
                Received.Enqueue(message);
                if (message.Type != MessageTypes.CharacterCommand || Silent) return;
                var command = message.ReadPayload<CharacterCommandPayload>();
                _ = Answer(command);
            };
        }

        async Task Answer(CharacterCommandPayload command)
        {
            if (command.Verb != CommandVerbs.ExpressionSet || !Expressions.IsKnown(command.Args?.Expression))
            {
                await Link.TrySendAsync(MessageKind.Event, MessageTypes.CommandResult, new CommandResultPayload { CommandId = command.CommandId, Status = ResultStatus.Failed, Reason = ResultReasons.NotPossible });
                return;
            }
            Expression = command.Args.Expression;
            await Link.TrySendAsync(MessageKind.Event, MessageTypes.CommandResult, new CommandResultPayload { CommandId = command.CommandId, Status = ResultStatus.Accepted });
            await Link.TrySendAsync(MessageKind.Event, MessageTypes.StateChanged, new StatePayload { Character = new CharacterState { Action = CharacterActions.Idle, Expression = Expression, ControlledBy = ControlledBy.None, ObservedAt = 2 } });
            await Link.TrySendAsync(MessageKind.Event, MessageTypes.CommandResult, new CommandResultPayload { CommandId = command.CommandId, Status = ResultStatus.Completed });
        }

        public void Start() => Link.Start();
        public void Dispose() => Link.Dispose();
    }

    static async Task EndToEnd()
    {
        string pipe = NewPipeName();
        await using var server = new RuntimeLinkServer(pipe);
        var results = new ConcurrentQueue<CommandResultPayload>();
        var connections = new ConcurrentQueue<bool>();
        server.CommandResultReceived += results.Enqueue;
        server.ConnectionChanged += connections.Enqueue;
        server.Start();
        using var unity = new FakeUnity(pipe);
        unity.Start();
        await WaitUntil(() => server.IsConnected && unity.Link.IsConnected, "hello");
        await WaitUntil(() => server.State != null, "snapshot");
        Check(server.State.Room.Id == "cozy" && server.State.Furniture.Count == 2 && server.State.Character.Expression == Expressions.Neutral);

        CommandResultPayload first = await server.SendCommandAsync(CommandVerbs.ExpressionSet, new CharacterCommandArgs { Expression = Expressions.Happy }, "d-1", "c-1");
        Check(first.Status == ResultStatus.Accepted && first.CommandId != null, "First result is accepted: " + first.Status);
        await WaitUntil(() => results.Any(r => r.CommandId == first.CommandId && r.Status == ResultStatus.Completed), "completed");
        await WaitUntil(() => server.State?.Character.Expression == Expressions.Happy, "state.changed");
        Check(server.State.Furniture.Count == 2, "The change kept the furniture");

        Envelope command = unity.Received.First(e => e.Type == MessageTypes.CharacterCommand);
        var payload = command.ReadPayload<CharacterCommandPayload>();
        Check(command.Kind == MessageKind.Command && command.Source == MessageSource.System && command.CorrelationId == "c-1");
        Check(payload.CommandId == command.Id && payload.DecisionId == "d-1" && payload.Args.DurationMs == null);

        CommandResultPayload failed = await server.SendCommandAsync(CommandVerbs.ActionSitAt, null);
        Check(failed.Status == ResultStatus.Failed && failed.Reason == ResultReasons.NotPossible);

        Check(await server.RequestStateAsync());
        await WaitUntil(() => unity.Received.Any(e => e.Type == MessageTypes.StateRequest), "state.request");
        Check(connections.SequenceEqual(new[] { true }));
    }

    static async Task ReconnectAndSecondInstance()
    {
        string pipe = NewPipeName();
        await using var server = new RuntimeLinkServer(pipe);
        server.Start();
        await using (var second = new RuntimeLinkServer(pipe))
        {
            try { second.Start(); throw new Exception("A second server must not listen on the same name."); }
            catch (RuntimeLinkUnavailableException) { }
        }

        var first = new FakeUnity(pipe) { Expression = Expressions.Sad };
        first.Start();
        await WaitUntil(() => server.State?.Character.Expression == Expressions.Sad, "first snapshot");
        first.Dispose();
        await WaitUntil(() => !server.IsConnected && server.State == null, "disconnect clears the copy");

        using var again = new FakeUnity(pipe) { Expression = Expressions.Surprised };
        again.Start();
        await WaitUntil(() => server.IsConnected && server.State?.Character.Expression == Expressions.Surprised, "second snapshot");
    }

    // message-contract 3.4: Pipe B is local only. .NET does not set PIPE_REJECT_REMOTE_CLIENTS, so the server
    // creates the pipe itself. "localhost" makes the client go through the SMB redirector like a remote
    // machine would. When the Server service (LanmanServer) is stopped the attempt fails earlier for that
    // reason instead, and this test passes without exercising the flag.
    static async Task RemoteClientRefused()
    {
        string pipe = NewPipeName();
        await using var server = new RuntimeLinkServer(pipe);
        server.Start();
        Exception refused = null;
        try
        {
            using var client = new NamedPipeClientStream("localhost", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            client.Connect(2000);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is TimeoutException) { refused = ex; }
        Check(refused != null, @"A client over \\localhost\pipe must be refused.");
        Check(!server.IsConnected);

        using var local = new FakeUnity(pipe);
        local.Start();
        await WaitUntil(() => server.IsConnected && server.State != null, "local client still connects");
    }

    static async Task ClientRetries()
    {
        string pipe = NewPipeName();
        using var unity = new FakeUnity(pipe, new[] { 100, 200, 400 });
        unity.Start();
        await Task.Delay(700); // several failed attempts with no server
        Check(!unity.Link.IsConnected);
        await using var server = new RuntimeLinkServer(pipe);
        server.Start();
        await WaitUntil(() => server.IsConnected && server.State != null, "connect after server start", 5000);
        Check(unity.Connects == 1);
    }

    static async Task HandshakeRules()
    {
        string pipe = NewPipeName();
        await using var server = new RuntimeLinkServer(pipe);
        server.Start();

        // Another major version: error version_mismatch, then the server hangs up.
        using (var raw = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await raw.ConnectAsync(5000);
            var link = new MessageConnection(raw, MessageSource.Unity);
            Task loop = link.RunAsync(_ => Task.CompletedTask);
            Envelope reply = await link.RequestAsync(MessageTypes.Hello, new HelloPayload { Role = PeerRoles.Unity, ContractVersion = "2.0" }, TimeSpan.FromSeconds(5));
            Check(reply.Type == MessageTypes.Error && reply.ReadPayload<ErrorPayload>().Code == ErrorCodes.VersionMismatch);
            await loop.WaitAsync(TimeSpan.FromSeconds(5));
            Check(!server.IsConnected);
        }

        // Something before hello is refused, then a newer minor version is accepted.
        using (var raw = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await raw.ConnectAsync(5000);
            var got = new ConcurrentQueue<Envelope>();
            var link = new MessageConnection(raw, MessageSource.Unity);
            Task loop = link.RunAsync(e => { got.Enqueue(e); return Task.CompletedTask; });
            Envelope early = await link.SendAsync(MessageKind.Event, MessageTypes.StateSnapshot, Snapshot());
            await WaitUntil(() => got.Any(e => e.Type == MessageTypes.Error), "error for message before hello");
            Check(got.Single().ReadPayload<ErrorPayload>().RelatedId == early.Id && !server.IsConnected);
            Envelope ack = await link.RequestAsync(MessageTypes.Hello, new HelloPayload { Role = PeerRoles.Unity, ContractVersion = "1.11" }, TimeSpan.FromSeconds(5));
            Check(ack.Type == MessageTypes.HelloAck && ack.ReadPayload<HelloPayload>().ContractVersion == ContractVersion.Current);
            await WaitUntil(() => server.IsConnected, "connected after hello");
            link.Dispose();
            await WaitUntil(() => !server.IsConnected, "disconnect");
        }

        // Silence after connecting: dropped after the hello timeout.
        using (var raw = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await raw.ConnectAsync(5000);
            var buffer = new byte[1];
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int read = await raw.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Check(read == 0 && clock.Elapsed >= RuntimeLinkServer.HelloTimeout - TimeSpan.FromMilliseconds(500), "Closed after the hello timeout");
        }
    }

    static async Task CommandFailures()
    {
        string pipe = NewPipeName();
        await using var server = new RuntimeLinkServer(pipe);
        server.Start();
        CommandResultPayload none = await server.SendCommandAsync(CommandVerbs.ExpressionSet, new CharacterCommandArgs { Expression = Expressions.Happy });
        Check(none.Status == ResultStatus.Failed && none.Reason == ResultReasons.UnityUnavailable);

        using var unity = new FakeUnity(pipe) { Silent = true };
        unity.Start();
        await WaitUntil(() => server.IsConnected, "connect");
        await ThrowsAsync<TimeoutException>(() => server.SendCommandAsync(CommandVerbs.ExpressionSet, new CharacterCommandArgs { Expression = Expressions.Happy }));

        // A command waiting when Unity drops is answered with unity_unavailable instead of hanging.
        Task<CommandResultPayload> waiting = server.SendCommandAsync(CommandVerbs.ExpressionSet, new CharacterCommandArgs { Expression = Expressions.Sad });
        await Task.Delay(200);
        unity.Dispose();
        CommandResultPayload dropped = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Check(dropped.Status == ResultStatus.Failed && dropped.Reason == ResultReasons.UnityUnavailable);
    }

    static async Task AgentStoppedDelivery()
    {
        string pipe = NewPipeName();
        await using var server = new RuntimeLinkServer(pipe);
        server.Start();
        Check(!await server.SendAgentStoppedAsync(), "Sending without Unity returns false");

        using var unity = new FakeUnity(pipe);
        unity.Start();
        await WaitUntil(() => server.IsConnected, "connect");
        Check(await server.SendAgentStoppedAsync());
        await WaitUntil(() => unity.Received.Any(e => e.Type == MessageTypes.AgentStopped), "agent.stopped");
        Envelope stopped = unity.Received.First(e => e.Type == MessageTypes.AgentStopped);
        Check(stopped.Kind == MessageKind.Event && stopped.Source == MessageSource.System);
    }
}
