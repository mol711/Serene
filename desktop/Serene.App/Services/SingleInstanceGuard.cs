#nullable enable
using System.Runtime.InteropServices;
using System.Threading;

namespace Serene.Desktop;

// Keeps one Serene.App per user session and pipe name.
// The first instance owns a named mutex and waits on a named event; a second instance sets that event
// (the first one brings its window to the front) and exits before it touches settings, pipes or child processes.
// The names include the pipe name so that SERENE_PIPE_NAME still allows separate copies for development.
internal sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle activation;
    private readonly RegisteredWaitHandle registration;
    private bool disposed;

    private SingleInstanceGuard(Mutex mutex, EventWaitHandle activation, RegisteredWaitHandle registration)
    {
        this.mutex = mutex;
        this.activation = activation;
        this.registration = registration;
    }

    public static string MutexName(string pipeName) => $@"Local\Serene.App.{Sanitize(pipeName)}";
    public static string ActivationEventName(string pipeName) => MutexName(pipeName) + ".Activate";

    // Returns the guard when this is the first instance, or null when another instance already runs.
    // onActivationRequested runs on a thread-pool thread.
    public static SingleInstanceGuard? TryAcquire(string pipeName, Action onActivationRequested)
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName(pipeName), out bool createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            return null;
        }

        var activation = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName(pipeName));
        RegisteredWaitHandle registration = ThreadPool.RegisterWaitForSingleObject(
            activation, (_, _) => onActivationRequested(), null, Timeout.Infinite, executeOnlyOnce: false);
        return new SingleInstanceGuard(mutex, activation, registration);
    }

    // Asks the running instance to show its window. Returns false when it is not listening yet.
    public static bool SignalExistingInstance(string pipeName)
    {
        if (!EventWaitHandle.TryOpenExisting(ActivationEventName(pipeName), out EventWaitHandle? activation))
            return false;
        // The newly launched process may take the foreground; pass that right on so the first window can come to the front.
        AllowSetForegroundWindow(AsfwAny);
        using (activation) activation.Set();
        return true;
    }

    private const int AsfwAny = -1;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        registration.Unregister(null);
        activation.Dispose();
        try { mutex.ReleaseMutex(); }
        catch (ApplicationException) { } // Released from another thread; closing the handle is enough.
        mutex.Dispose();
    }

    private static string Sanitize(string pipeName)
    {
        string name = string.IsNullOrWhiteSpace(pipeName) ? "default" : pipeName.Trim();
        return name.Replace('\\', '_');
    }
}
