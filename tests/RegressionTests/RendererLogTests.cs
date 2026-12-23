using Serene.Desktop;
using Serene.Shared.Contract;

// Logs for finding why the renderer is unstable:
// - each renderer Serene starts writes Unity's log to its own file (-logFile) under renderer-logs\;
// - a run that ended without Serene asking is kept apart ("-unexpected"), and old runs are pruned per kind.
static class RendererLogTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("renderer log: one file per run, named by start time and mode, passed with -logFile", Sync(RunLogPath)),
        ("renderer log: an unexpected end is marked, and old logs are pruned per kind", Sync(MarkAndPrune)),
        ("renderer log: exit codes are also written in hex", Sync(ExitCodeHex)),
        ("renderer watch: startup grace, report at 2 s, evidence once at 4 s, recovery", Sync(HangTiming)),
        ("renderer watch: wait chain of a blocked thread, no Unity window, old dumps pruned", Sync(WatchHelpers)),
    };

    static void RunLogPath()
    {
        var startedAt = new DateTimeOffset(2026, 12, 14, 10, 53, 36, 123, TimeSpan.FromHours(9));
        string room = RendererRunLogs.NewPath(@"C:\Data\Serene", startedAt, DisplayModes.Room);
        Check(room == @"C:\Data\Serene\renderer-logs\renderer-20261214-105336-123-room.log", room);
        Check(RendererRunLogs.NewPath(@"C:\Data\Serene", startedAt, DisplayModes.Mascot).EndsWith("-mascot.log"), "mascot");
        Check(RendererRunLogs.NewPath(@"C:\Data\Serene", startedAt, DisplayModes.Wallpaper).EndsWith("-wallpaper.log"), "wallpaper");
        Check(RendererRunLogs.NewPath(@"C:\Data\Serene", startedAt, "other").EndsWith("-room.log"), "unknown mode");

        Check(RendererRunLogs.WithLogFile(null, @"C:\A B\r.log") == "-logFile \"C:\\A B\\r.log\"", "only -logFile");
        string mascotArgs = RendererLaunchArguments.For(DisplayModes.Mascot, autoMascot: false);
        string combined = RendererRunLogs.WithLogFile(mascotArgs, @"C:\A B\r.log");
        Check(combined.StartsWith(mascotArgs + " -logFile "), combined);
        Check(RendererLaunchArguments.CanSwitchAtRuntime("\"C:\\Serene\\Serene.exe\" " + combined), "a log file keeps the switchable start");
    }

    static void MarkAndPrune()
    {
        Temporary(settings =>
        {
            string folder = RendererRunLogs.DirectoryFor(settings);
            Directory.CreateDirectory(folder);
            var start = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
            var normal = new List<string>();
            for (int i = 0; i < 5; i++)
            {
                string path = RendererRunLogs.NewPath(settings, start.AddMinutes(i), i % 2 == 0 ? DisplayModes.Mascot : DisplayModes.Room);
                File.WriteAllText(path, "run " + i);
                normal.Add(path);
            }
            string crashed = RendererRunLogs.NewPath(settings, start.AddMinutes(10), DisplayModes.Room);
            File.WriteAllText(crashed, "crash");
            string marked = RendererRunLogs.MarkUnexpected(crashed);
            Check(marked.EndsWith("-room-unexpected.log") && File.Exists(marked) && !File.Exists(crashed), marked);
            Check(RendererRunLogs.MarkUnexpected(Path.Combine(folder, "missing.log")) == Path.Combine(folder, "missing.log"),
                "a missing file keeps its path");
            string other = Path.Combine(folder, "notes.txt");
            File.WriteAllText(other, "not ours");

            RendererRunLogs.Prune(settings, keepNormal: 2, keepUnexpected: 1);
            Check(!File.Exists(normal[0]) && !File.Exists(normal[1]) && !File.Exists(normal[2]), "oldest normal runs pruned");
            Check(File.Exists(normal[3]) && File.Exists(normal[4]), "newest normal runs kept");
            Check(File.Exists(marked), "the unexpected run is not pushed out by normal runs");
            Check(File.Exists(other), "other files are left alone");

            RendererRunLogs.Prune(Path.Combine(settings, "nothing-here"));
        });
    }

    static void ExitCodeHex()
    {
        Check(RendererRunLogs.FormatExitCodeHex(-1073741819) == "0xC0000005", "access violation");
        Check(RendererRunLogs.FormatExitCodeHex(-805306369) == "0xCFFFFFFF");
        Check(RendererRunLogs.FormatExitCodeHex(-1) == "0xFFFFFFFF");
    }

    static void HangTiming()
    {
        var start = new DateTimeOffset(2026, 12, 14, 16, 0, 0, TimeSpan.Zero);
        var tracker = new RendererHangTracker(start);
        Check(tracker.Observe(start.AddSeconds(5), answered: false) == RendererHangEvent.None, "loading is not a hang");
        Check(tracker.Observe(start.AddSeconds(14), answered: false) == RendererHangEvent.None, "still in the grace");
        Check(tracker.Observe(start.AddSeconds(16), answered: true) == RendererHangEvent.None, "answers");
        var t = start.AddSeconds(20);
        Check(tracker.Observe(t, false) == RendererHangEvent.None, "first silent ping");
        Check(tracker.Observe(t.AddSeconds(1), false) == RendererHangEvent.None, "1 s");
        Check(tracker.Observe(t.AddSeconds(2), false) == RendererHangEvent.NotResponding, "reported at 2 s");
        Check(tracker.Silence(t.AddSeconds(2)) == TimeSpan.FromSeconds(2), "silence");
        Check(tracker.Observe(t.AddSeconds(3), false) == RendererHangEvent.None, "reported once");
        Check(tracker.Observe(t.AddSeconds(4), false) == RendererHangEvent.SaveEvidence, "evidence at 4 s");
        Check(tracker.Observe(t.AddSeconds(9), false) == RendererHangEvent.None, "evidence once");
        Check(tracker.Observe(t.AddSeconds(10), true) == RendererHangEvent.Recovered, "back");
        Check(tracker.Silence(t.AddSeconds(10)) == TimeSpan.Zero, "silence cleared");
        var u = t.AddSeconds(20);
        tracker.Observe(u, false);
        Check(tracker.Observe(u.AddSeconds(2), false) == RendererHangEvent.NotResponding, "a second stop is reported");
        Check(tracker.Observe(u.AddSeconds(5), false) == RendererHangEvent.None, "but no second dump for the same process");
        Check(tracker.Observe(u.AddSeconds(6), true) == RendererHangEvent.Recovered);
        var quick = new RendererHangTracker(start);
        quick.Observe(start.AddSeconds(20), false);
        Check(quick.Observe(start.AddSeconds(21), true) == RendererHangEvent.None, "a short stop is not logged");

        Check(RendererRunLogs.DescribeExitCode(-805306369) == "0xCFFFFFFF (closed by Windows as not responding)");
        Check(RendererRunLogs.DescribeExitCode(-1073741819) == "0xC0000005 (access violation)");
        Check(RendererRunLogs.DescribeExitCode(5) == "0x00000005");
    }

    static void WatchHelpers()
    {
        Check(RendererResponsivenessWatch.FindUnityWindow(Environment.ProcessId, out _) == IntPtr.Zero, "no Unity window here");

        using var gate = new ManualResetEventSlim(false);
        uint threadId = 0;
        var blocked = new Thread(() =>
        {
            threadId = GetCurrentThreadId();
            gate.Wait();
        }) { IsBackground = true };
        blocked.Start();
        for (int i = 0; i < 100 && threadId == 0; i++) Thread.Sleep(10);
        Thread.Sleep(200);
        string chain = RendererResponsivenessWatch.DescribeWaitChain(threadId);
        gate.Set();
        Check(chain.StartsWith($"thread {threadId} in ") && chain.Contains("(pid " + Environment.ProcessId + ")"), chain);

        Temporary(directory =>
        {
            for (int i = 1; i <= 7; i++) File.WriteAllText(Path.Combine(directory, $"renderer-20261214-16000{i}-hang-pid1.dmp"), "x");
            File.WriteAllText(Path.Combine(directory, "renderer-20261214-160000-room.log"), "log");
            RendererResponsivenessWatch.PruneDumps(directory, keep: 4);
            string[] left = Directory.GetFiles(directory, "*.dmp").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray()!;
            Check(left.Length == 4 && left[0] == "renderer-20261214-160004-hang-pid1.dmp", string.Join(",", left));
            Check(File.Exists(Path.Combine(directory, "renderer-20261214-160000-room.log")), "logs are not touched");
        });
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void Temporary(Action<string> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-renderer-log-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
