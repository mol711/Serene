using System;
using System.Collections.Generic;
using Serene.Characters;
using UnityEngine;
using UniVRM10;

// Switches the active VRM character model at runtime from CharacterRoster without modifying the scene or prefabs.
// Preserves component settings, AnimatorController and the live Pipe B connection, and persists selection via PlayerPrefs.
internal sealed class CharacterModelSwitcher
{
    private const string PreferenceKey = "Serene.Character.ModelId";

    private readonly FurnitureEditController furnitureController;
    private readonly List<CharacterRoster.Entry> entries;
    private RuntimeAnimatorController cachedAnimatorController;
    private CharacterActionController currentActions;
    private int currentIndex = -1;

    private CharacterModelSwitcher(
        FurnitureEditController furnitureController,
        List<CharacterRoster.Entry> entries,
        CharacterActionController initialActions)
    {
        this.furnitureController = furnitureController;
        this.entries = entries;
        currentActions = initialActions;
        if (initialActions != null)
        {
            Animator animator = initialActions.GetComponentInChildren<Animator>(true);
            if (animator != null) cachedAnimatorController = animator.runtimeAnimatorController;
        }
    }

    public CharacterActionController CurrentActions => currentActions;

    public static CharacterModelSwitcher Initialize(
        FurnitureEditController furnitureController,
        CharacterActionController initialActions,
        out CharacterActionController activeActions)
    {
        activeActions = initialActions;
        if (initialActions == null) return null;

        CharacterRoster roster = CharacterRoster.LoadDefault();
        List<CharacterRoster.Entry> validEntries = roster != null
            ? roster.CollectValidEntries()
            : new List<CharacterRoster.Entry>();
        var switcher = new CharacterModelSwitcher(furnitureController, validEntries, initialActions);
        if (validEntries.Count == 0) return switcher;

        string savedModelId = LoadSavedModelId();
        int targetIndex = FindIndexByModelId(validEntries, savedModelId);
        if (targetIndex < 0) targetIndex = 0;

        CharacterRoster.Entry target = validEntries[targetIndex];
        RuntimePipeClient pipe = initialActions.GetComponent<RuntimePipeClient>();
        string sceneModelId = pipe != null
            ? pipe.CurrentModelId
            : initialActions.transform.root.name.ToLowerInvariant();

        if (string.Equals(sceneModelId, target.modelId, StringComparison.Ordinal))
        {
            switcher.currentIndex = targetIndex;
            pipe?.SetModelId(target.modelId, notifyIfConnected: false);
            return switcher;
        }

        if (switcher.TrySwitchToIndex(targetIndex, saveSelection: false))
        {
            activeActions = switcher.currentActions;
        }
        else
        {
            int sceneIndex = FindIndexByModelId(validEntries, sceneModelId);
            switcher.currentIndex = sceneIndex >= 0 ? sceneIndex : 0;
        }

        return switcher;
    }

    public bool TrySwitchToNext(out CharacterActionController updatedActions)
    {
        updatedActions = currentActions;
        if (entries == null || entries.Count <= 1) return false;

        if (currentActions == null || !currentActions.IsStandingIdle)
        {
            Debug.LogWarning("モデルを切り替えられません。立って待機している状態（Idle）のときに押してください。", currentActions);
            return false;
        }

        int nextIndex = currentIndex >= 0 ? (currentIndex + 1) % entries.Count : 0;
        if (nextIndex == currentIndex) return false;

        if (!TrySwitchToIndex(nextIndex, saveSelection: true)) return false;
        updatedActions = currentActions;
        return true;
    }

