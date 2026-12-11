#nullable enable
namespace Serene.Desktop;

// Decides, from the last UI heartbeat, when the UI thread has stalled and when it is back.
// Pure logic (no WPF) so the regression tests can drive it with fake clock values.
internal sealed class UiStallDetector
{
    public const long DefaultThresholdMs = 5000;

    private readonly long thresholdMs;
    private bool stalled;
    private long stalledSinceMs;

    public UiStallDetector(long thresholdMs = DefaultThresholdMs)
    {
        if (thresholdMs < 1) throw new ArgumentOutOfRangeException(nameof(thresholdMs));
        this.thresholdMs = thresholdMs;
    }

    public bool IsStalled => stalled;

    // Returns a log line when the state changes, otherwise null.
    // lastBeatMs: clock value of the last heartbeat the UI thread wrote; nowMs: the current clock value.
    public string? Observe(long lastBeatMs, long nowMs)
    {
        long silence = nowMs - lastBeatMs;
        if (!stalled && silence >= thresholdMs)
        {
            stalled = true;
            stalledSinceMs = lastBeatMs;
            return $"UI stalled: no heartbeat for {silence} ms";
        }
        if (stalled && silence < thresholdMs)
        {
            stalled = false;
            return $"UI responding again after {lastBeatMs - stalledSinceMs} ms";
        }
        return null;
    }
}
