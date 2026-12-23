using System;
using System.Collections.Generic;
using Serene.Characters;
using Serene.Shared.Contract;
using UnityEngine;
using UniVRM10;

// Maps the 6 contract expression names (neutral, happy, angry, sad, relaxed, surprised)
// to one or more VRM 1.0 preset or custom Expressions with weights (0..1).
// Loaded from Assets/Resources/Serene/ExpressionMap.asset (no scene or prefab wiring needed).
[CreateAssetMenu(menuName = "Serene/Expression Map", fileName = "ExpressionMap")]
public sealed class ExpressionMap : ScriptableObject
{
    public const string ResourcePath = "Serene/ExpressionMap";

    [Serializable]
    public sealed class ExpressionBinding
    {
        [Tooltip("標準の VRM Expression プリセット。独自の表情を使うときは custom を選び、Custom Name に名前を入力します。")]
        public ExpressionPreset preset = ExpressionPreset.happy;

        [Tooltip("Preset が custom のときに使う、表情エディターで作った独自の Expression の名前。")]
        public string customName = "";

        [Range(0f, 1f)]
        public float weight = 1f;
    }

    [Serializable]
    public sealed class Entry
    {
        [Tooltip("契約の表情名: neutral / happy / angry / sad / relaxed / surprised")]
        public string expressionName = "";

        public List<ExpressionBinding> bindings = new List<ExpressionBinding>();
    }

    [SerializeField] private List<Entry> entries = new List<Entry>();

    public IReadOnlyList<Entry> Entries => entries;

    public static ExpressionMap LoadDefault() => Resources.Load<ExpressionMap>(ResourcePath);

    public bool HasEntry(string expressionName)
    {
        if (string.IsNullOrWhiteSpace(expressionName) || entries == null) return false;
        string target = expressionName.Trim();
        foreach (Entry entry in entries)
        {
            if (entry != null && string.Equals((entry.expressionName ?? string.Empty).Trim(), target, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public List<ExpressionRuleEntry> ToRules()
    {
        var result = new List<ExpressionRuleEntry>();
        if (entries == null) return result;
        foreach (Entry entry in entries)
        {
            if (entry == null) continue;
            var targets = new List<ExpressionWeightTarget>();
            if (entry.bindings != null)
            {
                foreach (ExpressionBinding binding in entry.bindings)
                {
                    if (binding == null) continue;
                    bool isCustom = binding.preset == ExpressionPreset.custom;
                    string keyId = isCustom ? (binding.customName ?? string.Empty) : binding.preset.ToString();
                    targets.Add(new ExpressionWeightTarget(new ExpressionTargetKey(isCustom, keyId), binding.weight));
                }
            }
            result.Add(new ExpressionRuleEntry(entry.expressionName, targets));
        }
        return result;
    }

    public void SetDefaultEntries()
    {
        entries = new List<Entry>
        {
            new Entry { expressionName = Expressions.Neutral, bindings = new List<ExpressionBinding>() },
            SinglePreset(Expressions.Happy, ExpressionPreset.happy),
            SinglePreset(Expressions.Angry, ExpressionPreset.angry),
            SinglePreset(Expressions.Sad, ExpressionPreset.sad),
            SinglePreset(Expressions.Relaxed, ExpressionPreset.relaxed),
            SinglePreset(Expressions.Surprised, ExpressionPreset.surprised)
        };
    }

    private static Entry SinglePreset(string expressionName, ExpressionPreset preset) => new Entry
    {
        expressionName = expressionName,
        bindings = new List<ExpressionBinding>
        {
            new ExpressionBinding { preset = preset, customName = "", weight = 1f }
        }
    };
}
