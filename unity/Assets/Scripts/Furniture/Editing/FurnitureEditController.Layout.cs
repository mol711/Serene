using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

public sealed partial class FurnitureEditController
{
    private bool TrySwitchRoom(RoomTemplate destination)
    {
        int buildIndex = gameObject.scene.buildIndex;
        if (destination == null || destination == roomTemplate || buildIndex < 0 ||
            !isEditMode || isLoadingLayout || isImportingFurniture) return false;
        furnitureDrag.Cancel();
        if (!TrySaveLayout()) return false;

        try
        {
            destination.SaveSelection();
            isLoadingLayout = true;
            resumeEditingInRoom = destination;
            if (SceneManager.LoadSceneAsync(buildIndex) != null) return true;
        }
        catch (Exception ex) when (ex is UnityException || ex is ArgumentException || ex is PlayerPrefsException)
        {
            Debug.LogWarning($"部屋を切り替えられません: {ex.Message}");
        }

        resumeEditingInRoom = null;
        isLoadingLayout = false;
        try
        {
            roomTemplate.SaveSelection();
        }
        catch (PlayerPrefsException ex)
        {
            Debug.LogWarning($"部屋の選択を復元できません: {ex.Message}");
        }
        return false;
    }

    public void SaveLayout() => TrySaveLayout();

