using System;
using System.Collections.Generic;
using Serene.Characters;
using Serene.Shared.Contract;
using UnityEngine;
using UniVRM10;

// The six contract expressions (message-contract 6.1): resolved through Assets/Resources/Serene/ExpressionMap.asset,
// with fallback to the built-in VRM 1.0 preset table if the asset cannot be loaded.
[RequireComponent(typeof(Vrm10Instance))]
public class CharacterExpressionController : MonoBehaviour, ICharacterExpressionTarget
{
    private readonly ExpressionMapResolver resolver = new ExpressionMapResolver();
    private Vrm10Instance model;
    private ExpressionMap expressionMap;
    private bool mapLoadAttempted;
    private float revertAt = -1f;

    public string CurrentExpression { get; private set; } = Expressions.Neutral;
    public event Action ExpressionChanged;

    private void Awake()
    {
        model = GetComponent<Vrm10Instance>();
        EnsureExpressionMapLoaded();
    }

    internal void CopyConfigurationFrom(CharacterExpressionController source)
    {
        if (source == null) return;
        model = GetComponent<Vrm10Instance>();
        EnsureExpressionMapLoaded();
    }

    // Automatic blinking: every 2.5-6 s (random), sometimes twice in a row. The eyelids close in 0.06 s, stay shut
    // 0.04 s and open in 0.10 s. Expressions with overrideBlink (UniVRM) still hide it. While something else owns
    // the blink weight (the mascot dozing off), AutoBlinkPaused stops it.
    private const float BlinkIntervalMin = 2.5f;
    private const float BlinkIntervalMax = 6f;
    private const float DoubleBlinkChance = 0.15f;
    private const float BlinkClose = 0.06f;
    private const float BlinkHold = 0.04f;
    private const float BlinkOpen = 0.10f;
    private const float BlinkLength = BlinkClose + BlinkHold + BlinkOpen;
    private float nextBlinkAt = -1f;
    private float blinkStartedAt = -1f;
    private bool doubleBlinkPending;

    public bool AutoBlinkPaused { get; set; }

    private void Update()
    {
        if (revertAt >= 0f && Time.time >= revertAt) TrySetExpression(Expressions.Neutral, null);
        UpdateBlink();
    }

    // Weight of the blink at t seconds into one blink (0 = open, 1 = shut).
    internal static float BlinkWeight(float t)
    {
        if (t <= 0f || t >= BlinkLength) return 0f;
        if (t < BlinkClose) return t / BlinkClose;
        if (t < BlinkClose + BlinkHold) return 1f;
        return 1f - (t - BlinkClose - BlinkHold) / BlinkOpen;
    }

    private void UpdateBlink()
    {
        float now = Time.unscaledTime;
        if (AutoBlinkPaused || model == null || model.Runtime == null || model.Runtime.Expression == null)
        {
            // The owner of the weight (dozing) sets it; start a fresh interval afterwards.
            blinkStartedAt = -1f;
            nextBlinkAt = -1f;
            return;
        }
        if (nextBlinkAt < 0f) nextBlinkAt = now + UnityEngine.Random.Range(BlinkIntervalMin, BlinkIntervalMax);
        if (blinkStartedAt < 0f)
        {
            if (now < nextBlinkAt) return;
            blinkStartedAt = now;
        }

        float t = now - blinkStartedAt;
        model.Runtime.Expression.SetWeight(ExpressionKey.Blink, BlinkWeight(t));
        if (t < BlinkLength) return;

        blinkStartedAt = -1f;
        bool again = !doubleBlinkPending && UnityEngine.Random.value < DoubleBlinkChance;
        doubleBlinkPending = again;
        nextBlinkAt = now + (again ? 0.12f : UnityEngine.Random.Range(BlinkIntervalMin, BlinkIntervalMax));
    }

    public bool TrySetExpression(string expression, int? durationMs)
    {
        if (!Expressions.IsKnown(expression) || model == null || model.Runtime == null || model.Runtime.Expression == null)
            return false;

        EnsureExpressionMapLoaded();
        Vrm10RuntimeExpression runtimeExpression = model.Runtime.Expression;
        IDictionary<ExpressionKey, float> modelWeights = runtimeExpression.GetWeights();
        IReadOnlyList<ExpressionRuleEntry> rules = expressionMap != null ? expressionMap.ToRules() : null;

        List<ExpressionWeightTarget> operations = resolver.ResolveWeights(
            rules,
            expression,
            key => TryCreateVrmKey(key, out ExpressionKey vrmKey) && modelWeights != null && modelWeights.ContainsKey(vrmKey),
            message => Debug.LogWarning(message, this));

        foreach (ExpressionWeightTarget operation in operations)
        {
            if (TryCreateVrmKey(operation.Key, out ExpressionKey vrmKey))
                runtimeExpression.SetWeight(vrmKey, operation.Weight);
        }

        revertAt = expression != Expressions.Neutral && durationMs.HasValue && durationMs.Value > 0
            ? Time.time + durationMs.Value / 1000f : -1f;
        if (CurrentExpression == expression) return true;
        CurrentExpression = expression;
        ExpressionChanged?.Invoke();
        return true;
    }

    private void EnsureExpressionMapLoaded()
    {
        if (mapLoadAttempted) return;
        mapLoadAttempted = true;
        try
        {
            expressionMap = ExpressionMap.LoadDefault();
        }
        catch (Exception ex)
        {
            expressionMap = null;
            Debug.LogWarning("ExpressionMap の読み込みに失敗しました: " + ex.Message, this);
        }
    }

    private static bool TryCreateVrmKey(ExpressionTargetKey key, out ExpressionKey vrmKey)
    {
        vrmKey = default;
        if (key.IsCustom)
        {
            if (string.IsNullOrWhiteSpace(key.KeyId)) return false;
            vrmKey = ExpressionKey.CreateCustom(key.KeyId);
            return true;
        }
        if (!Enum.TryParse(key.KeyId, false, out ExpressionPreset preset) || preset == ExpressionPreset.custom)
            return false;
        vrmKey = ExpressionKey.CreateFromPreset(preset);
        return true;
    }
}
