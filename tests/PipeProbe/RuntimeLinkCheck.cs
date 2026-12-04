using Serene.Desktop;
using Serene.Shared.Contract;

// Drives a running Unity through Pipe B with the real System Core server and prints one line per step.
static class RuntimeLinkCheck
{
    static int failures;

    public static async Task<int> Run(string pipe, int holdSeconds)
    {
        await using var server = new RuntimeLinkServer(pipe, message => Console.WriteLine("  log: " + message));
        var results = new List<CommandResultPayload>();
        int stateUpdates = 0;
        server.CommandResultReceived += result => { lock (results) results.Add(result); };
        server.StateUpdated += () => Interlocked.Increment(ref stateUpdates);
        server.Start();
        Console.WriteLine($"RUNTIME_LINK_LISTENING pipe={pipe}");

        if (!await Until(() => server.IsConnected && server.State != null, TimeSpan.FromMinutes(5)))
        {
            Report("connect-and-snapshot", false, "Unity did not connect and send state.snapshot within 5 minutes.");
            return 1;
        }
        StatePayload state = server.State;
        Report("connect-and-snapshot", state.Character != null && state.Room != null && state.Furniture != null,
            $"room={state.Room?.Id} model={state.Character?.ModelId} action={state.Character?.Action} expression={state.Character?.Expression} " +
            $"furniture={state.Furniture?.Count} seats={state.Furniture?.Count(f => f.Capabilities?.Contains(FurnitureCapabilities.Seat) == true)}");

        // Held expression (the desktop button's form): stays until changed.
        await Expect("hold-happy", server, Expressions.Happy, null, ResultStatus.Accepted);
        await Expect("state-happy", () => server.State?.Character?.Expression == Expressions.Happy);
        // Long enough to look at the face (or take a screenshot).
        Console.WriteLine($"RUNTIME_LINK_HOLDING expression=happy seconds={holdSeconds}");
        await Task.Delay(holdSeconds * 1000);
        Report($"still-happy-after-{holdSeconds}s", server.State?.Character?.Expression == Expressions.Happy, null);

        // Timed expression (an AI express intent): Unity returns to neutral on its own (message-contract 6.2, 6.3-2).
        CommandResultPayload timed = await Send(server, Expressions.Surprised, 1500);
        Report("timed-surprised", timed.Status == ResultStatus.Accepted, $"{timed.Status} {timed.Reason}");
        await Expect("completed-follows-accepted", () => { lock (results) return results.Any(r => r.CommandId == timed.CommandId && r.Status == ResultStatus.Completed); });
        await Expect("state-surprised", () => server.State?.Character?.Expression == Expressions.Surprised);
        await Expect("auto-neutral", () => server.State?.Character?.Expression == Expressions.Neutral, TimeSpan.FromSeconds(5));

        await Expect("unknown-expression-fails", server, "smug", null, ResultStatus.Failed);
        CommandResultPayload sit = await server.SendCommandAsync(CommandVerbs.ActionSitAt, new CharacterCommandArgs());
        Report("sit-not-yet-connected", sit.Status == ResultStatus.Failed, $"{sit.Status} {sit.Reason} (action verbs arrive in A6)");

        int before = Volatile.Read(ref stateUpdates);
        Report("state-request-sent", await server.RequestStateAsync(), null);
        await Expect("snapshot-resent", () => Volatile.Read(ref stateUpdates) > before && server.State?.Furniture != null);

        await Expect("back-to-neutral", server, Expressions.Neutral, null, ResultStatus.Accepted);
        Console.WriteLine($"RUNTIME_LINK_DONE failures={failures}");
        return failures == 0 ? 0 : 1;
    }

    static Task<CommandResultPayload> Send(RuntimeLinkServer server, string expression, int? durationMs) =>
        server.SendCommandAsync(CommandVerbs.ExpressionSet, new CharacterCommandArgs { Expression = expression, DurationMs = durationMs });

    static async Task Expect(string step, RuntimeLinkServer server, string expression, int? durationMs, string status)
    {
        try
        {
            CommandResultPayload result = await Send(server, expression, durationMs);
            Report(step, result.Status == status, $"{result.Status} {result.Reason}");
        }
        catch (TimeoutException ex) { Report(step, false, ex.Message); }
    }

    static async Task Expect(string step, Func<bool> condition, TimeSpan? timeout = null) =>
        Report(step, await Until(condition, timeout ?? TimeSpan.FromSeconds(5)), null);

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

    static void Report(string step, bool passed, string detail)
    {
        if (!passed) failures++;
        Console.WriteLine($"RUNTIME_LINK_RESULT step={step} result={(passed ? "PASS" : "FAIL")}" + (detail == null ? "" : " detail=" + detail));
    }
}
