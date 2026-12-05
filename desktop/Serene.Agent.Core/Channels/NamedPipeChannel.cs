#nullable enable
using System.IO;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Named pipe implementation of IMessageChannel (message-contract 3.2, 9), using MessageFraming over a PipeStream.
public sealed class NamedPipeChannel : MessageChannelBase
{
    private readonly Stream stream;

    public NamedPipeChannel(Stream stream, string source, DuplicateFilter? duplicates = null, Action<string>? log = null)
        : base(source, duplicates, log)
    {
        this.stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    protected override Task WriteBodyAsync(byte[] body, CancellationToken cancellationToken) =>
        MessageFraming.WriteAsync(stream, body, cancellationToken);

    protected override Task<byte[]?> ReadBodyAsync(CancellationToken cancellationToken) =>
        MessageFraming.ReadAsync(stream, cancellationToken)!;

    protected override void CloseTransport() => stream.Dispose();
}
