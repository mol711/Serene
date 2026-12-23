using System;
using UnityEditor;
using UnityEngine;

// Creates or updates Assets/Resources/Serene/CharacterRoster.asset with default entries (1: mogana, 2: sendagaya-shino)
// without altering existing entries. If an existing roster lacks mogana, prepends it at index 0.
// Batch entry point: -executeMethod SereneCharacterRoster.Create
public static class SereneCharacterRoster
{
    public const string AssetPath = "Assets/Resources/Serene/CharacterRoster.asset";
    public const string MoganaVrmPath = "Assets/3Dmodels/Mogana/mogana.vrm";
    public const string ShinoVrmPath = "Assets/3Dmodels/Sendagaya_shino/sendagaya-shino.vrm";

    [MenuItem("Serene/Create Character Roster")]
    public static void Create()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Stop Play mode before creating CharacterRoster.");

        bool repairedImports = false;
        CharacterRoster existing = AssetDatabase.LoadAssetAtPath<CharacterRoster>(AssetPath);
        if (existing != null)
        {
            if (existing.HasModelId(CharacterRoster.DefaultModelId))
            {
                Debug.Log("SERENE_CHARACTER_ROSTER_OK: kept existing " + AssetPath);
                return;
            }

            GameObject moganaPrefabForUpdate = LoadVrmPrefab(MoganaVrmPath, ref repairedImports);
            if (moganaPrefabForUpdate == null)
            {
                Debug.LogWarning("SereneCharacterRoster: VRM prefab not found; skipped adding 'mogana': " + MoganaVrmPath);
                return;
            }

            existing.PrependIfMissing(
                CharacterRoster.DefaultModelId,
                CharacterRoster.DefaultDisplayName,
                moganaPrefabForUpdate);
            EditorUtility.SetDirty(existing);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("SERENE_CHARACTER_ROSTER_OK: prepended 'mogana' to existing " + AssetPath);
            return;
        }

        GameObject moganaPrefab = LoadVrmPrefab(MoganaVrmPath, ref repairedImports);
        if (moganaPrefab == null)
            Debug.LogWarning("SereneCharacterRoster: VRM prefab not found; skipped adding 'mogana': " + MoganaVrmPath);

        GameObject shinoPrefab = LoadVrmPrefab(ShinoVrmPath, ref repairedImports);
        if (shinoPrefab == null)
            Debug.LogWarning("SereneCharacterRoster: VRM prefab not found; skipped adding 'sendagaya-shino': " + ShinoVrmPath);

        EnsureResourcesSereneFolder();

        CharacterRoster roster = ScriptableObject.CreateInstance<CharacterRoster>();
        roster.SetDefaultEntries(moganaPrefab, shinoPrefab);
        AssetDatabase.CreateAsset(roster, AssetPath);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log($"SERENE_CHARACTER_ROSTER_OK: created {AssetPath} (entries={roster.Entries.Count}).");
    }

    private static GameObject LoadVrmPrefab(string path, ref bool repairedImports)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (prefab != null || repairedImports) return prefab;

        SereneStartup.EnsureModelImports();
        repairedImports = true;
        return AssetDatabase.LoadAssetAtPath<GameObject>(path);
    }

    private static void EnsureResourcesSereneFolder()
    {
        if (!AssetDatabase.IsValidFolder("Assets/Resources"))
            AssetDatabase.CreateFolder("Assets", "Resources");
        if (!AssetDatabase.IsValidFolder("Assets/Resources/Serene"))
            AssetDatabase.CreateFolder("Assets/Resources", "Serene");
    }
}
