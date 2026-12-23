#nullable enable
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Serene.Desktop;

// Watches whether the renderer's window still answers Windows messages. Unity's main thread draws the frames and
// answers the messages, so when it stops the 3D freezes and Windows reports it as not responding (and may close it:
// exit code 0xCFFFFFFF). The renderer's own log then just ends. This watch writes the stop to the session log, and
// when it lasts, saves what the main thread waits on (Wait Chain Traversal: another process, a lock, or a wait
// Windows cannot follow) and a minidump next to the renderer logs, before Windows offers to close the window.
// Runs on a background thread; only reads the renderer, never changes it.
internal sealed class RendererResponsivenessWatch : IDisposable
{
    public const int MaxDumps = 5;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);
    private const uint PingTimeoutMs = 500;

    private readonly int processId;
    private readonly string dumpDirectory;
    private readonly Action<string> log;
    private readonly CancellationTokenSource stop = new();

    private RendererResponsivenessWatch(int processId, string dumpDirectory, Action<string> log)
    {
        this.processId = processId;
        this.dumpDirectory = dumpDirectory;
        this.log = log;
    }

    public static RendererResponsivenessWatch Start(int processId, DateTimeOffset startedAt, string dumpDirectory, Action<string> log)
    {
        var watch = new RendererResponsivenessWatch(processId, dumpDirectory, log);
        _ = Task.Run(() => watch.RunAsync(startedAt));
        return watch;
    }

    public void Dispose()
    {
        try { stop.Cancel(); } catch (ObjectDisposedException) { }
        stop.Dispose();
    }

    private async Task RunAsync(DateTimeOffset startedAt)
    {
        var tracker = new RendererHangTracker(startedAt);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(Interval, stop.Token).ConfigureAwait(false);
                IntPtr window = FindUnityWindow(processId, out uint mainThread);
                if (window == IntPtr.Zero) continue; // starting, or already closing
                bool answered = Ping(window, PingTimeoutMs);
                DateTimeOffset now = DateTimeOffset.Now;
                switch (tracker.Observe(now, answered))
                {
                    case RendererHangEvent.NotResponding:
                        log($"Renderer not responding for {tracker.Silence(now).TotalSeconds:0.0} s (pid {processId}, main thread {mainThread}); {DescribeMessageHandling(window)}.");
                        break;
                    case RendererHangEvent.SaveEvidence:
                        log($"Renderer not responding for {tracker.Silence(now).TotalSeconds:0.0} s (pid {processId}); {DescribeMessageHandling(window)}; main thread {mainThread} waits on: {DescribeWaitChain(mainThread)}");
                        SaveDump(now);
                        break;
                    case RendererHangEvent.Recovered:
                        log($"Renderer responding again (pid {processId}).");
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            log($"Renderer watch stopped: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void SaveDump(DateTimeOffset now)
    {
        try
        {
            Directory.CreateDirectory(dumpDirectory);
            PruneDumps(dumpDirectory, MaxDumps - 1);
            string path = Path.Combine(dumpDirectory, $"renderer-{now:yyyyMMdd-HHmmss}-hang-pid{processId}.dmp");
            using Process target = Process.GetProcessById(processId);
            using var file = new FileStream(path, FileMode.Create, FileAccess.Write);
            // MiniDumpWithHandleData | MiniDumpWithUnloadedModules | MiniDumpWithProcessThreadData | MiniDumpWithThreadInfo
            const int type = 0x0004 | 0x0020 | 0x0100 | 0x1000;
            bool written = MiniDumpWriteDump(target.Handle, (uint)processId, file.SafeFileHandle, type, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            log(written
                ? $"Renderer hang dump: {Path.GetFileName(path)}."
                : $"Renderer hang dump failed (error {Marshal.GetLastWin32Error()}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log($"Renderer hang dump failed: {ex.Message}");
        }
    }

    // Keeps the newest `keep` hang dumps (only files this watch names).
    internal static void PruneDumps(string directory, int keep)
    {
        if (!Directory.Exists(directory)) return;
        foreach (string old in Directory.GetFiles(directory, "renderer-*-hang-pid*.dmp")
                     .OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(Math.Max(0, keep)))
        {
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // --- Windows ------------------------------------------------------------------------------------------------

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeoutMs, out IntPtr result);

    // Unity's top-level window (class UnityWndClass) of the process, and the thread that owns it (the main thread).
    internal static IntPtr FindUnityWindow(int processId, out uint threadId)
    {
        IntPtr found = IntPtr.Zero;
        uint owner = 0;
        var name = new StringBuilder(64);
        EnumWindows((hWnd, _) =>
        {
            uint thread = GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid != processId) return true;
            name.Length = 0;
            GetClassName(hWnd, name, name.Capacity);
            if (name.ToString() != "UnityWndClass") return true;
            found = hWnd;
            owner = thread;
            return false;
        }, IntPtr.Zero);
        threadId = owner;
        return found;
    }

    // Windows may call the window hung (ghost window, "not responding" dialog) while its thread still runs and handles
    // sent messages; seen with the mascot window on 2026-12-14. Tell the two apart: Windows' hung flag, and whether a
    // sent message (without SMTO_ABORTIFHUNG, which gives up at once on a hung window) is handled within 1 s.
    internal static string DescribeMessageHandling(IntPtr window)
    {
        bool hung = IsHungAppWindow(window);
        var clock = Stopwatch.StartNew();
        bool handled = SendMessageTimeout(window, 0, IntPtr.Zero, IntPtr.Zero, 0, 1000, out _) != IntPtr.Zero;
        string sent = handled ? $"handles a sent message in {clock.ElapsedMilliseconds} ms" : "does not handle a sent message within 1 s";
        return $"hung by Windows {hung}, {sent}";
    }

    // WM_NULL with a timeout; false when the window's thread does not process it in time.
    private static bool Ping(IntPtr window, uint timeoutMs)
    {
        const uint SmtoAbortIfHung = 0x0002;
        return SendMessageTimeout(window, 0, IntPtr.Zero, IntPtr.Zero, SmtoAbortIfHung, timeoutMs, out _) != IntPtr.Zero;
    }

    // --- Wait Chain Traversal: what a thread waits on, across processes ----------------------------------------

    [DllImport("advapi32.dll", SetLastError = true)] private static extern IntPtr OpenThreadWaitChainSession(int flags, IntPtr callback);
    [DllImport("advapi32.dll")] private static extern void CloseThreadWaitChainSession(IntPtr session);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetThreadWaitChain(IntPtr session, IntPtr context,
        int flags, uint threadId, ref int nodeCount, IntPtr nodes, out int isCycle);

    private static readonly string[] ObjectTypes = { "?", "critical section", "SendMessage", "mutex", "ALPC", "COM", "thread",
        "process", "thread", "COM activation", "unknown", "socket", "SMB" };
    private static readonly string[] Statuses = { "?", "no access", "running", "blocked", "pid only", "pid only (rpcss)", "owned",
        "not owned", "abandoned", "unknown", "error" };
    private const int NodeSize = 280; // sizeof(WAITCHAIN_NODE_INFO) on 64-bit Windows
    private const int MaxNodes = 16;

    // "thread 123 in 456 (blocked) -> SendMessage (blocked) -> thread 789 in 1011 (blocked)". A single blocked thread
    // node means a wait Windows cannot follow (the GPU, a kernel event, I/O).
    internal static string DescribeWaitChain(uint threadId)
    {
        IntPtr session = OpenThreadWaitChainSession(0, IntPtr.Zero);
        if (session == IntPtr.Zero) return $"(wait chain unavailable, error {Marshal.GetLastWin32Error()})";
        IntPtr buffer = Marshal.AllocHGlobal(NodeSize * MaxNodes);
        try
        {
            int count = MaxNodes;
            // WCT_OUT_OF_PROC_FLAG | WCT_OUT_OF_PROC_COM_FLAG | WCT_OUT_OF_PROC_CS_FLAG
            if (!GetThreadWaitChain(session, IntPtr.Zero, 0x7, threadId, ref count, buffer, out int cycle))
                return $"(wait chain unavailable, error {Marshal.GetLastWin32Error()})";
            var parts = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                IntPtr node = buffer + i * NodeSize;
                int type = Marshal.ReadInt32(node, 0);
                int status = Marshal.ReadInt32(node, 4);
                string statusName = status >= 0 && status < Statuses.Length ? Statuses[status] : status.ToString();
                if (type == 8)
                {
                    int pid = Marshal.ReadInt32(node, 8), tid = Marshal.ReadInt32(node, 12);
                    parts.Add($"thread {tid} in {DescribeProcess(pid)} ({statusName})");
                }
                else
                {
                    string typeName = type >= 0 && type < ObjectTypes.Length ? ObjectTypes[type] : type.ToString();
                    string rawName = Marshal.PtrToStringUni(node + 8, 128) ?? string.Empty;
                    int nul = rawName.IndexOf('\0');
                    string objectName = nul >= 0 ? rawName[..nul] : rawName;
                    parts.Add(objectName.Length == 0 ? $"{typeName} ({statusName})" : $"{typeName} '{objectName}' ({statusName})");
                }
            }
            string chain = string.Join(" -> ", parts);
            if (count == 1) chain += "; Windows cannot follow this wait (GPU, kernel event or I/O)";
            return cycle != 0 ? chain + " [deadlock]" : chain;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseThreadWaitChainSession(session);
        }
    }

    private static string DescribeProcess(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return $"{process.ProcessName} (pid {pid})";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return $"pid {pid}";
        }
    }

    [DllImport("dbghelp.dll", SetLastError = true)] private static extern bool MiniDumpWriteDump(IntPtr process, uint processId,
        SafeFileHandle file, int type, IntPtr exceptionParam, IntPtr userStreamParam, IntPtr callbackParam);
}
