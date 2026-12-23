#nullable enable
using System.IO;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Agent Core's gateway to System Core's Model Provider over Pipe A (message-contract 5.1, 5.6).
public interface IModelClient
{
    Task<ModelGenerateResultPayload> GenerateAsync(
        IReadOnlyList<ModelMessage> messages,
        int timeoutMs,
        string? correlationId = null,
        CancellationToken cancellationToken = default);
}

// Raised by IDialogueResponder when model.generate returns a classified §5.6 error.
public sealed class ModelGenerationException : Exception
{
    public ModelGenerationException(ModelError error)
        : base(BuildMessage(error))
    {
        Error = error ?? throw new ArgumentNullException(nameof(error));
    }

    public ModelError Error { get; }

    private static string BuildMessage(ModelError? error)
    {
        if (error is null) return ModelErrorCodes.ProviderError;
        string code = string.IsNullOrWhiteSpace(error.Code) ? ModelErrorCodes.ProviderError : error.Code;
        return string.IsNullOrWhiteSpace(error.Message) ? code : $"{code}: {error.Message}";
    }
}

// Sends model.generate over IMessageChannel and issues model.cancel if cancelled or timed out.
public sealed class PipeModelClient : IModelClient
{
    // Allow System Core's own timeoutMs timer to return model.generate.result(timeout) before Agent gives up on the pipe.
    private static readonly TimeSpan PipeGracePeriod = TimeSpan.FromSeconds(5);

    private readonly IMessageChannel channel;
    private readonly Action<string> log;

    public PipeModelClient(IMessageChannel channel, Action<string>? log = null)
    {
        this.channel = channel ?? throw new ArgumentNullException(nameof(channel));
        this.log = log ?? (_ => { });
    }

    public async Task<ModelGenerateResultPayload> GenerateAsync(
        IReadOnlyList<ModelMessage> messages,
        int timeoutMs,
        string? correlationId = null,
        CancellationToken cancellationToken = default)
    {
        if (messages is null) throw new ArgumentNullException(nameof(messages));
        int effectiveTimeoutMs = timeoutMs > 0 ? timeoutMs : ModelGeneratePayload.DefaultTimeoutMs;

        var payload = new ModelGeneratePayload
        {
            Messages = messages.ToList(),
            TimeoutMs = effectiveTimeoutMs
        };

        Envelope request = channel.Create(MessageKind.Request, MessageTypes.ModelGenerate, payload, correlationId);
        TimeSpan waitLimit = TimeSpan.FromMilliseconds(effectiveTimeoutMs) + PipeGracePeriod;

        try
        {
            Envelope response = await channel.SendRequestAsync(request, waitLimit, cancellationToken).ConfigureAwait(false);
            if (response.Type == MessageTypes.ModelGenerateResult)
                return response.ReadPayload<ModelGenerateResultPayload>();

            if (response.Type == MessageTypes.Error)
            {
                ErrorPayload error = response.ReadPayload<ErrorPayload>();
                return new ModelGenerateResultPayload
                {
                    Error = new ModelError
                    {
                        Code = ModelErrorCodes.ProviderError,
                        ProviderCode = error.Code,
                        Message = error.Message
                    }
                };
            }

            return new ModelGenerateResultPayload
            {
                Error = new ModelError
                {
                    Code = ModelErrorCodes.ProviderError,
                    ProviderCode = "unexpected_response",
                    Message = $"Unexpected response '{response.Type}' to model.generate."
                }
            };
        }
        catch (TimeoutException)
        {
            await TrySendCancelAsync(request.Id, correlationId).ConfigureAwait(false);
            return new ModelGenerateResultPayload
            {
                Error = new ModelError
                {
                    Code = ModelErrorCodes.Timeout,
                    ProviderCode = "pipe_timeout",
                    Message = $"model.generate timed out after {effectiveTimeoutMs} ms."
                }
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await TrySendCancelAsync(request.Id, correlationId).ConfigureAwait(false);
            return new ModelGenerateResultPayload
            {
                Error = new ModelError
                {
                    Code = ModelErrorCodes.Cancelled,
                    ProviderCode = "cancelled",
                    Message = "Generation was cancelled."
                }
            };
        }
    }

    private async Task TrySendCancelAsync(string targetId, string? correlationId)
    {
        if (channel.IsDisposed) return;
        try
        {
            log($"Sending model.cancel for {targetId}.");
            await channel.SendAsync(
                MessageKind.Command,
                MessageTypes.ModelCancel,
                new ModelCancelPayload { TargetId = targetId },
                correlationId,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Pipe already closed; System Core cancels active generations on disconnect (message-contract 8).
        }
    }
}