    private bool ExportLockImage()
    {
        if (!isEditMode || isLoadingLayout || isImportingFurniture) return false;
        if (layoutLoadFailed)
        {
            Debug.LogWarning("配置の読み込みに失敗したため、ロック画面用の画像を出力できません。");
            return false;
        }
        if (transformPanel != null && !transformPanel.TryApplyPending())
        {
            Debug.LogWarning("家具の入力欄を修正してからロック画面用の画像を出力してください。");
            return false;
        }

        furnitureDrag.Cancel();
        selectionHighlight.Clear();
        string path = Path.Combine(Application.persistentDataPath, "lock-screen.png");
        try
        {
            RoomLockImage.Export(roomCamera, CollectLockImageExclusions(), path);
            Debug.Log($"ロック画面用の画像を出力しました: {path}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or UnityException)
        {
            Debug.LogWarning($"ロック画面用の画像を出力できませんでした: {ex.Message}");
            return false;
        }
    }

    // The room without the character, for the Windows wallpaper while the character is the mascot
    // (DisplayModeController). False while the room is not ready; the previous image stays in use then.
    public bool TryExportStillImage(string path, int width, int height)
    {
        if (isLoadingLayout || isImportingFurniture || layoutLoadFailed || roomCamera == null) return false;
        furnitureDrag.Cancel();
        selectionHighlight.Clear();
        try
        {
            RoomLockImage.Export(roomCamera, CollectLockImageExclusions(), path, width, height);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or UnityException)
        {
            Debug.LogWarning($"[Display] still image of the room failed: {ex.Message}");
            return false;
        }
    }

    private List<GameObject> CollectLockImageExclusions()
    {
        var roots = new List<GameObject>();
        if (lockImageExcludedRoots != null)
            foreach (Transform root in lockImageExcludedRoots)
                if (root != null && !roots.Contains(root.gameObject)) roots.Add(root.gameObject);
        if (characterActions != null && !roots.Contains(characterActions.gameObject)) roots.Add(characterActions.gameObject);
        // Older scenes can still specify root names. Missing former test models are harmless.
        if (roomCamera != null && lockImageExcludedRootNames != null)
            foreach (GameObject root in roomCamera.gameObject.scene.GetRootGameObjects())
                if (Array.IndexOf(lockImageExcludedRootNames, root.name) >= 0 && !roots.Contains(root)) roots.Add(root);
        return roots;
    }

    private void ShowSaveFeedback(string message)
    {
        if (saveButtonLabel == null) return;
        saveButtonLabel.text = message;
        saveFeedbackUntil = Time.unscaledTime + 4f;
    }

    private void ClearSaveFeedback()
    {
        saveFeedbackUntil = 0f;
        if (saveButtonLabel != null) saveButtonLabel.text = defaultSaveButtonText;
    }

    private bool TrySaveLayout()
    {
        if (!isEditMode || isLoadingLayout || isImportingFurniture)
        {
            return false;
        }

        if (transformPanel != null && !transformPanel.TryApplyPending())
        {
            ShowSaveFeedback("Check fields");
            return false;
        }

        bool saved = TryWriteLayout();
        ShowSaveFeedback(saved ? "Saved" : "Save failed (see log)");
        return saved;
    }

    private bool TryWriteLayout()
    {
        // Mascot mode cannot edit the room (the character stands on the mascot stage, away from the room).
        if (MascotRuntime.IsActive)
        {
            Debug.LogWarning("[Mascot] layout save skipped in mascot mode");
            return false;
        }
        if (layoutLoadFailed)
        {
            Debug.LogWarning("配置の読み込みに失敗したため保存を停止しました。ログを確認して原因を解消してください。");
            return false;
        }

        var items = new List<FurniturePlacement>();
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (EditableFurniture furniture in activeFurniture)
        {
            if (furniture == null)
            {
                Debug.LogWarning("保存対象に参照切れの家具があります。");
                return false;
            }

            if (string.IsNullOrWhiteSpace(furniture.FurnitureId))
            {
                Debug.LogWarning($"Furniture Id が未設定です: {furniture.name}", furniture);
                return false;
            }

            // シーンに配置済みの家具は、復元時に家具IDで照合できる。
            if (string.IsNullOrWhiteSpace(furniture.ModelId) &&
                !initialFurniture.Contains(furniture))
            {
                Debug.LogWarning($"Model Id が未設定です: {furniture.FurnitureId}", furniture);
                return false;
            }

            if (!ids.Add(furniture.FurnitureId))
            {
                Debug.LogWarning($"Furniture Id が重複しています: {furniture.FurnitureId}", furniture);
                return false;
            }

            Transform target = furniture.transform;
            items.Add(new FurniturePlacement
            {
                id = furniture.FurnitureId,
                modelId = furniture.ModelId,
                displayName = furniture.name,
                position = target.position,
                localRotation = target.localRotation,
                localScale = target.localScale,
                function = furniture.Function,
                displayAdjustment = furniture.DisplayAdjustment
            });
        }

        if (!TryGetFurnitureById(out var initialFurnitureById))
        {
            return false;
        }

        try
        {
            foreach (FurniturePlacement item in items)
            {
                FurniturePlacementValidator.Validate(item);
                if (IsImportedModel(item.modelId) &&
                    !File.Exists(importedModels.GetPath(item.modelId)))
                {
                    throw new FileNotFoundException("保存する家具のGLBが見つかりません。", item.modelId);
                }
            }

            foreach (FurniturePlacement item in missingModelPlacements)
            {
                if (!ids.Add(item.id))
                    throw new InvalidDataException($"未復元の家具とIDが重複しています: {item.id}");

                items.Add(item);
            }

            foreach (string id in initialFurnitureById.Keys)
            {
                if (!ids.Contains(id) && !removedInitialFurnitureIds.Contains(id))
                    throw new InvalidDataException($"初期配置の家具が保存一覧から抜けています: {id}");
            }

            var layout = new RoomLayout
            {
                version = items.Exists(item => !item.displayAdjustment.IsDefault) ? 10 :
                    items.Exists(item => IsModelReplacement(item, initialFurnitureById)) ? 9 :
                    items.Exists(item => item.function != FurnitureFunction.None) ? 8 :
                    items.Exists(item => item.modelId != null &&
                        item.modelId.StartsWith(SceneCopyPrefix, StringComparison.Ordinal)) ? 7 : 6,
                items = items.ToArray(),
                removedInitialIds = new List<string>(removedInitialFurnitureIds).ToArray()
            };
            RoomLayoutStore.Save(LayoutPath, layout);

            Debug.Log($"家具{items.Count}点の配置を保存しました: {LayoutPath}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.LogError($"配置を保存できませんでした: {ex.Message}");
            return false;
        }
    }

    private async Task LoadLayoutAsync()
    {
        if (!File.Exists(LayoutPath))
        {
            return;
        }

        if (!TryGetFurnitureById(out var furnitureById))
        {
            layoutLoadFailed = true;
            return;
        }

        try
        {
            RoomLayout layout = RoomLayoutStore.Load(LayoutPath);

            if (layout == null)
            {
                throw new InvalidDataException("配置データが空です。");
            }

            switch (layout.version)
            {
                case 1:
                case 2:
                    // 旧形式では家具1点の情報がJSONの直下にある。
                    RestorePlacement(
                        layout.items[0],
                        furnitureById,
                        restoreRotationAndScale: layout.version == 2);
                    break;

                case 3 when layout.items != null:
                    foreach (FurniturePlacement item in layout.items)
                    {
                        RestorePlacement(item, furnitureById, restoreRotationAndScale: true);
                    }
                    break;

                case 4 when layout.items != null:
                    await RestoreRoomLayoutAsync(layout.items, Array.Empty<string>(), furnitureById);
                    break;

                case 5 when layout.items != null && layout.removedInitialIds != null:
                case 6 when layout.items != null && layout.removedInitialIds != null:
                case 7 when layout.items != null && layout.removedInitialIds != null:
                case 8 when layout.items != null && layout.removedInitialIds != null:
                case 9 when layout.items != null && layout.removedInitialIds != null:
                case 10 when layout.items != null && layout.removedInitialIds != null:
                    await RestoreRoomLayoutAsync(layout.items, layout.removedInitialIds, furnitureById,
                        restoreReplacements: layout.version >= 9);
                    break;

                default:
                    throw new InvalidDataException("配置データの形式を読み込めませんでした。");
            }
        }
        catch (Exception ex)
        {
            layoutLoadFailed = true;
            Debug.LogWarning($"配置を読み込めませんでした: {ex.Message}");
        }
    }

    private static bool IsModelReplacement(FurniturePlacement item, Dictionary<string, EditableFurniture> furnitureById) =>
        IsImportedModel(item.modelId) && furnitureById.TryGetValue(item.id, out var original) && original.ModelId != item.modelId;

    private async Task RestoreRoomLayoutAsync(
        FurniturePlacement[] items,
        string[] removedInitialIds,
        Dictionary<string, EditableFurniture> furnitureById, bool restoreReplacements = false)
    {
        var savedIds = new HashSet<string>(StringComparer.Ordinal);
        var availablePlacements = new List<FurniturePlacement>(items.Length);
        var missingPlacements = new List<FurniturePlacement>();

        // シーンを変更する前に、IDと生成に必要なPrefabを確認する。
        foreach (FurniturePlacement item in items)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.id) ||
                !savedIds.Add(item.id))
            {
                throw new InvalidDataException("保存データに空または重複した家具IDがあります。");
            }

            FurniturePlacementValidator.Validate(item);
            if (!furnitureById.ContainsKey(item.id) || (restoreReplacements && IsModelReplacement(item, furnitureById)))
            {
                if (item.modelId != null && item.modelId.StartsWith(SceneCopyPrefix, StringComparison.Ordinal))
                {
                    FindSceneCopySource(item.modelId);
                }
                else if (item.modelId == null || !prefabCatalog.ContainsKey(item.modelId))
                {
                    string modelPath = importedModels.GetPath(item.modelId);
                    if (!File.Exists(modelPath))
                    {
                        missingPlacements.Add(item);
                        Debug.LogWarning($"家具「{item.displayName ?? item.id}」のGLBが見つかりません: {modelPath}");
                        continue;
                    }
                }
            }
            availablePlacements.Add(item);
        }

        foreach (string id in removedInitialIds)
        {
            if (string.IsNullOrWhiteSpace(id) || savedIds.Contains(id))
            {
                throw new InvalidDataException("保存データの削除一覧と配置一覧が一致しません。");
            }
        }

        // 追加モデルをすべて読み込んでから既存の配置へ反映する。
        var stagedFurniture = new List<EditableFurniture>();
        var replacedFurniture = new List<EditableFurniture>();
        bool committed = false;
        try
        {
            foreach (FurniturePlacement item in availablePlacements)
            {
                if (furnitureById.TryGetValue(item.id, out var original) &&
                    (!restoreReplacements || !IsModelReplacement(item, furnitureById)))
                {
                    continue;
                }

                EditableFurniture furniture = await CreateFurnitureFromModelAsync(item.id, item.modelId);

                stagedFurniture.Add(furniture);
                if (original != null)
                {
                    furniture.transform.SetParent(original.transform.parent, false);
                    replacedFurniture.Add(original);
                }
                furnitureById[item.id] = furniture;
            }

            if (this == null)
            {
                throw new OperationCanceledException("シーンが終了しました。");
            }

            foreach (FurniturePlacement item in availablePlacements)
            {
                RestorePlacement(item, furnitureById, restoreRotationAndScale: true);
            }

            foreach (FurniturePlacement item in missingPlacements)
            {
                if (furnitureById.TryGetValue(item.id, out var original)) replacedFurniture.Add(original);
            }
            foreach (EditableFurniture original in replacedFurniture)
            {
                activeFurniture.Remove(original);
                original.gameObject.SetActive(false);
            }

            foreach (EditableFurniture furniture in stagedFurniture)
            {
                furniture.gameObject.SetActive(true);
                activeFurniture.Add(furniture);
            }

            foreach (string id in removedInitialIds)
            {
                if (furnitureById.TryGetValue(id, out var furniture))
                {
                    removedInitialFurnitureIds.Add(id);
                    activeFurniture.Remove(furniture);
                    furniture.gameObject.SetActive(false);
                }
            }

            committed = true;
            missingModelPlacements.AddRange(missingPlacements);
        }
        finally
        {
            if (!committed)
            {
                foreach (EditableFurniture furniture in stagedFurniture)
                {
                    if (furniture != null)
                    {
                        Destroy(furniture.gameObject);
                    }
                }
            }
        }
    }

