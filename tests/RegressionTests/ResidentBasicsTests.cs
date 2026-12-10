using Serene.Desktop;

// R1 resident-app basics:
// - RestartPolicy shared by Agent, renderer and the unexpected-error limit (3 within 1 minute).
// - Renderer restart rules (crash only; not user close, Serene-requested stop or app exit).
// - SessionLog rotation (session.log -> .1 -> .2 -> .3, oldest dropped) and crash.log naming.
// - SingleInstanceGuard names, second-instance detection and activation signal.
// - New Settings strings load from Settings.ja.json and format.
static class ResidentBasicsTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("r1 unexpected error limit stops on the third error within one minute and recovers after it", Sync(UnexpectedErrorLimit)),
        ("r1 renderer restarts only after a crash, not after user close, requested stop or app exit", Sync(RendererRestartRulesCases)),
        ("r1 session log rotates at the size limit and keeps three generations", Sync(SessionLogRotation)),
        ("r1 single instance guard rejects a second instance, forwards activation and releases on dispose", Sync(SingleInstance)),
        ("r1 resident strings load from Settings.ja.json and format seconds and path", Sync(ResidentStrings)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void Temporary(Action<string> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-r1-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static void UnexpectedErrorLimit()
    {
        long now = 0;
        // Same settings as App: 3 errors within 1 minute, no delay.
        var policy = new RestartPolicy(3, TimeSpan.FromMinutes(1), new[] { 0 }, () => now);
        Check(policy.TryRecordCrash(out TimeSpan delay) && delay == TimeSpan.Zero, "first error continues");
        now += 10_000;
        Check(policy.TryRecordCrash(out _), "second error continues");
        now += 10_000;
        Check(!policy.TryRecordCrash(out _), "third error within a minute stops");

        now += 61_000;
        Check(policy.RecentCrashCount == 0, "old errors leave the window");
        Check(policy.TryRecordCrash(out _), "a later error continues again");

        // Renderer uses the defaults: backoff grows 1 -> 2 s and Reset clears the history.
        long rendererNow = 0;
        var renderer = new RestartPolicy(clock: () => rendererNow);
        Check(renderer.TryRecordCrash(out TimeSpan first) && first == TimeSpan.FromSeconds(1), "first renderer delay 1 s");
        Check(renderer.TryRecordCrash(out TimeSpan second) && second == TimeSpan.FromSeconds(2), "second renderer delay 2 s");
        renderer.Reset();
        Check(renderer.TryRecordCrash(out TimeSpan afterReset) && afterReset == TimeSpan.FromSeconds(1), "manual start resets backoff");
    }

    static void RendererRestartRulesCases()
    {
        Check(RendererRestartRules.ShouldRestart(new RendererExit(-1073741819, false), appClosing: false), "crash restarts");
        Check(RendererRestartRules.ShouldRestart(new RendererExit(1, false), appClosing: false), "killed process restarts");
        Check(!RendererRestartRules.ShouldRestart(new RendererExit(0, false), appClosing: false), "user closed the Unity window");
        Check(!RendererRestartRules.ShouldRestart(new RendererExit(1, true), appClosing: false), "Serene asked it to stop");
        Check(!RendererRestartRules.ShouldRestart(new RendererExit(1, false), appClosing: true), "app is closing");
    }

    static void SessionLogRotation() => Temporary(directory =>
    {
        var log = new SessionLog(directory, maxBytes: 200, generations: 3);
        Check(log.LogPath == Path.Combine(directory, "session.log"));
        Check(log.GetRotatedPath(2) == Path.Combine(directory, "session.2.log"));

        for (int i = 0; i < 60; i++) log.Append($"line {i:D3} " + new string('x', 40));

        Check(File.Exists(log.LogPath), "current log exists");
        for (int g = 1; g <= 3; g++) Check(File.Exists(log.GetRotatedPath(g)), $"generation {g} exists");
        Check(!File.Exists(log.GetRotatedPath(4)), "fourth generation is dropped");
        Check(Directory.GetFiles(directory).Length == 4, "only four files remain");

        Check(File.ReadAllText(log.LogPath).Contains("line 059"), "newest line is in the current file");
        Check(!File.ReadAllText(log.GetRotatedPath(3)).Contains("line 000"), "oldest lines were dropped");
        foreach (string file in Directory.GetFiles(directory))
            Check(new FileInfo(file).Length < 200 + 200, $"{Path.GetFileName(file)} stays near the limit");

        var crash = new SessionLog(directory, SessionLog.CrashFileName);
        crash.Append("[Dispatcher] test");
        Check(crash.LogPath == Path.Combine(directory, "crash.log") && File.Exists(crash.LogPath), "crash.log is separate");
        Check(crash.GetRotatedPath(1) == Path.Combine(directory, "crash.1.log"));
    });

    static void SingleInstance()
    {
        Check(SingleInstanceGuard.MutexName("Serene.Runtime") == @"Local\Serene.App.Serene.Runtime");
        Check(SingleInstanceGuard.MutexName(@"a\b") == @"Local\Serene.App.a_b", "backslash is not allowed in the name");
        Check(SingleInstanceGuard.ActivationEventName("p") == @"Local\Serene.App.p.Activate");

        string pipe = "serene-r1-test-" + Guid.NewGuid().ToString("N");
        Check(!SingleInstanceGuard.SignalExistingInstance(pipe), "nobody listens yet");

        using var activated = new ManualResetEventSlim();
        SingleInstanceGuard first = SingleInstanceGuard.TryAcquire(pipe, () => activated.Set());
        Check(first is not null, "first instance acquires");
        try
        {
            Check(SingleInstanceGuard.TryAcquire(pipe, () => { }) is null, "second instance is rejected");
            Check(SingleInstanceGuard.SignalExistingInstance(pipe), "second instance reaches the first");
            Check(activated.Wait(TimeSpan.FromSeconds(3)), "first instance is asked to activate");

            string otherPipe = pipe + "-other";
            using SingleInstanceGuard other = SingleInstanceGuard.TryAcquire(otherPipe, () => { });
            Check(other is not null, "a different SERENE_PIPE_NAME is a separate instance");
        }
        finally
        {
            first.Dispose();
            first.Dispose(); // idempotent
        }

        Check(!SingleInstanceGuard.SignalExistingInstance(pipe), "event is gone after dispose");
        using SingleInstanceGuard again = SingleInstanceGuard.TryAcquire(pipe, () => { });
        Check(again is not null, "a new instance can start after the first exits");
    }

    static void ResidentStrings()
    {
        SettingsStrings loaded = SettingsStrings.LoadDefault();
        SettingsStrings d = SettingsStrings.Default;
        Check(loaded.ErrorRendererRestartLimit == d.ErrorRendererRestartLimit, "errorRendererRestartLimit in JSON");
        Check(loaded.ErrorUnexpected == d.ErrorUnexpected, "errorUnexpected in JSON");
        Check(loaded.FatalErrorDialogTemplate == d.FatalErrorDialogTemplate, "fatalErrorDialogTemplate in JSON");
        Check(loaded.DevRendererRestartingTemplate == d.DevRendererRestartingTemplate, "devRendererRestartingTemplate in JSON");
        Check(loaded.DevRendererRestartStopped == d.DevRendererRestartStopped, "devRendererRestartStopped in JSON");

        Check(d.FormatRendererRestarting(TimeSpan.FromSeconds(4)) == "3Dが異常終了しました。4 秒後に再起動します");
        Check(d.FormatRendererRestarting(TimeSpan.FromMilliseconds(1500)).Contains("2 秒後"), "rounds up");
        Check(d.FormatRendererRestarting(TimeSpan.Zero).Contains("1 秒後"), "at least 1 second");
        Check(d.FormatFatalErrorDialog(@"C:\x\crash.log").EndsWith(@"記録: C:\x\crash.log"));

        SettingsStrings custom = SettingsStrings.LoadFromJson("{\"devRendererRestartingTemplate\":\"restart in {seconds}\"}");
        Check(custom.FormatRendererRestarting(TimeSpan.FromSeconds(8)) == "restart in 8", "JSON overrides the template");
    }
}
