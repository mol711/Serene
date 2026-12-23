#nullable disable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Serene.Shared.Contract
{
    // One connected pipe (message-contract 3, 4, 7). Thread-safe sending with one seq per connection,
    // a receive loop that answers malformed and unknown messages, drops duplicates and routes responses
    // to the request that is waiting for them. Used by System Core, Agent Core and Unity alike.
    public sealed class MessageConnection : IDisposable
    {
        readonly Stream stream;
        readonly string source;
        readonly Action<string> log;
        readonly DuplicateFilter duplicates;
        readonly SemaphoreSlim writeGate = new SemaphoreSlim(1, 1);
        readonly ConcurrentDictionary<string, TaskCompletionSource<Envelope>> pending =
            new ConcurrentDictionary<string, TaskCompletionSource<Envelope>>(StringComparer.Ordinal);
        long seq;
        int disposed;

        public MessageConnection(Stream stream, string source, DuplicateFilter duplicates = null, Action<string> log = null)
        {
            this.stream = stream ?? throw new ArgumentNullException(nameof(stream));
            if (!MessageSource.IsKnown(source)) throw new ArgumentException("Unknown source.", nameof(source));
            this.source = source;
            this.duplicates = duplicates ?? new DuplicateFilter();
            this.log = log ?? (_ => { });
        }

        public string Source => source;
        public bool IsDisposed => Volatile.Read(ref disposed) != 0;

        // Builds an envelope from this side. Its seq is assigned when it is sent.
        public Envelope Create(string kind, string type, object payload, string correlationId = null, string replyTo = null) =>
            Envelope.Create(kind, type, source, 0, payload, correlationId, replyTo);

        // Seq is assigned under the write lock, so numbers reach the pipe in order. A write is never
        // cancelled half way (that would corrupt the framing); cancellation only stops waiting for the lock.
        public async Task SendAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            if (IsDisposed) throw new ObjectDisposedException(nameof(MessageConnection));
            await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                envelope.Seq = ++seq;
                envelope.SentAt = UnixTime.NowMilliseconds();
                await MessageFraming.WriteAsync(stream, ContractJson.Encode(envelope)).ConfigureAwait(false);
            }
            finally
            {
                writeGate.Release();
            }
        }

        public async Task<Envelope> SendAsync(string kind, string type, object payload, string correlationId = null,
            CancellationToken cancellationToken = default)
        {
            Envelope envelope = Create(kind, type, payload, correlationId);
            await SendAsync(envelope, cancellationToken).ConfigureAwait(false);
            return envelope;
        }

        public Task RespondAsync(Envelope request, string type, object payload) =>
            SendAsync(Create(MessageKind.Response, type, payload, request.CorrelationId, request.Id));

        public Task SendErrorAsync(string code, string message, string relatedId) =>
            SendAsync(Create(MessageKind.Event, MessageTypes.Error, new ErrorPayload { Code = code, Message = message, RelatedId = relatedId }));

        // Sends a request and waits for its response, or for an "error" whose relatedId names it.
        // Throws TimeoutException, or IOException when the connection closes first.
        public async Task<Envelope> RequestAsync(string type, object payload, TimeSpan timeout, string correlationId = null,
            CancellationToken cancellationToken = default)
        {
            Envelope request = Create(MessageKind.Request, type, payload, correlationId);
            var reply = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[request.Id] = reply;
            try
            {
                await SendAsync(request, cancellationToken).ConfigureAwait(false);
                using (var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    Task finished = await Task.WhenAny(reply.Task, Task.Delay(timeout, timer.Token)).ConfigureAwait(false);
                    timer.Cancel();
                    if (finished != reply.Task)
                    {
                        _ = reply.Task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                        cancellationToken.ThrowIfCancellationRequested();
                        throw new TimeoutException($"No response to {type} within {timeout.TotalSeconds:0.#} s.");
                    }
                }
                return await reply.Task.ConfigureAwait(false);
            }
            finally
            {
                pending.TryRemove(request.Id, out _);
            }
        }

        // Reads until the other end closes the pipe (returns normally) or the connection is disposed.
        // Requests, commands and events go to onMessage one at a time, in arrival order.
        public async Task RunAsync(Func<Envelope, Task> onMessage, CancellationToken cancellationToken = default)
        {
            using (cancellationToken.Register(Dispose))
            {
                try
                {
                    while (true)
                    {
                        byte[] body = await MessageFraming.ReadAsync(stream).ConfigureAwait(false);
                        if (body == null) return;
                        Envelope envelope = await TryDecodeAsync(body).ConfigureAwait(false);
                        if (envelope == null) continue;
                        if (!duplicates.TryAdd(envelope.Id))
                        {
                            log($"Ignored duplicate {envelope.Type} {envelope.Id}.");
                            continue;
                        }
                        if (TryCompletePending(envelope)) continue;
                        if (envelope.Kind == MessageKind.Response)
                        {
                            log($"Ignored {envelope.Type} for unknown request {envelope.ReplyTo}.");
                            continue;
                        }
                        try
                        {
                            await onMessage(envelope).ConfigureAwait(false);
                        }
                        catch (ContractFormatException ex)
                        {
                            await SendErrorAsync(ErrorCodes.InvalidMessage, ex.Message, envelope.Id).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception ex) when (IsDisposed && (ex is IOException || ex is ObjectDisposedException || ex is OperationCanceledException))
                {
                    // Closed from this side.
                }
                finally
                {
                    FailPending();
                }
            }
        }

        async Task<Envelope> TryDecodeAsync(byte[] body)
        {
            Envelope envelope;
            try
            {
                envelope = ContractJson.Decode(body);
            }
            catch (ContractFormatException ex)
            {
                log("Invalid message: " + ex.Message);
                await SendErrorAsync(ErrorCodes.InvalidMessage, ex.Message, ex.RelatedId).ConfigureAwait(false);
                return null;
            }
            if (!MessageCatalog.TryGet(envelope.Type, out MessageCatalog.Entry entry))
            {
                // Minor-version tolerance (3.3): answer, keep the connection.
                await SendErrorAsync(ErrorCodes.UnknownType, $"Unknown type '{envelope.Type}'.", envelope.Id).ConfigureAwait(false);
                return null;
            }
            if (entry.Kind != envelope.Kind)
            {
                await SendErrorAsync(ErrorCodes.InvalidMessage, $"'{envelope.Type}' must be a {entry.Kind}.", envelope.Id).ConfigureAwait(false);
                return null;
            }
            return envelope;
        }

        bool TryCompletePending(Envelope envelope)
        {
            string requestId = envelope.Kind == MessageKind.Response ? envelope.ReplyTo :
                envelope.Type == MessageTypes.Error && envelope.Payload["relatedId"] is JValue related && related.Type == JTokenType.String
                    ? (string)related : null;
            if (requestId == null || !pending.TryRemove(requestId, out TaskCompletionSource<Envelope> waiter)) return false;
            waiter.TrySetResult(envelope);
            return true;
        }

        void FailPending()
        {
            foreach (string id in pending.Keys)
                if (pending.TryRemove(id, out TaskCompletionSource<Envelope> waiter))
                    waiter.TrySetException(new IOException("The connection closed before a response arrived."));
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { stream.Dispose(); }
            catch (IOException) { }
            FailPending();
        }
    }

    // An "error" message received in answer to a request.
    public sealed class ContractErrorException : Exception
    {
        public ContractErrorException(ErrorPayload error)
            : base($"{error?.Code}: {error?.Message}")
        {
            Error = error;
        }

        public ErrorPayload Error { get; }
    }
}
