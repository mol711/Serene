using System;
using UnityEngine;
using UnityEngine.Rendering;

[RequireComponent(typeof(Camera))]
public sealed class LockRenderProbe : MonoBehaviour
{
    private Camera measuredCamera;
    private long updates;
    private long cameraRenders;
    private double nextSample;

    private void OnEnable()
    {
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = 30;

        measuredCamera = GetComponent<Camera>();
        nextSample = Time.realtimeSinceStartupAsDouble;
        RenderPipelineManager.endCameraRendering += CountCameraRender;
        Debug.Log($"[LockProbe] {DateTimeOffset.Now:O} started");
    }

    private void OnDisable()
    {
        RenderPipelineManager.endCameraRendering -= CountCameraRender;
    }

    private void Update()
    {
        updates++;
        double now = Time.realtimeSinceStartupAsDouble;
        if (now < nextSample)
            return;

        Debug.Log($"[LockProbe] {DateTimeOffset.Now:O} elapsed={now:F2}s " +
                  $"updates={updates} cameraRenders={cameraRenders}");
        nextSample = now + 1.0;
    }

    private void CountCameraRender(ScriptableRenderContext context, Camera camera)
    {
        if (camera == measuredCamera)
            cameraRenders++;
    }
}
