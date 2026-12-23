#nullable enable
using System.Collections.Concurrent;
using System.IO;
using Newtonsoft.Json.Linq;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Shared envelope protocol layer for both NamedPipeChannel and InMemoryChannel (message-contract 3, 4, 7, 9).
// Handles seq ordering under a write gate, JSON encoding/decoding, catalog validation, error replies,
// request/response correlation, duplicate filtering (with cached response replay per 7.1) and disconnect notification.
public abstract class MessageChannelBase : IMessageChannel
{
    private sealed record CachedResponse(string Type, JObject Payload, long StoredAt);

    private readonly string source;
    private readonly DuplicateFilter duplicates;
    private readonly Action<string> log;
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Envelope>> pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CachedResponse> cachedResponses = new(StringComparer.Ordinal);
    private readonly Queue<(string RequestId, long StoredAt)> cachedResponseOrder = new();
    private readonly object cacheGate = new();
    private long seq;
    private int disposed;
    private int disconnectNotified;

    protected MessageChannelBase(string source, DuplicateFilter? duplicates = null, Action<string>? log = null)
    {
        if (!MessageSource.IsKnown(source)) throw new ArgumentException("Unknown source.", nameof(source));
        this.source = source;
        this.duplicates = duplicates ?? new DuplicateFilter();
        this.log = log ?? (_ => { });
    }

    public string Source => source;
    public bool IsDisposed => Volatile.Read(ref disposed) != 0;
    public event Action<string?>? Disconnected;

    public Envelope Create(string kind, string type, object? payload, string? correlationId = null, string? replyTo = null) =>
        Envelope.Create(kind, type, source, 0, payload, correlationId, replyTo);

