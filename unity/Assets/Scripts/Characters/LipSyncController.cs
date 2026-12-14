using System.Collections.Generic;
using Serene.Shared.Contract;
using UnityEngine;
using UniVRM10;

// Mouth movement while Serene reads a reply aloud (speech.mouth, contract version 1.7, ticket V3):
// plays the openness levels from receipt and drives the VRM 1.0 "aa" expression. Added at run time by
// RuntimePipeClient when the first speech.mouth arrives, so the character prefabs stay unchanged.
[RequireComponent(typeof(Vrm10Instance))]
public class LipSyncController : MonoBehaviour
{
    private static readonly ExpressionKey MouthKey = ExpressionKey.CreateFromPreset(ExpressionPreset.aa);

    private Vrm10Instance model;
    private List<float> levels = new List<float>();
    private int frameMs = SpeechMouthRules.FrameMs;
    private float startedAt = -1f;
    private bool mouthDriven;

    public bool IsSpeaking => startedAt >= 0f;

    private void Awake()
    {
        model = GetComponent<Vrm10Instance>();
    }

    public void Play(int frameMilliseconds, IReadOnlyList<float> newLevels)
    {
        levels = newLevels != null ? new List<float>(newLevels) : new List<float>();
        frameMs = frameMilliseconds;
        startedAt = levels.Count > 0 ? Time.unscaledTime : -1f;
        if (levels.Count == 0) SetMouth(0f);
    }

    private void Update()
    {
        if (startedAt < 0f) return;
        double elapsedMs = (Time.unscaledTime - startedAt) * 1000.0;
        if (elapsedMs >= (double)levels.Count * frameMs)
        {
            startedAt = -1f;
            SetMouth(0f);
            return;
        }
        SetMouth(SpeechMouthRules.LevelAt(levels, frameMs, elapsedMs));
    }

    private void OnDisable()
    {
        startedAt = -1f;
        SetMouth(0f);
    }

    private void SetMouth(float weight)
    {
        if (model == null || model.Runtime == null || model.Runtime.Expression == null) return;
        if (weight <= 0f && !mouthDriven) return;
        model.Runtime.Expression.SetWeight(MouthKey, Mathf.Clamp01(weight));
        mouthDriven = weight > 0f;
    }
}
