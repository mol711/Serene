#nullable enable
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Agent Core's gateway to System Core's MCP tool host over Pipe A (message-contract 5.1, 5.7).
public interface IToolClient
{
    Task<ToolResultPayload> CallToolAsync(
        string conversationId,
        string name,
        string argumentsJson,
        string? correlationId = null,
        CancellationToken cancellationToken = default);
}

// Sends tool.call requests over IMessageChannel and returns the tool.result payload.
public sealed class PipeToolClient : IToolClient
{
    // Approval (up to 60 s) + execution (up to 30 s) + pipe grace margin.
    public static readonly TimeSpan DefaultPipeTimeout = TimeSpan.FromSeconds(100);

    private readonly IMessageChannel channel;
    private readonly TimeSpan pipeTimeout;
    private readonly Action<string> log;

    public PipeToolClient(
        IMessageChannel channel,
        TimeSpan? pipeTimeout = null,
        Action<string>? log = null)
    {
        this.channel = channel ?? throw new ArgumentNullException(nameof(channel));
        this.pipeTimeout = pipeTimeout is { Ticks: > 0 } value ? value : DefaultPipeTimeout;
        this.log = log ?? (_ => { });
    }

    public async Task<ToolResultPayload> CallToolAsync(
        string conversationId,
        string name,
        string argumentsJson,
        string? correlationId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return new ToolResultPayload
            {
                Status = ToolResultStatus.Failed,
                Reason = "invalid_tool_name"
            };
        }

        var payload = new ToolCallPayload
        {
            ConversationId = conversationId ?? string.Empty,
            Name = name,
            ArgumentsJson = string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson
        };

        Envelope request = channel.Create(MessageKind.Request, MessageTypes.ToolCall, payload, correlationId);
        try
        {
            Envelope response = await channel.SendRequestAsync(request, pipeTimeout, cancellationToken).ConfigureAwait(false);
            if (response.Type == MessageTypes.ToolResult)
                return response.ReadPayload<ToolResultPayload>();

            if (response.Type == MessageTypes.Error)
            {
                ErrorPayload error = response.ReadPayload<ErrorPayload>();
                return new ToolResultPayload
                {
                    Status = ToolResultStatus.Failed,
                    Reason = error.Code,
                    Text = error.Message
                };
            }

            return new ToolResultPayload
            {
                Status = ToolResultStatus.Failed,
                Reason = "unexpected_response",
                Text = $"Unexpected response '{response.Type}' to tool.call."
            };
        }
        catch (TimeoutException)
        {
            log($"tool.call '{name}' timed out on Pipe A.");
            return new ToolResultPayload
            {
                Status = ToolResultStatus.Timeout,
                Reason = "pipe_timeout"
            };
        }
    }
}
