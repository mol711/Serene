#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace Serene.Desktop;

// How the renderer process ended. StopRequested is true when Serene asked it to close (user stop, PC lock, app exit).
internal readonly record struct RendererExit(int ExitCode, bool StopRequested);

internal sealed class RendererProcessService
{
    private Process? process;
    public bool IsRunning => process is not null;
    public string? ExecutablePath { get; private set; }
    public bool StopRequested { get; private set; }

    public Task<RendererExit> RunAsync(string executablePath, Action onStarted, string? arguments = null)
    {
        if (IsRunning) throw new InvalidOperationException("描画プロセスは実行中です。");
        var started = Process.Start(new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = arguments ?? string.Empty,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executablePath))!,
            UseShellExecute = false
        }) ?? throw new InvalidOperationException("描画プロセスを開始できませんでした。");
        return SuperviseAsync(started, executablePath, onStarted);
    }

    // Takes over a renderer that is already running (left behind when Serene itself crashed), so that
    // stop, exit and lock handling reach it and a second copy is not started.
    public Task<RendererExit> AttachAsync(Process existing, string executablePath, Action onStarted)
    {
        ArgumentNullException.ThrowIfNull(existing);
        if (IsRunning) throw new InvalidOperationException("描画プロセスは実行中です。");
        return SuperviseAsync(existing, executablePath, onStarted);
    }

    // Finds a running process started from executablePath (same full path), or null.
    public static Process? FindRunning(string executablePath)
    {
        string fullPath = Path.GetFullPath(executablePath);
        Process? found = null;
        foreach (Process candidate in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(fullPath)))
        {
            bool match = false;
            try
            {
                match = found is null && !candidate.HasExited &&
                    string.Equals(candidate.MainModule?.FileName, fullPath, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // Another user's process or one that just exited.
            }
            if (match) found = candidate;
            else candidate.Dispose();
        }
        return found;
    }

    private async Task<RendererExit> SuperviseAsync(Process target, string executablePath, Action onStarted)
    {
        process = target;
        ExecutablePath = executablePath;
        try
        {
            onStarted();
            await target.WaitForExitAsync();
            return new RendererExit(ReadExitCode(target), StopRequested);
        }
        finally
        {
            target.Dispose();
            process = null;
            ExecutablePath = null;
            StopRequested = false;
        }
    }

    // A process Serene did not start may not report its exit code; treat that as a normal exit (no crash restart).
    private static int ReadExitCode(Process target)
    {
        try { return target.ExitCode; }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { return 0; }
    }

    // Asks the renderer to close and waits; when it does not exit in time, kills it with its child processes.
    // While Unity is still starting it may have no main window yet, so the close request is sent again until it lands.
    // Returns true when it closed by itself (or was not running).
    public async Task<bool> StopAndWaitAsync(TimeSpan gracefulTimeout, TimeSpan killTimeout)
    {
        Process? current = process;
        if (current is null) return true;

        var clock = Stopwatch.StartNew();
        bool closeSent = false;
        while (true)
        {
            try
            {
                if (current.HasExited) return true;
                if (!closeSent)
                {
                    closeSent = TrySendClose(current);
                    if (closeSent) StopRequested = true;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                return true;
            }

            TimeSpan remaining = gracefulTimeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) break;
            TimeSpan slice = closeSent || remaining < CloseRetryInterval ? remaining : CloseRetryInterval;
            if (await WaitForExitAsync(current, slice)) return true;
        }

        // Serene asked for this exit too, so the crash restart must not run.
        StopRequested = true;
        try { current.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception or NotSupportedException) { }
        await WaitForExitAsync(current, killTimeout);
        return false;
    }

    private static readonly TimeSpan CloseRetryInterval = TimeSpan.FromMilliseconds(500);

    // Process caches MainWindowHandle on first read; refresh so a window created after start is found.
    private static bool TrySendClose(Process target)
    {
        target.Refresh();
        return target.CloseMainWindow();
    }

    private static async Task<bool> WaitForExitAsync(Process target, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            await target.WaitForExitAsync(cancellation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            return true; // Already exited and released by RunAsync.
        }
    }

    public bool RequestStop()
    {
        if (process is null || StopRequested || process.HasExited) return false;
        StopRequested = TrySendClose(process);
        return StopRequested;
    }
}
