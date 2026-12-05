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
    [SerializeField] private bool showDebugButton = true;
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
        showDebugButton = source.showDebugButton;
        model = GetComponent<Vrm10Instance>();
        EnsureExpressionMapLoaded();
    }

    private void Update()
    {
        if (revertAt >= 0f && Time.time >= revertAt) TrySetExpression(Expressions.Neutral, null);
    }

    private void OnGUI()
    {
        if (!showDebugButton) return;
        bool neutral = CurrentExpression == Expressions.Neutral;
        if (GUI.Button(new Rect(16, 16, 160, 36), neutral ? "Test expression" : "Reset expression"))
            TrySetExpression(neutral ? Expressions.Happy : Expressions.Neutral, null);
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
