#nullable enable
using System.IO;
using System.Text;
using System.Threading.Channels;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// In-process implementation of IMessageChannel (message-contract 9).
// Always serializes envelopes to UTF-8 JSON strings and passes the string across the channel
// (never object references), so contract serialization rules are exercised identically to NamedPipeChannel.
public sealed class InMemoryChannel : MessageChannelBase
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly ChannelWriter<string> outbound;
    private readonly ChannelReader<string> inbound;
    private readonly CancellationTokenSource readCts = new();

    private InMemoryChannel(string source, ChannelWriter<string> outbound, ChannelReader<string> inbound,
        DuplicateFilter? duplicates, Action<string>? log)
        : base(source, duplicates, log)
    {
        this.outbound = outbound;
        this.inbound = inbound;
    }

    public static (InMemoryChannel SideA, InMemoryChannel SideB) CreatePair(
        string sideASource = MessageSource.System,
        string sideBSource = MessageSource.Agent,
        Action<string>? sideALog = null,
        Action<string>? sideBLog = null,
        DuplicateFilter? sideADuplicates = null,
        DuplicateFilter? sideBDuplicates = null)
    {
        var aToB = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        var bToA = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        var a = new InMemoryChannel(sideASource, aToB.Writer, bToA.Reader, sideADuplicates, sideALog);
        var b = new InMemoryChannel(sideBSource, bToA.Writer, aToB.Reader, sideBDuplicates, sideBLog);
        return (a, b);
    }

    protected override async Task WriteBodyAsync(byte[] body, CancellationToken cancellationToken)
    {
        string json = StrictUtf8.GetString(body);
        try
        {
            await outbound.WriteAsync(json, cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException ex)
        {
            throw new IOException("The in-memory peer has closed.", ex);
        }
    }

    protected override async Task<byte[]?> ReadBodyAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(readCts.Token, cancellationToken);
        while (await inbound.WaitToReadAsync(linked.Token).ConfigureAwait(false))
        {
            if (inbound.TryRead(out string? json))
                return StrictUtf8.GetBytes(json);
        }
        return null;
    }

    protected override void CloseTransport()
    {
        outbound.TryComplete();
        readCts.Cancel();
    }
}
