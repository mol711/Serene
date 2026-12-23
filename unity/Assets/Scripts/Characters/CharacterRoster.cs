using System;
using System.Collections.Generic;
using Serene.Characters;
using UnityEngine;

// Catalog of selectable 3D character models (VRM prefabs) loaded from Assets/Resources/Serene/CharacterRoster.asset.
// No scene or prefab references are required; CharacterModelSwitcher reads this roster at runtime.
[CreateAssetMenu(menuName = "Serene/Character Roster", fileName = "CharacterRoster")]
public sealed class CharacterRoster : ScriptableObject
{
    public const string ResourcePath = "Serene/CharacterRoster";
    public const string DefaultModelId = "mogana";
    public const string DefaultDisplayName = "もがな";
    public const string ShinoModelId = "sendagaya-shino";
    public const string ShinoDisplayName = "千駄ヶ谷 篠";

    [Serializable]
    public sealed class Entry
    {
        [Tooltip("モデル ID（小文字の半角英数字とハイフン。例: mogana, sendagaya-shino）。settings.json の modelPersonas と合わせます。")]
        public string modelId = "";

        [Tooltip("表示名（例: もがな、千駄ヶ谷 篠）。")]
        public string displayName = "";

        [Tooltip("VRM の Prefab（Humanoid Animator と Vrm10Instance を持つもの）。")]
        public GameObject prefab;
    }

    [SerializeField] private List<Entry> entries = new List<Entry>();

    public IReadOnlyList<Entry> Entries => entries;

    public static CharacterRoster LoadDefault() => Resources.Load<CharacterRoster>(ResourcePath);

    public bool HasModelId(string modelId)
    {
        if (string.IsNullOrEmpty(modelId) || entries == null) return false;
        foreach (Entry entry in entries)
        {
            if (entry != null && string.Equals(entry.modelId, modelId, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public List<Entry> CollectValidEntries()
    {
        var result = new List<Entry>();
        if (entries == null) return result;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Entry entry in entries)
        {
            if (entry == null || entry.prefab == null) continue;
            string id = entry.modelId ?? string.Empty;
            if (!CharacterModelId.IsValid(id)) continue;
            if (seen.Add(id)) result.Add(entry);
        }
        return result;
    }

    public void SetDefaultEntries(GameObject moganaPrefab, GameObject shinoPrefab)
    {
        entries = new List<Entry>();
        if (moganaPrefab != null)
        {
            entries.Add(new Entry
            {
                modelId = DefaultModelId,
                displayName = DefaultDisplayName,
                prefab = moganaPrefab
            });
        }
        if (shinoPrefab != null)
        {
            entries.Add(new Entry
            {
                modelId = ShinoModelId,
                displayName = ShinoDisplayName,
                prefab = shinoPrefab
            });
        }
    }

    public bool PrependIfMissing(string modelId, string displayName, GameObject prefab)
    {
        if (string.IsNullOrEmpty(modelId) || prefab == null) return false;
        if (entries == null) entries = new List<Entry>();
        if (HasModelId(modelId)) return false;

        entries.Insert(0, new Entry
        {
            modelId = modelId,
            displayName = displayName ?? string.Empty,
            prefab = prefab
        });
        return true;
    }
}
