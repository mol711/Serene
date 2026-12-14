using System;
using System.Diagnostics;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

// Writes to the Unity log when the main thread stops finishing frames, and what it was doing then.
// The main thread also answers Windows messages, so when it stops the renderer is "not responding" and Windows may
// close it; the Unity log then ended without saying why. A background thread watches a heartbeat that the main
// thread updates every frame, and logs the last step marked with Mark() (frame phases here, native calls in the
// mascot code). Debug.Log is safe to call from another thread and still reaches the log while the main thread waits.
//
// Player only (the Editor stops the main thread for imports and reloads). SERENE_WATCHDOG=0 turns it off.
public static class MainThreadWatchdog
{
    public const string EnvironmentVariable = "SERENE_WATCHDOG";
    public const double StallSeconds = 2.0;
    private const int CheckIntervalMs = 250;
    // After the first report, report again while still stopped (a hang that lasts, as opposed to a slow frame).
    private static readonly double[] RepeatAfterSeconds = { 5.0, 10.0, 30.0, 60.0 };

    private static long heartbeat;      // Stopwatch timestamp of the last frame
    private static long stepSince;      // Stopwatch timestamp when the current step started
    private static string step = "start";
    private static Thread watcher;

    public static string CurrentStep => Volatile.Read(ref step);

    // Names what the main thread does next (cheap: two writes). Call it before work that may wait on Windows,
    // the GPU or another process, so a stall names it.
    public static void Mark(string name)
    {
        Volatile.Write(ref step, name);
        Interlocked.Exchange(ref stepSince, Stopwatch.GetTimestamp());
    }

    // Text for one stall report; public for tests of the wording.
    public static string Describe(double stalledSeconds, string lastStep, double stepSeconds, DateTime lastFrameAt) =>
        $"[Watchdog] main thread has not finished a frame for {stalledSeconds:0.0} s (last frame {lastFrameAt:HH:mm:ss.fff}); " +
        $"last step: {lastStep} (for {stepSeconds:0.0} s)";

#if !UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Install()
    {
        if (Environment.GetEnvironmentVariable(EnvironmentVariable) == "0" || watcher != null) return;
        Beat();
        var host = new GameObject("MainThreadWatchdog") { hideFlags = HideFlags.HideAndDontSave };
        UnityEngine.Object.DontDestroyOnLoad(host);
        host.AddComponent<Heartbeat>();
        RenderPipelineManager.beginContextRendering += (_, __) => Mark("rendering");
        RenderPipelineManager.endContextRendering += (_, __) => Mark("after rendering (present, end of frame)");
        Application.quitting += () => Mark("quitting");
        watcher = new Thread(Watch) { IsBackground = true, Name = "Serene main-thread watchdog" };
        watcher.Start();
        Debug.Log($"[Watchdog] watching the main thread (report after {StallSeconds:0.0} s without a frame)");
    }
#endif

    private static void Beat() => Interlocked.Exchange(ref heartbeat, Stopwatch.GetTimestamp());

    private static double SecondsSince(long timestamp) =>
        (Stopwatch.GetTimestamp() - timestamp) / (double)Stopwatch.Frequency;

    private static void Watch()
    {
        long reportedBeat = 0;
        int repeats = 0;
        double stalledAtLastReport = 0;
        string stalledStep = null;
        while (true)
        {
            Thread.Sleep(CheckIntervalMs);
            long beat = Interlocked.Read(ref heartbeat);
            double stalled = SecondsSince(beat);
            if (stalled < StallSeconds)
            {
                if (reportedBeat != 0)
                {
                    Debug.Log($"[Watchdog] main thread is back after {stalledAtLastReport:0.0}+ s (it was at: {stalledStep})");
                    reportedBeat = 0;
                    repeats = 0;
                }
                continue;
            }
            bool first = reportedBeat != beat;
            bool repeat = !first && repeats < RepeatAfterSeconds.Length && stalled >= RepeatAfterSeconds[repeats];
            if (!first && !repeat) continue;
            if (first) { reportedBeat = beat; repeats = 0; }
            else repeats++;
            stalledStep = CurrentStep;
            stalledAtLastReport = stalled;
            DateTime lastFrame = DateTime.Now.AddSeconds(-stalled);
            Debug.Log(Describe(stalled, stalledStep, SecondsSince(Interlocked.Read(ref stepSince)), lastFrame));
        }
    }

    // Runs first in every frame (Update) and marks the frame phases.
    [DefaultExecutionOrder(-32000)]
    private sealed class Heartbeat : MonoBehaviour
    {
        private void Update()
        {
            Beat();
            Mark("Update (scripts)");
        }

        private void LateUpdate() => Mark("LateUpdate (scripts)");
    }
}
