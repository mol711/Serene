using Serene.Desktop;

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
    };

    static void RunLogPath()
    {
        var startedAt = new DateTimeOffset(2026, 12, 14, 10, 53, 36, 123, TimeSpan.FromHours(9));
        string room = RendererRunLogs.NewPath(@"C:\Data\Serene", startedAt, mascot: false);
        Check(room == @"C:\Data\Serene\renderer-logs\renderer-20261214-105336-123-room.log", room);
        Check(RendererRunLogs.NewPath(@"C:\Data\Serene", startedAt, mascot: true).EndsWith("-mascot.log"), "mascot");

        Check(RendererRunLogs.WithLogFile(null, @"C:\A B\r.log") == "-logFile \"C:\\A B\\r.log\"", "room: only -logFile");
        string mascotArgs = RendererLaunchArguments.For(true)!;
        string combined = RendererRunLogs.WithLogFile(mascotArgs, @"C:\A B\r.log");
        Check(combined.StartsWith(mascotArgs + " -logFile "), combined);
        Check(RendererLaunchArguments.IsMascot("\"C:\\Serene\\Serene.exe\" " + combined) == true, "mode still read");
        Check(RendererLaunchArguments.IsMascot("\"C:\\Serene\\Serene.exe\" " + RendererRunLogs.WithLogFile(null, @"C:\x.log")) == false,
            "room with a log is still room");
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
                string path = RendererRunLogs.NewPath(settings, start.AddMinutes(i), mascot: i % 2 == 0);
                File.WriteAllText(path, "run " + i);
                normal.Add(path);
            }
            string crashed = RendererRunLogs.NewPath(settings, start.AddMinutes(10), mascot: false);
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
