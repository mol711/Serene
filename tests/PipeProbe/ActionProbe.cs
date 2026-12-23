using System.Collections.Concurrent;
using System.Globalization;
using Serene.Desktop;
using Serene.Shared;
using Serene.Shared.Contract;

// Drives Unity through RuntimeLinkServer for A6 manual checks:
// PipeProbe act <verb> [furnitureId] [--decision <id>] [--hold <sec>] [--then <verb> [furnitureId] --after <sec>]
static class ActionProbe
{
    sealed class CommandSpec
    {
        public string Verb;
        public string Target;
    }

    sealed class Options
    {
        public CommandSpec Primary;
        public CommandSpec FollowUp;
        public string DecisionId;
        public double? HoldSeconds;
        public double AfterSeconds = 1.0;
        public double? LingerSeconds;
        public string InitialExpression;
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

        await using var server = new RuntimeLinkServer(pipe, message => Log("log", message));
        var expectedCommands = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var finalCounts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        int duplicateFinals = 0;
        bool snapshotPrinted = false;

        server.StateUpdated += () =>
        {
            StatePayload s = server.State;
            if (s == null)
            {
                Log("state.cleared", "disconnected");
                return;
            }
            CharacterState c = s.Character;
            if (!snapshotPrinted)
            {
                snapshotPrinted = true;
                int seats = s.Furniture?.Count(f => f.Capabilities?.Contains(FurnitureCapabilities.Seat) == true) ?? 0;
                Log("state.snapshot",
                    $"room={s.Room?.Id} model={c?.ModelId} action={c?.Action} expr={c?.Expression} seat={c?.SeatFurnitureId ?? "null"} controlledBy={c?.ControlledBy} furniture={s.Furniture?.Count ?? 0} seats={seats}");
                return;
            }
            Log("state.changed",
                $"action={c?.Action} expr={c?.Expression} seat={c?.SeatFurnitureId ?? "null"} controlledBy={c?.ControlledBy}");
        };

        server.CommandResultReceived += result =>
        {
            bool isFinal = ResultStatus.IsFinal(result.Status);
            int finalCount = 0;
            if (isFinal && result.CommandId != null)
            {
                finalCount = finalCounts.AddOrUpdate(result.CommandId, 1, (_, n) => n + 1);
                if (finalCount > 1) Interlocked.Increment(ref duplicateFinals);
            }
            string detail = $"cmd={result.CommandId} status={result.Status}" +
                (result.Reason != null ? $" reason={result.Reason}" : "") +
                (result.FurnitureId != null ? $" furnitureId={result.FurnitureId}" : "") +
                (finalCount > 1 ? $" DUPLICATE_FINAL=#{finalCount}" : "");
            Log("command.result", detail);
        };

        server.Start();
        Log("listening", $"pipe={pipe}");

        if (!await Until(() => server.IsConnected && server.State != null, TimeSpan.FromMinutes(5)))
        {
            Log("error", "Unity did not connect and send state.snapshot within 5 minutes.");
            return 1;
        }

        if (!string.IsNullOrEmpty(options.InitialExpression))
        {
            CommandResultPayload exprResult = await server.SendCommandAsync(
                CommandVerbs.ExpressionSet,
                new CharacterCommandArgs { Expression = options.InitialExpression },
                options.DecisionId);
            Log("sent", $"expression.set expr={options.InitialExpression} decision={options.DecisionId ?? "null"} first={exprResult.Status}");
        }

        double defaultHold = options.Primary.Verb == MessageTypes.AgentStopped ? 4.0 : 30.0;
        TimeSpan holdLimit = TimeSpan.FromSeconds(options.HoldSeconds ?? defaultHold);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        bool primaryWasCommand = options.Primary.Verb != MessageTypes.AgentStopped;
        CommandResultPayload primaryFirst = null;
        if (!primaryWasCommand)
        {
            bool sent = await server.SendAgentStoppedAsync();
            Log("sent", $"agent.stopped ok={sent}");
        }
        else
        {
            primaryFirst = await SendSpecAsync(server, options.Primary, options.DecisionId, expectedCommands);
            Log("sent", $"{options.Primary.Verb} target={options.Primary.Target ?? "null"} decision={options.DecisionId ?? "null"} first={primaryFirst.Status}");
        }

        if (options.FollowUp != null && (!primaryWasCommand || primaryFirst?.Status == ResultStatus.Accepted))
        {
            TimeSpan after = TimeSpan.FromSeconds(options.AfterSeconds);
            if (after > TimeSpan.Zero) await Task.Delay(after);
            if (options.FollowUp.Verb == MessageTypes.AgentStopped)
            {
                bool sent = await server.SendAgentStoppedAsync();
                Log("sent", $"agent.stopped ok={sent}");
            }
            else
            {
                CommandResultPayload followFirst = await SendSpecAsync(server, options.FollowUp, options.DecisionId, expectedCommands);
                Log("sent", $"{options.FollowUp.Verb} target={options.FollowUp.Target ?? "null"} decision={options.DecisionId ?? "null"} first={followFirst.Status}");
            }
        }

