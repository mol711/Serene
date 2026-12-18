#nullable disable
using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace Serene.Shared.Contract
{
    // Unity's end of Pipe B (message-contract 3.1, 3.3, 8), kept free of UnityEngine so the .NET tests can
    // drive it. It connects to System Core, retries after 1, 2, 4, 8 and then every 10 seconds, and
    // exchanges hello before anything else. Events fire on a background thread: Unity queues them and
    // handles them in Update, because Unity APIs work only on the main thread (3.6).
    public sealed class RuntimeLinkClient : IDisposable
    {
        public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(5);
        static readonly int[] RetryDelaysMs = { 1000, 2000, 4000, 8000, 10000 };

        readonly string pipeName;
        readonly Action<string> log;
        readonly int[] retryDelaysMs;
        readonly DuplicateFilter duplicates = new DuplicateFilter();
        readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        MessageConnection current;
        Task loop;
        int disposed;

        public RuntimeLinkClient(string pipeName, Action<string> log = null, int[] retryDelaysMs = null)
        {
            if (string.IsNullOrWhiteSpace(pipeName)) throw new ArgumentException("A pipe name is required.", nameof(pipeName));
            this.pipeName = pipeName;
            this.log = log ?? (_ => { });
            this.retryDelaysMs = retryDelaysMs ?? RetryDelaysMs;
        }

        // After hello.ack. The receiver should send state.snapshot next.
        public event Action Connected;
        public event Action Disconnected;
        // Every message other than responses to this side's own requests.
        public event Action<Envelope> MessageReceived;

        public bool IsConnected => Volatile.Read(ref current) != null;

        public void Start()
        {
            if (loop != null) throw new InvalidOperationException("Already started.");
            loop = Task.Run(RunAsync);
        }

        // Returns false instead of throwing when not connected or when the pipe breaks while sending.
        public async Task<bool> TrySendAsync(string kind, string type, object payload, string correlationId = null)
        {
            MessageConnection connection = Volatile.Read(ref current);
            if (connection == null) return false;
            try
            {
                await connection.SendAsync(connection.Create(kind, type, payload, correlationId)).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                return false;
            }
        }

        public async Task<bool> TryRespondAsync(Envelope request, string type, object payload)
        {
            MessageConnection connection = Volatile.Read(ref current);
            if (connection == null) return false;
            try
            {
                await connection.RespondAsync(request, type, payload).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                return false;
            }
        }

        async Task RunAsync()
        {
            CancellationToken stop = lifetime.Token;
            int failures = 0;
            while (!stop.IsCancellationRequested)
            {
                bool connected = false;
                var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
                var connection = new MessageConnection(pipe, MessageSource.Unity, duplicates, log);
                Task reading = null;
                try
                {
                    // Blocking connect on this background thread; Mono's ConnectAsync is not relied upon.
                    pipe.Connect(500);
                    reading = connection.RunAsync(OnMessage, stop);
                    Envelope reply = await connection.RequestAsync(MessageTypes.Hello,
                        new HelloPayload { Role = PeerRoles.Unity, ContractVersion = ContractVersion.Current },
                        HelloTimeout, null, stop).ConfigureAwait(false);
                    if (reply.Type == MessageTypes.Error) throw new ContractErrorException(reply.ReadPayload<ErrorPayload>());
                    if (reply.Type != MessageTypes.HelloAck)
                        throw new InvalidDataException($"Expected hello.ack, got '{reply.Type}'.");
                    HelloPayload ack = reply.ReadPayload<HelloPayload>();
                    if (!ContractVersion.CanConnect(ack.ContractVersion))
                        throw new InvalidDataException($"System Core speaks contract {ack.ContractVersion}; this build speaks {ContractVersion.Current}.");

                    Volatile.Write(ref current, connection);
                    connected = true;
                    failures = 0;
                    log("Connected to System Core.");
                    Connected?.Invoke();
                    await reading.ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TimeoutException || ex is IOException || ex is ObjectDisposedException ||
                    ex is OperationCanceledException || ex is ContractErrorException || ex is InvalidDataException ||
                    ex is ContractFormatException || ex is UnauthorizedAccessException)
                {
                    if (!(ex is TimeoutException) && !stop.IsCancellationRequested) log("Pipe B: " + ex.Message);
                }
                finally
                {
                    Interlocked.CompareExchange(ref current, null, connection);
                    connection.Dispose();
                    if (reading != null)
                    {
                        try { await reading.ConfigureAwait(false); }
                        catch (Exception) { }
                    }
                    if (connected)
                    {
                        log("Disconnected from System Core.");
                        Disconnected?.Invoke();
                    }
                }

                if (stop.IsCancellationRequested) break;
                int delay = retryDelaysMs[Math.Min(failures, retryDelaysMs.Length - 1)];
                if (!connected) failures++;
                try { await Task.Delay(delay, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        Task OnMessage(Envelope envelope)
        {
            MessageReceived?.Invoke(envelope);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
            Volatile.Read(ref current)?.Dispose();
        }
    }
}
