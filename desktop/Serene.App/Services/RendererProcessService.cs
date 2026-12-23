#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Serene.Desktop;

// How the renderer process ended. StopRequested is true when Serene asked it to close (user stop, PC lock, app exit).
internal readonly record struct RendererExit(int ExitCode, bool StopRequested);

internal sealed class RendererProcessService
{
    private Process? process;
    public bool IsRunning => process is not null;
    public string? ExecutablePath { get; private set; }
    public bool StopRequested { get; private set; }

    // Process id of the running renderer, or null while it is not running (for the session log).
    public int? ProcessId
    {
        get
        {
            Process? current = Volatile.Read(ref process);
            if (current is null) return null;
            try { return current.Id; }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { return null; }
        }
    }

    // The renderer's top-level window, or zero while it is not running or has no window yet.
    public IntPtr MainWindowHandle
    {
        get
        {
            Process? current = Volatile.Read(ref process);
            if (current is null) return IntPtr.Zero;
            try
            {
                current.Refresh();
                return current.HasExited ? IntPtr.Zero : current.MainWindowHandle;
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { return IntPtr.Zero; }
        }
    }

    // The renderer's window as shown now: the top-level window, or in wallpaper mode its child window on the desktop.
    // Serene's speech bubble reads where the character is from this window's properties.
    public IntPtr ShownWindowHandle
    {
        get
        {
            IntPtr main = MainWindowHandle;
            if (main != IntPtr.Zero) return main;
            Process? current = Volatile.Read(ref process);
            if (current is null) return IntPtr.Zero;
            try { return current.HasExited ? IntPtr.Zero : FindDesktopChildWindow((uint)current.Id); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { return IntPtr.Zero; }
        }
    }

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

    // The command line a running process was started with, or null when Windows does not give it
    // (another user's process, or one that already exited).
    public static string? TryReadCommandLine(Process target)
    {
        ArgumentNullException.ThrowIfNull(target);
        try
        {
            SafeProcessHandle handle = target.SafeHandle;
            int status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out int needed);
            if (needed <= 0 || (status != StatusInfoLengthMismatch && status != StatusBufferTooSmall && status != 0)) return null;
            IntPtr buffer = Marshal.AllocHGlobal(needed);
            try
            {
                status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, needed, out _);
                if (status != 0) return null;
                // The buffer starts with a UNICODE_STRING (Length in bytes, MaximumLength, pointer to the text).
                int length = (ushort)Marshal.ReadInt16(buffer);
                IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return text == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(text, length / 2);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private const int ProcessCommandLineInformation = 60;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int StatusBufferTooSmall = unchecked((int)0xC0000023);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int informationClass,
        IntPtr information, int informationLength, out int returnLength);

    private async Task<RendererExit> SuperviseAsync(Process target, string executablePath, Action onStarted)
    {
        Volatile.Write(ref process, target);
        ExecutablePath = executablePath;
        try
        {
            try
            {
                onStarted();
            }
            catch
            {
                try { if (!target.HasExited) target.Kill(entireProcessTree: true); }
                catch { }
                throw;
            }
            await target.WaitForExitAsync();
            return new RendererExit(ReadExitCode(target), StopRequested);
        }
        finally
        {
            Interlocked.CompareExchange(ref process, null, target);
            ExecutablePath = null;
            StopRequested = false;
            target.Dispose();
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
    // In wallpaper mode the renderer's window is a child of the desktop window and has no main window:
    // the close message goes to that child.
    private static bool TrySendClose(Process target)
    {
        target.Refresh();
        if (target.CloseMainWindow()) return true;
        IntPtr embedded = FindDesktopChildWindow((uint)target.Id);
        return embedded != IntPtr.Zero && PostMessage(embedded, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

    private const uint WmClose = 0x0010;

    private static IntPtr FindDesktopChildWindow(uint processId)
    {
        IntPtr found = IntPtr.Zero;
        var name = new System.Text.StringBuilder(64);
        EnumWindows((top, _) =>
        {
            name.Length = 0;
            GetClassName(top, name, name.Capacity);
            string cls = name.ToString();
            if (cls != "Progman" && cls != "WorkerW") return true;
            EnumChildWindows(top, (child, _) =>
            {
                GetWindowThreadProcessId(child, out uint owner);
                if (owner != processId) return true;
                name.Length = 0;
                GetClassName(child, name, name.Capacity);
                if (name.ToString() != "UnityWndClass") return true;
                found = child;
                return false;
            }, IntPtr.Zero);
            return found == IntPtr.Zero;
        }, IntPtr.Zero);
        return found;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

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
        Process? current = Volatile.Read(ref process);
        if (current is null || StopRequested) return false;
        try
        {
            if (current.HasExited) return false;
            StopRequested = TrySendClose(current);
            return StopRequested;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception)
        {
            return false;
        }
    }
}
