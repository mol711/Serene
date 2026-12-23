#nullable enable
namespace Serene.Desktop;

// What RendererResponsivenessWatch should do after one ping of the renderer window. Kept free of Windows calls so
// the timing rules can be tested.
internal enum RendererHangEvent
{
    None,
    // No answer for ReportAfter: write "not responding" to the session log.
    NotResponding,
    // No answer for DumpAfter: also save what the main thread waits on and a minidump (once per process).
    SaveEvidence,
    // Answers again after a reported stop.
    Recovered,
}

internal sealed class RendererHangTracker
{
    // Unity does not answer while it loads; stops in the first seconds are not counted.
    public static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan ReportAfter = TimeSpan.FromSeconds(2);
    // Windows calls a window hung after 5 s and may offer to close it; save the evidence before that.
    public static readonly TimeSpan DumpAfter = TimeSpan.FromSeconds(4);

    private readonly DateTimeOffset startedAt;
    private DateTimeOffset? silentSince;
    private bool reported;
    private bool evidenceSaved;

    public RendererHangTracker(DateTimeOffset startedAt) => this.startedAt = startedAt;

    // How long the renderer has not answered, or zero while it answers.
    public TimeSpan Silence(DateTimeOffset now) => silentSince is DateTimeOffset since ? now - since : TimeSpan.Zero;

    public RendererHangEvent Observe(DateTimeOffset now, bool answered)
    {
        if (answered)
        {
            bool wasReported = reported;
            silentSince = null;
            reported = false;
            return wasReported ? RendererHangEvent.Recovered : RendererHangEvent.None;
        }
        if (now - startedAt < StartupGrace) return RendererHangEvent.None;
        silentSince ??= now;
        TimeSpan silence = now - silentSince.Value;
        if (!evidenceSaved && silence >= DumpAfter)
        {
            evidenceSaved = true;
            reported = true;
            return RendererHangEvent.SaveEvidence;
        }
        if (!reported && silence >= ReportAfter)
        {
            reported = true;
            return RendererHangEvent.NotResponding;
        }
        return RendererHangEvent.None;
    }
}
