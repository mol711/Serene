using System.Diagnostics;
using Serene.Desktop;

// R3 renderer while resident:
// - FrameRatePolicy: 60 fps in front, 30 fps otherwise (the project renders with vSyncCount 0).
// - A renderer left running by a crashed Serene is found by its full path and taken over, so stop/exit reach it.
static class RendererIdleTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("r3 frame rate is 60 fps focused and 30 fps in the background", Sync(FrameRates)),
        ("r3 a running renderer is found by full path, taken over and stopped by the exit flow", TakeOverRunningRenderer),
        ("r3 a taken-over renderer's mode is read from its command line; a different or unknown mode restarts it", Sync(AdoptedMode)),
        ("r3 the command line of a running process is read", ReadCommandLine),
    };

    static void AdoptedMode()
    {
        string mascotArgs = RendererLaunchArguments.For(true)!;
        Check(RendererLaunchArguments.IsMascot($"\"C:\\Serene\\Serene Renderer.exe\" {mascotArgs}") == true, "mascot");
        Check(RendererLaunchArguments.IsMascot("\"C:\\Serene\\Serene Renderer.exe\"") == false, "room has no arguments");
        Check(RendererLaunchArguments.IsMascot("C:\\x\\r.exe -serene-mascot-old") == false, "a longer flag is not the flag");
        Check(RendererLaunchArguments.IsMascot(null) is null, "unknown");

        Check(!RendererLaunchArguments.NeedsModeRestart(true, mascotSetting: true));
        Check(!RendererLaunchArguments.NeedsModeRestart(false, mascotSetting: false));
        Check(RendererLaunchArguments.NeedsModeRestart(false, mascotSetting: true), "room running, mascot wanted");
        Check(RendererLaunchArguments.NeedsModeRestart(true, mascotSetting: false), "mascot running, room wanted");
        Check(RendererLaunchArguments.NeedsModeRestart(null, mascotSetting: false), "unknown restarts");
    }

    static async Task ReadCommandLine()
    {
        using Process ping = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "PING.EXE"), "-n 30 127.0.0.1")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            await Task.Delay(200);
            string? commandLine = RendererProcessService.TryReadCommandLine(ping);
            Check(commandLine is not null && commandLine.Contains("-n 30 127.0.0.1"), $"read: {commandLine}");
            Check(RendererLaunchArguments.IsMascot(commandLine) == false, "not mascot");
        }
        finally
        {
            if (!ping.HasExited) ping.Kill();
        }
    }

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void FrameRates()
    {
        Check(FrameRatePolicy.TargetFor(hasFocus: true) == 60);
        Check(FrameRatePolicy.TargetFor(hasFocus: false) == 30);
        Check(FrameRatePolicy.BackgroundFps < FrameRatePolicy.ForegroundFps, "background is lower");
    }

    static async Task TakeOverRunningRenderer()
    {
        // Copy ping.exe to a private path so the search cannot pick up an unrelated ping.
        string directory = Path.Combine(Path.GetTempPath(), "serene-r3-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string exe = Path.Combine(directory, "SereneRendererStub.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe);
        Process orphan = null;
        try
        {
            Check(RendererProcessService.FindRunning(exe) is null, "nothing running yet");
            orphan = Process.Start(new ProcessStartInfo(exe, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            await Task.Delay(300);

            Process found = RendererProcessService.FindRunning(exe);
            Check(found is not null && found.Id == orphan.Id, "found by full path");
            Check(RendererProcessService.FindRunning(Path.Combine(directory, "Other.exe")) is null, "other path is not matched");

            var service = new RendererProcessService();
            bool started = false;
            Task<RendererExit> supervised = service.AttachAsync(found, exe, () => started = true);
            Check(started && service.IsRunning && service.ExecutablePath == exe, "taken over");

            bool graceful = await service.StopAndWaitAsync(TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(5));
            RendererExit exit = await supervised.WaitAsync(TimeSpan.FromSeconds(10));
            Check(!graceful && exit.StopRequested, "exit flow stops the taken-over renderer");
            Check(!RendererRestartRules.ShouldRestart(exit, appClosing: false), "no crash restart");
            Check(orphan.WaitForExit(5000), "the process is gone");
            Check(!service.IsRunning, "released");
        }
        finally
        {
            if (orphan is { HasExited: false }) orphan.Kill();
            orphan?.Dispose();
            for (int i = 0; i < 20 && Directory.Exists(directory); i++)
            {
                try { Directory.Delete(directory, recursive: true); }
                catch (UnauthorizedAccessException) { await Task.Delay(100); }
                catch (IOException) { await Task.Delay(100); }
            }
        }
    }
}