    public async Task SendAsync(Envelope envelope, CancellationToken cancellationToken = default)
    {
        if (envelope is null) throw new ArgumentNullException(nameof(envelope));
        if (IsDisposed) throw new ObjectDisposedException(GetType().Name);
        await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsDisposed) throw new ObjectDisposedException(GetType().Name);
            envelope.Seq = ++seq;
            envelope.SentAt = UnixTime.NowMilliseconds();
            byte[] encoded = ContractJson.Encode(envelope);
            if (encoded.Length > MessageFraming.MaxBodyBytes) throw new FrameTooLargeException(encoded.Length);
            await WriteBodyAsync(encoded, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            writeGate.Release();
        }
    }

    public async Task<Envelope> SendAsync(string kind, string type, object? payload, string? correlationId = null,
        CancellationToken cancellationToken = default)
    {
        Envelope envelope = Create(kind, type, payload, correlationId);
        await SendAsync(envelope, cancellationToken).ConfigureAwait(false);
        return envelope;
    }

    public async Task RespondAsync(Envelope request, string type, object? payload, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        Envelope response = Create(MessageKind.Response, type, payload, request.CorrelationId, request.Id);
        CacheResponse(request.Id, type, response.Payload);
        await SendAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public Task SendErrorAsync(string code, string message, string? relatedId, CancellationToken cancellationToken = default) =>
        SendAsync(Create(MessageKind.Event, MessageTypes.Error,
            new ErrorPayload { Code = code, Message = message, RelatedId = relatedId }), cancellationToken);

    public Task<Envelope> RequestAsync(string type, object? payload, TimeSpan timeout, string? correlationId = null,
        CancellationToken cancellationToken = default)
    {
        Envelope request = Create(MessageKind.Request, type, payload, correlationId);
        return SendRequestAsync(request, timeout, cancellationToken);
    }

    public async Task<Envelope> SendRequestAsync(Envelope request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        var reply = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[request.Id] = reply;
        try
        {
            await SendAsync(request, cancellationToken).ConfigureAwait(false);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task finished = await Task.WhenAny(reply.Task, Task.Delay(timeout, timer.Token)).ConfigureAwait(false);
            timer.Cancel();
            if (finished != reply.Task)
            {
                _ = reply.Task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException($"No response to {request.Type} within {timeout.TotalSeconds:0.#} s.");
            }
            return await reply.Task.ConfigureAwait(false);
        }
        finally
        {
            pending.TryRemove(request.Id, out _);
        }
    }

    public async Task RunAsync(Func<Envelope, Task> onMessage, CancellationToken cancellationToken = default)
    {
        string? disconnectReason = null;
        using (cancellationToken.Register(() => CloseInternal("cancelled")))
        {
            try
            {
                while (true)
                {
                    byte[]? body = await ReadBodyAsync(cancellationToken).ConfigureAwait(false);
                    if (body is null)
                    {
                        disconnectReason = "closed";
                        return;
                    }
                    Envelope? envelope = await TryDecodeAsync(body).ConfigureAwait(false);
                    if (envelope is null) continue;
                    if (!duplicates.TryAdd(envelope.Id))
                    {
                        if (envelope.Kind == MessageKind.Request && cachedResponses.TryGetValue(envelope.Id, out CachedResponse? cached))
                        {
                            log($"Replaying cached {cached.Type} for duplicate {envelope.Type} {envelope.Id}.");
                            await SendAsync(Create(MessageKind.Response, cached.Type, cached.Payload.DeepClone(),
                                envelope.CorrelationId, envelope.Id), cancellationToken).ConfigureAwait(false);
                        }
                        else
                        {
                            log($"Ignored duplicate {envelope.Type} {envelope.Id}.");
                        }
                        continue;
                    }
                    if (TryCompletePending(envelope)) continue;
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
            catch (Exception ex) when (IsDisposed && ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                disconnectReason ??= "disposed";
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                disconnectReason = ex.Message;
                log($"Channel closed: {ex.Message}");
            }
            finally
            {
                CloseInternal(disconnectReason ?? "closed");
            }
        }
    }

    protected abstract Task WriteBodyAsync(byte[] body, CancellationToken cancellationToken);
    protected abstract Task<byte[]?> ReadBodyAsync(CancellationToken cancellationToken);
    protected abstract void CloseTransport();

    private async Task<Envelope?> TryDecodeAsync(byte[] body)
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

    private bool TryCompletePending(Envelope envelope)
    {
        string? requestId = envelope.Kind == MessageKind.Response ? envelope.ReplyTo :
            envelope.Type == MessageTypes.Error && envelope.Payload["relatedId"] is JValue related && related.Type == JTokenType.String
                ? (string?)related : null;
        if (requestId is null || !pending.TryRemove(requestId, out TaskCompletionSource<Envelope>? waiter)) return false;
        waiter.TrySetResult(envelope);
        return true;
    }

    private void CacheResponse(string requestId, string type, JObject payload)
    {
        long now = UnixTime.NowMilliseconds();
        var entry = new CachedResponse(type, (JObject)payload.DeepClone(), now);
        lock (cacheGate)
        {
            cachedResponses[requestId] = entry;
            cachedResponseOrder.Enqueue((requestId, now));
            while (cachedResponseOrder.Count > 0 &&
                (cachedResponses.Count > DuplicateFilter.DefaultCapacity ||
                 now - cachedResponseOrder.Peek().StoredAt > DuplicateFilter.DefaultLifetimeMs))
            {
                var oldest = cachedResponseOrder.Dequeue();
                if (cachedResponses.TryGetValue(oldest.RequestId, out CachedResponse? current) && current.StoredAt == oldest.StoredAt)
                    cachedResponses.TryRemove(oldest.RequestId, out _);
            }
        }
    }

    private void FailPending()
    {
        foreach (string id in pending.Keys)
            if (pending.TryRemove(id, out TaskCompletionSource<Envelope>? waiter))
                waiter.TrySetException(new IOException("The channel closed before a response arrived."));
    }

    private void NotifyDisconnected(string? reason)
    {
        if (Interlocked.Exchange(ref disconnectNotified, 1) == 0)
            Disconnected?.Invoke(reason);
    }

    private void CloseInternal(string? reason)
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { CloseTransport(); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        FailPending();
        NotifyDisconnected(reason);
    }

    public ValueTask DisposeAsync()
    {
        CloseInternal("disposed");
        return ValueTask.CompletedTask;
    }
}
