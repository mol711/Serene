using System.IO.Pipes;
using System.Runtime.InteropServices;
using Serene.Diagnostics;
using Serene.Shared.Contract;

// server <pipe> : the System Core side. Listens with the options System Core will use and answers each client
//                 connection with the probe phases until a client sends probe.quit or 60 s pass without one.
// client <pipe> : the same client modes as the Unity runner, on .NET 10, as a baseline.
// link [pipe] [hold-seconds] : System Core's real Pipe B server (RuntimeLinkServer). Waits for a running Unity (Play mode
//                 or a built renderer) and checks hello, state and expression commands (message-contract 5.2).
// act <verb> [furnitureId] [...] : sends body/expression commands or agent.stopped and logs results + state changes.
// watch [--hold <sec>] [--pipe <name>] : listens on Pipe B and prints timestamped state.snapshot and state.changed.
if (args.Length >= 1 && args[0] == "link")
    return await RuntimeLinkCheck.Run(args.Length > 1 ? args[1] : Serene.Shared.RuntimeContract.ResolvePipeName(),
        args.Length > 2 ? int.Parse(args[2]) : 3);
if (args.Length >= 1 && args[0] == "act")
    return await ActionProbe.Run(args[1..]);
if (args.Length >= 1 && args[0] == "watch")
    return await WatchProbe.Run(args[1..]);
if (args.Length != 2 || (args[0] != "server" && args[0] != "client"))
{
    Console.Error.WriteLine("usage: PipeProbe server|client <pipe-name> | link [pipe-name] | act <verb> [furnitureId] [--decision <id>] [--hold <sec>] [--then <verb> [furnitureId] --after <sec>] | watch [--hold <sec>] [--pipe <name>]");
    return 2;
}
Console.WriteLine($"PIPE_PROBE_RUNTIME side={args[0]} framework={RuntimeInformation.FrameworkDescription} os={RuntimeInformation.OSDescription}");
var report = new PipeDuplexProbe.Report();
if (args[0] == "server") await Serve(args[1], report);
else await Connect(args[1], report);
foreach (string line in report.Lines) Console.WriteLine(line);
Console.WriteLine("PIPE_PROBE_DONE");
return 0;

static async Task Serve(string name, PipeDuplexProbe.Report report)
{
    while (true)
    {
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
        using (var idle = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
        {
            try { await server.WaitForConnectionAsync(idle.Token); }
            catch (OperationCanceledException) { report.Add("server", "wait", false, 60000, "No client connected within 60 s."); return; }
        }
        string mode = "unknown";
        try
        {
            Envelope first = await PipeDuplexProbe.ReadFirst(server);
            if (first.Type == PipeDuplexProbe.QuitType) return;
            mode = (string)first.Payload["mode"];
            await PipeDuplexProbe.RunServer(server, "server:" + mode, report);
        }
        catch (Exception ex)
        {
            report.Add("server:" + mode, "start", false, 0, ex.GetType().Name + ": " + ex.Message);
        }
        // Disposing the server end breaks the pipe, which also releases a client stuck in blocking I/O.
    }
}

static async Task Connect(string name, PipeDuplexProbe.Report report)
{
    var modes = new (string Mode, PipeOptions Options)[]
    {
        ("async", PipeOptions.Asynchronous),
        ("async_current_user_only", PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly),
        ("blocking", PipeOptions.None),
    };
    foreach (var (mode, options) in modes)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, options);
            client.Connect(10000);
            await PipeDuplexProbe.RunClient(client, (options & PipeOptions.Asynchronous) == 0, mode, report);
        }
        catch (Exception ex)
        {
            report.Add(mode, "connect", false, 0, ex.GetType().Name + ": " + ex.Message);
        }
        await Task.Delay(500);
    }
    using var quit = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
    quit.Connect(10000);
    await PipeDuplexProbe.SendQuit(quit, false);
}
