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

    // The renderer's top-level window, or zero while it is not running or has no window yet.
    public IntPtr MainWindowHandle
    {
        get
        {
            Process? current = process;
            if (current is null) return IntPtr.Zero;
            try
            {
                current.Refresh();
                return current.HasExited ? IntPtr.Zero : current.MainWindowHandle;
            }
            catch (InvalidOperationException) { return IntPtr.Zero; }
        }
    }

    public async Task<RendererExit> RunAsync(string executablePath, Action onStarted, string? arguments = null)
    {
        if (IsRunning) throw new InvalidOperationException("描画プロセスは実行中です。");
        var started = Process.Start(new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = arguments ?? string.Empty,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executablePath))!,
            UseShellExecute = false
        }) ?? throw new InvalidOperationException("描画プロセスを開始できませんでした。");
        process = started;
        ExecutablePath = executablePath;
        try
        {
            onStarted();
            await started.WaitForExitAsync();
            return new RendererExit(started.ExitCode, StopRequested);
        }
        finally
        {
            started.Dispose();
            process = null;
            ExecutablePath = null;
            StopRequested = false;
        }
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