    private bool TrySwitchToIndex(int targetIndex, bool saveSelection)
    {
        if (targetIndex < 0 || targetIndex >= entries.Count || currentActions == null) return false;

        CharacterRoster.Entry entry = entries[targetIndex];
        if (entry == null || entry.prefab == null || !CharacterModelId.IsValid(entry.modelId))
        {
            Debug.LogWarning("名簿のモデル設定が正しくないため切り替えできません。");
            return false;
        }

        if (!HasRequiredVrmComponents(entry.prefab, out string missingReason))
        {
            Debug.LogWarning($"モデル '{entry.modelId}' に切り替えできません: {missingReason}", entry.prefab);
            return false;
        }

        GameObject oldModel = currentActions.gameObject;
        Transform oldTransform = oldModel.transform;
        Animator oldAnimator = oldModel.GetComponentInChildren<Animator>(true);
        CharacterExpressionController oldExpressions = oldModel.GetComponent<CharacterExpressionController>();
        RuntimePipeClient oldPipe = oldModel.GetComponent<RuntimePipeClient>();

        RuntimeAnimatorController controller = oldAnimator != null && oldAnimator.runtimeAnimatorController != null
            ? oldAnimator.runtimeAnimatorController
            : cachedAnimatorController;
        if (controller != null) cachedAnimatorController = controller;

        GameObject newModel = UnityEngine.Object.Instantiate(
            entry.prefab,
            oldTransform.position,
            oldTransform.rotation,
            oldTransform.parent);
        newModel.name = entry.modelId;

        if (!HasRequiredVrmComponents(newModel, out string instanceReason))
        {
            UnityEngine.Object.Destroy(newModel);
            Debug.LogWarning($"モデル '{entry.modelId}' の生成後に必要な部品が見つかりません: {instanceReason}");
            return false;
        }

        Animator newAnimator = newModel.GetComponentInChildren<Animator>(true);
        if (controller != null) newAnimator.runtimeAnimatorController = controller;
        newAnimator.applyRootMotion = false;
        if (oldAnimator != null)
        {
            newAnimator.cullingMode = oldAnimator.cullingMode;
            newAnimator.updateMode = oldAnimator.updateMode;
        }

        CharacterExpressionController newExpressions = newModel.GetComponent<CharacterExpressionController>();
        if (newExpressions == null) newExpressions = newModel.AddComponent<CharacterExpressionController>();
        if (oldExpressions != null) newExpressions.CopyConfigurationFrom(oldExpressions);

        CharacterActionController newActions = newModel.GetComponent<CharacterActionController>();
        if (newActions == null) newActions = newModel.AddComponent<CharacterActionController>();
        newActions.CopyConfigurationFrom(currentActions);

        RuntimePipeClient newPipe = oldPipe != null
            ? RuntimePipeClient.AttachWithHandoff(newModel, oldPipe, entry.modelId, furnitureController)
            : null;

        oldModel.SetActive(false);
        UnityEngine.Object.Destroy(oldModel);

        currentActions = newActions;
        currentIndex = targetIndex;

        if (saveSelection) SaveSelectedModelId(entry.modelId);
        newPipe?.NotifyModelChanged();

        string label = string.IsNullOrWhiteSpace(entry.displayName) ? entry.modelId : entry.displayName;
        Debug.Log($"キャラクターモデルを切り替えました: {label} ({entry.modelId})", newModel);
        return true;
    }

    private static bool HasRequiredVrmComponents(GameObject model, out string reason)
    {
        if (model == null)
        {
            reason = "Prefab が未設定です。";
            return false;
        }
        if (model.GetComponent<Vrm10Instance>() == null)
        {
            reason = "Vrm10Instance がありません。";
            return false;
        }
        Animator animator = model.GetComponentInChildren<Animator>(true);
        if (animator == null)
        {
            reason = "Animator がありません。";
            return false;
        }
        bool isHumanoid = animator.isHuman || (animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman);
        if (!isHumanoid)
        {
            reason = "Animator が Humanoid ではありません。";
            return false;
        }
        reason = null;
        return true;
    }

    private static int FindIndexByModelId(List<CharacterRoster.Entry> list, string modelId)
    {
        if (string.IsNullOrEmpty(modelId)) return -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].modelId, modelId, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    private static string LoadSavedModelId()
    {
        try
        {
            return PlayerPrefs.GetString(PreferenceKey, string.Empty);
        }
        catch (PlayerPrefsException ex)
        {
            Debug.LogWarning($"選んだキャラクターモデルの読み込みに失敗しました: {ex.Message}");
            return string.Empty;
        }
    }

    private static void SaveSelectedModelId(string modelId)
    {
        try
        {
            PlayerPrefs.SetString(PreferenceKey, modelId ?? string.Empty);
            PlayerPrefs.Save();
        }
        catch (PlayerPrefsException ex)
        {
            Debug.LogWarning($"選んだキャラクターモデルの保存に失敗しました: {ex.Message}");
        }
    }
}
