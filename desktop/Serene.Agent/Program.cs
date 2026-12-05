#nullable enable
using System.IO;
using System.IO.Pipes;
using Serene.Agent.Core;
using Serene.Shared.Contract;

namespace Serene.Agent;

// Agent Core standalone host process (message-contract 3.1, 8).
// Connects to System Core's Pipe A (passed via --pipe <name>) and exits as soon as Pipe A closes.
internal static class Program
{
    private const int ConnectTimeoutMs = 10000;

    private static async Task<int> Main(string[] args)
    {
        if (!TryParsePipeName(args, out string? pipeName))
        {
            Console.Error.WriteLine("usage: Serene.Agent --pipe <pipe-name>");
            return 2;
        }

        using var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            shutdown.Cancel();
        };

        void Log(string message) => Console.Error.WriteLine($"[Agent] {message}");

        try
        {
            var pipe = new NamedPipeClientStream(".", pipeName!, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(ConnectTimeoutMs, shutdown.Token).ConfigureAwait(false);

            await using var channel = new NamedPipeChannel(pipe, MessageSource.Agent, log: Log);
            var host = new AgentCoreHost(DialogueResponderFactory.CreateFromEnvironment(log: Log), log: Log);
            await host.RunAsync(channel, shutdown.Token).ConfigureAwait(false);
            return 0;
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or ContractErrorException or InvalidDataException)
        {
            Log($"Stopped: {ex.Message}");
            return 1;
        }
    }

    private static bool TryParsePipeName(string[] args, out string? pipeName)
    {
        pipeName = null;
        if (args.Length == 1 && !args[0].StartsWith("--", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(args[0]))
        {
            pipeName = args[0];
            return true;
        }
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--pipe" && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                pipeName = args[i + 1];
                return true;
            }
        }
        return false;
    }
}
