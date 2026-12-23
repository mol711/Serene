#nullable enable
using System.Threading;
using System.Windows.Threading;

namespace Serene.Desktop;

// Writes to the crash log when the UI thread stops answering for 5 s or more ("not responding"),
// and again when it comes back. The UI thread beats once a second; a background thread checks.
internal sealed class UiStallWatchdog : IDisposable
{
    private static readonly TimeSpan BeatInterval = TimeSpan.FromSeconds(1);

    private readonly SessionLog log;
    private readonly DispatcherTimer beat;
    private readonly UiStallDetector detector = new();
    private readonly Thread checker;
    private readonly ManualResetEventSlim stop = new(false);
    private long lastBeatMs = Environment.TickCount64;

    public UiStallWatchdog(Dispatcher dispatcher, SessionLog log)
    {
        this.log = log;
        beat = new DispatcherTimer(BeatInterval, DispatcherPriority.Normal,
            (_, _) => Volatile.Write(ref lastBeatMs, Environment.TickCount64), dispatcher);
        checker = new Thread(Check) { IsBackground = true, Name = "UiStallWatchdog" };
        checker.Start();
    }

    private void Check()
    {
        while (!stop.Wait(BeatInterval))
        {
            string? line = detector.Observe(Volatile.Read(ref lastBeatMs), Environment.TickCount64);
            if (line is not null) log.Append(line);
        }
    }

    private int disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        beat.Stop();
        stop.Set();
        try { checker.Join(TimeSpan.FromSeconds(2)); } catch { }
        stop.Dispose();
    }
}