    private bool TryGetFurnitureById(out Dictionary<string, EditableFurniture> furnitureById)
    {
        furnitureById = new Dictionary<string, EditableFurniture>(StringComparer.Ordinal);

        if (initialFurniture.Count == 0)
        {
            Debug.LogWarning("Inspectorの Furniture To Save に家具を登録してください。");
            return false;
        }

        foreach (EditableFurniture furniture in initialFurniture)
        {
            if (furniture == null || string.IsNullOrWhiteSpace(furniture.FurnitureId))
            {
                Debug.LogWarning("保存対象の家具または家具IDが未設定です。");
                return false;
            }

            if (furnitureById.ContainsKey(furniture.FurnitureId))
            {
                Debug.LogWarning($"家具IDが重複しています: {furniture.FurnitureId}");
                return false;
            }

            furnitureById.Add(furniture.FurnitureId, furniture);
        }

        return true;
    }

    private static void RestorePlacement(
        FurniturePlacement placement,
        Dictionary<string, EditableFurniture> furnitureById,
        bool restoreRotationAndScale)
    {
        if (placement == null || string.IsNullOrWhiteSpace(placement.id) ||
            !furnitureById.TryGetValue(placement.id, out var furniture))
        {
            return;
        }

        Transform target = furniture.transform;
        furniture.DisplayAdjustment = placement.displayAdjustment;
        furniture.Function = placement.function;
        if (!string.IsNullOrWhiteSpace(placement.displayName))
        {
            furniture.name = placement.displayName;
        }
        target.position = placement.position;

        if (restoreRotationAndScale)
        {
            target.localRotation = placement.localRotation;
            target.localScale = placement.localScale;
        }

        Debug.Log($"配置を復元しました: {placement.id}");
    }

}
