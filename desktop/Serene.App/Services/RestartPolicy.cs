#nullable enable
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Backoff and crash-rate circuit breaker shared by Agent Runtime (message-contract 8), the renderer
// process and the app-wide unhandled exception handler.
// Defaults: restarts after 1 -> 2 -> 4 -> 8 -> 16 s; stops after 5 crashes within 2 minutes.
internal sealed class RestartPolicy
{
    public const int DefaultMaxCrashesInWindow = 5;
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(2);
    public static readonly int[] DefaultBackoffMs = { 1000, 2000, 4000, 8000, 16000 };

    private readonly int maxCrashesInWindow;
    private readonly long windowMs;
    private readonly int[] backoffMs;
    private readonly Func<long> clock;
    private readonly Queue<long> crashes = new();
    private readonly object gate = new();

    public RestartPolicy(int maxCrashesInWindow = DefaultMaxCrashesInWindow, TimeSpan? window = null,
        int[]? backoffMs = null, Func<long>? clock = null)
    {
        if (maxCrashesInWindow < 1) throw new ArgumentOutOfRangeException(nameof(maxCrashesInWindow));
        this.maxCrashesInWindow = maxCrashesInWindow;
        this.windowMs = (long)(window ?? DefaultWindow).TotalMilliseconds;
        this.backoffMs = backoffMs is { Length: > 0 } ? backoffMs : DefaultBackoffMs;
        this.clock = clock ?? UnixTime.NowMilliseconds;
    }

    public int RecentCrashCount
    {
        get
        {
            lock (gate)
            {
                Prune(clock());
                return crashes.Count;
            }
        }
    }

    // Records a crash and returns true with the restart delay, or false when the crash limit is reached.
    public bool TryRecordCrash(out TimeSpan delay)
    {
        lock (gate)
        {
            long now = clock();
            Prune(now);
            crashes.Enqueue(now);
            if (crashes.Count >= maxCrashesInWindow)
            {
                delay = TimeSpan.Zero;
                return false;
            }
            int index = Math.Min(crashes.Count - 1, backoffMs.Length - 1);
            delay = TimeSpan.FromMilliseconds(backoffMs[index]);
            return true;
        }
    }

    public void Reset()
    {
        lock (gate) crashes.Clear();
    }

    private void Prune(long now)
    {
        while (crashes.Count > 0 && now - crashes.Peek() > windowMs)
            crashes.Dequeue();
    }
}
