using System;
using Serene.Shared.Contract;
using UnityEngine;
using UniVRM10;

// The six contract expressions (message-contract 6.1): VRM 1.0 presets present on every model, plus neutral.
[RequireComponent(typeof(Vrm10Instance))]
public class CharacterExpressionController : MonoBehaviour, ICharacterExpressionTarget
{
    private static readonly (string Name, ExpressionPreset Preset)[] Presets =
    {
        (Expressions.Happy, ExpressionPreset.happy),
        (Expressions.Angry, ExpressionPreset.angry),
        (Expressions.Sad, ExpressionPreset.sad),
        (Expressions.Relaxed, ExpressionPreset.relaxed),
        (Expressions.Surprised, ExpressionPreset.surprised),
    };

    [SerializeField] private bool showDebugButton = true;
    private Vrm10Instance model;
    private float revertAt = -1f;

    public string CurrentExpression { get; private set; } = Expressions.Neutral;
    public event Action ExpressionChanged;

    private void Awake()
    {
        model = GetComponent<Vrm10Instance>();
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
        if (!Expressions.IsKnown(expression) || model == null || model.Runtime == null) return false;
        foreach (var (name, preset) in Presets)
            model.Runtime.Expression.SetWeight(ExpressionKey.CreateFromPreset(preset), name == expression ? 1f : 0f);
        revertAt = expression != Expressions.Neutral && durationMs.HasValue && durationMs.Value > 0
            ? Time.time + durationMs.Value / 1000f : -1f;
        if (CurrentExpression == expression) return true;
        CurrentExpression = expression;
        ExpressionChanged?.Invoke();
        return true;
    }
}