        bool AllCommandsFinal() =>
            expectedCommands.Keys.All(id => finalCounts.TryGetValue(id, out int count) && count >= 1);

        if (expectedCommands.Count > 0)
        {
            while (!AllCommandsFinal() && clock.Elapsed < holdLimit)
                await Task.Delay(50);
        }

        double linger = options.LingerSeconds ??
            (options.Primary.Verb == MessageTypes.AgentStopped || options.FollowUp?.Verb == MessageTypes.AgentStopped ? 3.0 : 0.0);
        if (linger > 0)
        {
            TimeSpan remaining = holdLimit - clock.Elapsed;
            TimeSpan wait = TimeSpan.FromSeconds(linger);
            if (options.HoldSeconds.HasValue && wait > remaining) wait = remaining;
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
        }

        int totalFinals = finalCounts.Values.Sum();
        Log("done", $"commands={expectedCommands.Count} finals={totalFinals} duplicate_finals={Volatile.Read(ref duplicateFinals)}");
        return Volatile.Read(ref duplicateFinals) == 0 && (expectedCommands.Count == 0 || AllCommandsFinal()) ? 0 : 1;
    }

    static async Task<CommandResultPayload> SendSpecAsync(RuntimeLinkServer server, CommandSpec spec, string decisionId,
        ConcurrentDictionary<string, byte> expectedCommands)
    {
        CharacterCommandArgs args = spec.Verb switch
        {
            CommandVerbs.ExpressionSet => new CharacterCommandArgs { Expression = spec.Target ?? Expressions.Happy },
            CommandVerbs.ActionGesture => new CharacterCommandArgs { Name = spec.Target },
            _ => new CharacterCommandArgs { FurnitureId = spec.Target }
        };
        CommandResultPayload first = await server.SendCommandAsync(spec.Verb, args, decisionId);
        if (first.CommandId != null) expectedCommands[first.CommandId] = 0;
        return first;
    }

    static bool TryParse(string[] args, out Options options, out string error)
    {
        options = null;
        error = null;
        if (args.Length == 0)
        {
            error = "Missing <verb>.";
            return false;
        }

        var result = new Options { Primary = new CommandSpec() };
        int i = 0;
        if (args[i].StartsWith("--", StringComparison.Ordinal))
        {
            error = $"Expected <verb>, got '{args[i]}'.";
            return false;
        }
        result.Primary.Verb = args[i++];
        if (i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal))
            result.Primary.Target = args[i++];

        while (i < args.Length)
        {
            string flag = args[i++];
            switch (flag)
            {
                case "--decision":
                    if (i >= args.Length) { error = "--decision requires a value."; return false; }
                    result.DecisionId = args[i++];
                    break;
                case "--hold":
                    if (i >= args.Length || !double.TryParse(args[i++], NumberStyles.Float, CultureInfo.InvariantCulture, out double hold) || hold < 0)
                    {
                        error = "--hold requires a non-negative number of seconds.";
                        return false;
                    }
                    result.HoldSeconds = hold;
                    break;
                case "--after":
                    if (i >= args.Length || !double.TryParse(args[i++], NumberStyles.Float, CultureInfo.InvariantCulture, out double after) || after < 0)
                    {
                        error = "--after requires a non-negative number of seconds.";
                        return false;
                    }
                    result.AfterSeconds = after;
                    break;
                case "--linger":
                    if (i >= args.Length || !double.TryParse(args[i++], NumberStyles.Float, CultureInfo.InvariantCulture, out double linger) || linger < 0)
                    {
                        error = "--linger requires a non-negative number of seconds.";
                        return false;
                    }
                    result.LingerSeconds = linger;
                    break;
                case "--expression":
                    if (i >= args.Length) { error = "--expression requires a value."; return false; }
                    result.InitialExpression = args[i++];
                    break;
                case "--pipe":
                    if (i >= args.Length) { error = "--pipe requires a value."; return false; }
                    result.PipeName = args[i++];
                    break;
                case "--then":
                    if (i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        error = "--then requires a <verb>.";
                        return false;
                    }
                    result.FollowUp = new CommandSpec { Verb = args[i++] };
                    if (i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal))
                        result.FollowUp.Target = args[i++];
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
        Console.Error.WriteLine(
            "usage: PipeProbe act <verb> [target] [--decision <id>] [--hold <sec>] " +
            "[--then <verb> [target] --after <sec>] [--expression <name>] [--linger <sec>] [--pipe <name>]");
    }

    static async Task<bool> Until(Func<bool> condition, TimeSpan timeout)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > timeout) return false;
            await Task.Delay(50);
        }
        return true;
    }
}
