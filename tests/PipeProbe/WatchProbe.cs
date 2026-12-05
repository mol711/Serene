using System.Globalization;
using Serene.Desktop;
using Serene.Shared;
using Serene.Shared.Contract;

// Listens on Pipe B and prints timestamped state.snapshot / state.changed messages from Unity.
// Usage: PipeProbe watch [--hold <sec>] [--pipe <name>]
static class WatchProbe
{
    sealed class Options
    {
        public double? HoldSeconds;
        public string PipeName;
    }

    public static async Task<int> Run(string[] args)
    {
        if (!TryParse(args, out Options options, out string error))
        {
            if (error != null) Console.Error.WriteLine(error);
            PrintUsage();
            return 2;
        }

        string pipe = options.PipeName ?? RuntimeContract.ResolvePipeName();
        var consoleGate = new object();
        void Log(string kind, string text)
        {
            lock (consoleGate)
            {
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {kind}: {text}");
            }
        }

        using var cancel = new CancellationTokenSource();
        void OnCancelKeyPress(object sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            cancel.Cancel();
        }
        Console.CancelKeyPress += OnCancelKeyPress;

        try
        {
            await using var server = new RuntimeLinkServer(pipe, message => Log("log", message));
            int snapshots = 0;
            int changes = 0;
            var firstConnected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            server.ConnectionChanged += connected =>
            {
                Log(connected ? "connected" : "disconnected", connected ? "Unity connected" : "Unity disconnected");
                if (connected) firstConnected.TrySetResult(true);
            };

            server.StateSnapshotReceived += snapshot =>
            {
                int n = Interlocked.Increment(ref snapshots);
                Log($"state.snapshot #{n}", FormatSnapshot(snapshot));
            };

            server.StateChangedReceived += change =>
            {
                int n = Interlocked.Increment(ref changes);
                Log($"state.changed #{n}", FormatChange(change));
            };

            server.CommandResultReceived += result =>
            {
                string detail = $"cmd={result.CommandId} status={result.Status}" +
                    (result.Reason != null ? $" reason={result.Reason}" : "") +
                    (result.FurnitureId != null ? $" furnitureId={result.FurnitureId}" : "");
                Log("command.result", detail);
            };

            server.Start();
            Log("listening", $"pipe={pipe} hold={(options.HoldSeconds.HasValue ? options.HoldSeconds.Value.ToString("0.###", CultureInfo.InvariantCulture) + "s" : "until Ctrl+C")}");

            using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token))
            {
                connectTimeout.CancelAfter(TimeSpan.FromMinutes(5));
                try
                {
                    await firstConnected.Task.WaitAsync(connectTimeout.Token);
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    Log("error", "Unity did not connect within 5 minutes.");
                    return 1;
                }
                catch (OperationCanceledException)
                {
                    Log("done", $"snapshots={Volatile.Read(ref snapshots)} changes={Volatile.Read(ref changes)}");
                    return 0;
                }
            }

            try
            {
                if (options.HoldSeconds.HasValue)
                    await Task.Delay(TimeSpan.FromSeconds(options.HoldSeconds.Value), cancel.Token);
                else
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancel.Token);
            }
            catch (OperationCanceledException) { }

            Log("done", $"snapshots={Volatile.Read(ref snapshots)} changes={Volatile.Read(ref changes)}");
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= OnCancelKeyPress;
        }
    }

    static string FormatSnapshot(StatePayload s)
    {
        if (s == null) return "(null)";
        CharacterState c = s.Character;
        RoomState r = s.Room;
        int count = s.Furniture?.Count ?? 0;
        return $"room={r?.Id ?? "null"} editingFurniture={Bool(r?.EditingFurniture)} " +
            $"action={c?.Action ?? "null"} expr={c?.Expression ?? "null"} seat={c?.SeatFurnitureId ?? "null"} " +
            $"controlledBy={c?.ControlledBy ?? "null"} model={c?.ModelId ?? "null"} " +
            $"furniture={count} [{FormatFurnitureList(s.Furniture)}]";
    }

    static string FormatChange(StatePayload change)
    {
        if (change == null) return "(null)";
        var parts = new List<string>(3);
        if (change.Room != null)
            parts.Add($"room={change.Room.Id ?? "null"} editingFurniture={Bool(change.Room.EditingFurniture)}");
        if (change.Character != null)
        {
            CharacterState c = change.Character;
            parts.Add($"character(action={c.Action ?? "null"} expr={c.Expression ?? "null"} seat={c.SeatFurnitureId ?? "null"} controlledBy={c.ControlledBy ?? "null"})");
        }
        if (change.Furniture != null)
            parts.Add($"furniture=[{FormatFurnitureList(change.Furniture)}]");
        return parts.Count == 0 ? "(empty)" : string.Join(" | ", parts);
    }

    static string FormatFurnitureList(List<FurnitureState> items)
    {
        if (items == null || items.Count == 0) return "";
        return string.Join(", ", items.Select(f =>
        {
            string caps = f.Capabilities == null || f.Capabilities.Count == 0 ? "-" : string.Join("+", f.Capabilities);
            return $"{f.FurnitureId}({caps},occ={Bool(f.Occupied)})";
        }));
    }

    static string Bool(bool? value) => value == true ? "true" : "false";

    static bool TryParse(string[] args, out Options options, out string error)
    {
        options = null;
        error = null;
        var result = new Options();
        int i = 0;
        while (i < args.Length)
        {
            string flag = args[i++];
            switch (flag)
            {
                case "--hold":
                    if (i >= args.Length || !double.TryParse(args[i++], NumberStyles.Float, CultureInfo.InvariantCulture, out double hold) || hold < 0)
                    {
                        error = "--hold requires a non-negative number of seconds.";
                        return false;
                    }
                    result.HoldSeconds = hold;
                    break;
                case "--pipe":
                    if (i >= args.Length)
                    {
                        error = "--pipe requires a value.";
                        return false;
                    }
                    result.PipeName = args[i++];
                    break;
                default:
                    error = $"Unknown option '{flag}'.";
                    return false;
            }
        }
        options = result;
        return true;
    }

    static void PrintUsage()
    {
        Console.Error.WriteLine("usage: PipeProbe watch [--hold <sec>] [--pipe <name>]");
    }
}
