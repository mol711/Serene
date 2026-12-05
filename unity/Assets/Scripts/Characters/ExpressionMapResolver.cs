#nullable disable
using System;
using System.Collections.Generic;
using Serene.Shared.Contract;

namespace Serene.Characters
{
    public readonly struct ExpressionTargetKey : IEquatable<ExpressionTargetKey>
    {
        public ExpressionTargetKey(bool isCustom, string keyId)
        {
            IsCustom = isCustom;
            KeyId = keyId ?? string.Empty;
        }

        public bool IsCustom { get; }
        public string KeyId { get; }

        public bool Equals(ExpressionTargetKey other) =>
            IsCustom == other.IsCustom && string.Equals(KeyId, other.KeyId, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is ExpressionTargetKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return ((IsCustom ? 1 : 0) * 397) ^ StringComparer.Ordinal.GetHashCode(KeyId ?? string.Empty);
            }
        }

        public override string ToString() => IsCustom ? "custom:" + KeyId : "preset:" + KeyId;
    }

    public readonly struct ExpressionWeightTarget
    {
        public ExpressionWeightTarget(ExpressionTargetKey key, float weight)
        {
            Key = key;
            Weight = weight;
        }

        public ExpressionTargetKey Key { get; }
        public float Weight { get; }
    }

    public sealed class ExpressionRuleEntry
    {
        public ExpressionRuleEntry(string expressionName, IReadOnlyList<ExpressionWeightTarget> bindings)
        {
            ExpressionName = expressionName ?? string.Empty;
            Bindings = bindings ?? Array.Empty<ExpressionWeightTarget>();
        }

        public string ExpressionName { get; }
        public IReadOnlyList<ExpressionWeightTarget> Bindings { get; }
    }

    // Unity-free weight resolver for ExpressionMap (B4).
    // Resets every expression referenced by the map (or previously applied) to 0, then applies the
    // chosen expression's weights. Logs each missing-map / missing-key warning at most once and never throws.
    public sealed class ExpressionMapResolver
    {
        private static readonly ExpressionRuleEntry[] BuiltInFallback =
        {
            new ExpressionRuleEntry(Expressions.Neutral, Array.Empty<ExpressionWeightTarget>()),
            new ExpressionRuleEntry(Expressions.Happy, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "happy"), 1f) }),
            new ExpressionRuleEntry(Expressions.Angry, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "angry"), 1f) }),
            new ExpressionRuleEntry(Expressions.Sad, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "sad"), 1f) }),
            new ExpressionRuleEntry(Expressions.Relaxed, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "relaxed"), 1f) }),
            new ExpressionRuleEntry(Expressions.Surprised, new[] { new ExpressionWeightTarget(new ExpressionTargetKey(false, "surprised"), 1f) })
        };

        private readonly HashSet<string> warnedKeys = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<ExpressionTargetKey> previouslyAppliedKeys = new HashSet<ExpressionTargetKey>();

        public List<ExpressionWeightTarget> ResolveWeights(
            IReadOnlyList<ExpressionRuleEntry> mapEntries,
            string expression,
            Func<ExpressionTargetKey, bool> modelHasKey,
            Action<string> logWarning)
        {
            var operations = new List<ExpressionWeightTarget>();
            if (string.IsNullOrEmpty(expression) || modelHasKey == null) return operations;

            IReadOnlyList<ExpressionRuleEntry> activeEntries = mapEntries;
            if (activeEntries == null)
            {
                WarnOnce("missing-map",
                    "ExpressionMap.asset を読み込めませんでした。既定の標準プリセット表で動作します。",
                    logWarning);
                activeEntries = BuiltInFallback;
            }

            // Step 1: reset every expression mentioned anywhere in the map (and any previously applied key) to 0.
            var resetKeys = new HashSet<ExpressionTargetKey>();
            foreach (ExpressionTargetKey previous in previouslyAppliedKeys)
            {
                if (resetKeys.Add(previous) && modelHasKey(previous))
                    operations.Add(new ExpressionWeightTarget(previous, 0f));
            }
            previouslyAppliedKeys.Clear();

            ExpressionRuleEntry matched = null;
            foreach (ExpressionRuleEntry entry in activeEntries)
            {
                if (entry == null) continue;
                string entryName = (entry.ExpressionName ?? string.Empty).Trim();
                if (matched == null && string.Equals(entryName, expression, StringComparison.Ordinal))
                    matched = entry;

                if (entry.Bindings == null) continue;
                foreach (ExpressionWeightTarget binding in entry.Bindings)
                {
                    if (binding.Key.IsCustom && string.IsNullOrWhiteSpace(binding.Key.KeyId)) continue;
                    ExpressionTargetKey normalized = NormalizeKey(binding.Key);
                    if (resetKeys.Add(normalized) && modelHasKey(normalized))
                        operations.Add(new ExpressionWeightTarget(normalized, 0f));
                }
            }

            if (matched == null)
            {
                WarnOnce("missing-entry:" + expression,
                    $"ExpressionMap に表情 '{expression}' の行がありません。重みはすべて 0 にします。",
                    logWarning);
                return operations;
            }

            // Step 2: apply the chosen expression's weights, skipping invalid or missing model expressions with one warning.
            if (matched.Bindings == null) return operations;
            foreach (ExpressionWeightTarget binding in matched.Bindings)
            {
                if (binding.Key.IsCustom && string.IsNullOrWhiteSpace(binding.Key.KeyId))
                {
                    WarnOnce("empty-custom:" + expression,
                        $"ExpressionMap の表情 '{expression}' に独自の Expression 名が空の行があるためスキップします。",
                        logWarning);
                    continue;
                }

                ExpressionTargetKey normalized = NormalizeKey(binding.Key);
                if (!modelHasKey(normalized))
                {
                    WarnOnce("missing-key:" + normalized,
                        $"ExpressionMap の Expression '{normalized.KeyId}' ({(normalized.IsCustom ? "custom" : "preset")}) はモデルに存在しないためスキップします。",
                        logWarning);
                    continue;
                }

                float clamped = Clamp01(binding.Weight);
                operations.Add(new ExpressionWeightTarget(normalized, clamped));
                if (clamped > 0f) previouslyAppliedKeys.Add(normalized);
            }

            return operations;
        }

        private static ExpressionTargetKey NormalizeKey(ExpressionTargetKey key) =>
            key.IsCustom ? new ExpressionTargetKey(true, (key.KeyId ?? string.Empty).Trim()) : key;

        private static float Clamp01(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || value < 0f) return 0f;
            return value > 1f ? 1f : value;
        }

        private void WarnOnce(string dedupeKey, string message, Action<string> logWarning)
        {
            if (warnedKeys.Add(dedupeKey))
                logWarning?.Invoke(message);
        }
    }
}
