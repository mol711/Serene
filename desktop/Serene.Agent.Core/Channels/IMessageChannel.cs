#nullable enable
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Contract transport abstraction (message-contract 9): sends envelopes, receives envelopes and notifies disconnect.
// Implemented by NamedPipeChannel (real Pipe A) and InMemoryChannel (single-process development/test mode).
public interface IMessageChannel : IAsyncDisposable
{
    string Source { get; }
    bool IsDisposed { get; }
    event Action<string?>? Disconnected;

    Envelope Create(string kind, string type, object? payload, string? correlationId = null, string? replyTo = null);
    Task SendAsync(Envelope envelope, CancellationToken cancellationToken = default);
    Task<Envelope> SendAsync(string kind, string type, object? payload, string? correlationId = null, CancellationToken cancellationToken = default);
    Task RespondAsync(Envelope request, string type, object? payload, CancellationToken cancellationToken = default);
    Task SendErrorAsync(string code, string message, string? relatedId, CancellationToken cancellationToken = default);
    Task<Envelope> RequestAsync(string type, object? payload, TimeSpan timeout, string? correlationId = null, CancellationToken cancellationToken = default);
    Task<Envelope> SendRequestAsync(Envelope request, TimeSpan timeout, CancellationToken cancellationToken = default);
    Task RunAsync(Func<Envelope, Task> onMessage, CancellationToken cancellationToken = default);
}
