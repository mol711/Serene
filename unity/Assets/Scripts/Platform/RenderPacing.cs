using System;
using UnityEngine;

// Applies FrameRatePolicy in the built 3D app. Created automatically at startup, so no scene changes are needed.
// The Unity Editor is left as it is (Play keeps the editor's own pacing).
// SERENE_RENDER_STATS=1 logs the measured frame rate every 5 seconds to Player.log (for performance checks).
public sealed class RenderPacing : MonoBehaviour
{
    private const string StatsEnvironmentVariable = "SERENE_RENDER_STATS";
    private const float StatsIntervalSeconds = 5f;

    private bool logStats;
    private int framesSinceSample;
    private float sampleStart;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (Application.isEditor) return;
        var host = new GameObject(nameof(RenderPacing));
        host.hideFlags = HideFlags.HideInHierarchy;
        DontDestroyOnLoad(host);
        host.AddComponent<RenderPacing>();
    }

    private void Awake()
    {
        QualitySettings.vSyncCount = 0;
        Apply(Application.isFocused);
        logStats = Environment.GetEnvironmentVariable(StatsEnvironmentVariable) == "1";
        sampleStart = Time.realtimeSinceStartup;
    }

    private void Update()
    {
        if (!logStats) return;
        framesSinceSample++;
        float elapsed = Time.realtimeSinceStartup - sampleStart;
        if (elapsed < StatsIntervalSeconds) return;
        Debug.Log($"[RenderPacing] measured {framesSinceSample / elapsed:0.0} fps (target {Application.targetFrameRate}, focused {Application.isFocused})");
        framesSinceSample = 0;
        sampleStart = Time.realtimeSinceStartup;
    }

    private void OnApplicationFocus(bool hasFocus) => Apply(hasFocus);

    private static void Apply(bool hasFocus)
    {
        int target = FrameRatePolicy.TargetFor(hasFocus);
        if (Application.targetFrameRate == target) return;
        Application.targetFrameRate = target;
        Debug.Log($"[RenderPacing] target {target} fps ({(hasFocus ? "focused" : "background")})");
    }
}
