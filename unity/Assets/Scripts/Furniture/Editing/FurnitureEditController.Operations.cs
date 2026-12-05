using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

public sealed partial class FurnitureEditController
{
    private void MoveFurnitureToSpawnPoint(EditableFurniture furniture)
    {
        if (!isEditMode || isLoadingLayout || isImportingFurniture || furniture == null ||
            furniture != selectedFurniture || !furniture.gameObject.activeInHierarchy || furnitureSpawnPoint == null)
            return;

        furnitureDrag.Cancel();
        FurniturePose before = new FurniturePose(furniture.transform);
        furniture.transform.position = furnitureSpawnPoint.position;
        RecordTransformEdit(furniture, before);
    }

    private bool ApplyFurnitureProperties(EditableFurniture furniture, string name, Vector3 position, Vector3 angles, Vector3 scale)
    {
        if (!isEditMode || isLoadingLayout || isImportingFurniture || furniture == null || furniture != selectedFurniture)
            return false;
        furnitureDrag.Cancel();
        string previousName = furniture.name;
        FurniturePose before = new FurniturePose(furniture.transform);
        furniture.name = name;
        furniture.transform.position = position;
        if (!angles.Equals(furniture.transform.localEulerAngles))
            furniture.transform.localRotation = Quaternion.Euler(angles.x % 360f, angles.y % 360f, angles.z % 360f);
        furniture.transform.localScale = scale;
        RecordTransformEdit(furniture, before, previousName);
        return true;
    }

    private void RecordDragEdit(EditableFurniture furniture, Vector3 originalPosition)
    {
        RecordTransformEdit(furniture, new FurniturePose(furniture.transform, originalPosition));
    }

    private void RecordTransformEdit(EditableFurniture furniture, FurniturePose before, string previousName = null)
    {
        FurniturePose after = new FurniturePose(furniture.transform);
        string updatedName = previousName == null ? null : furniture.name;
        if (before.Matches(after) && previousName == updatedName) return;
        editHistory.Record(() => ApplyFurniturePose(furniture, before, previousName),
            () => ApplyFurniturePose(furniture, after, updatedName));
    }

    private void ApplyFurniturePose(EditableFurniture furniture, FurniturePose pose, string name)
    {
        pose.Apply(furniture);
        if (furniture != null && name != null) furniture.name = name;
        selectedFurniture = furniture != null && furniture.gameObject.activeInHierarchy ? furniture : null;
    }

    private void SetFurniturePresent(EditableFurniture furniture, bool present)
    {
        if (furniture == null) return;
        if (present)
        {
            if (!activeFurniture.Contains(furniture)) activeFurniture.Add(furniture);
            removedInitialFurnitureIds.Remove(furniture.FurnitureId);
        }
        else
        {
            activeFurniture.Remove(furniture);
            if (IsInitialFurnitureId(furniture.FurnitureId))
                removedInitialFurnitureIds.Add(furniture.FurnitureId);
        }
        furniture.gameObject.SetActive(present);
        selectedFurniture = present ? furniture : null;
        NotifyFurnitureLayoutChanged();
    }

    private bool IsInitialFurnitureId(string id) =>
        initialFurniture.Exists(item => item != null && item.FurnitureId == id);

    private async void ReplaceFurnitureModel(EditableFurniture original)
    {
        if (!isEditMode || isLoadingLayout || isImportingFurniture || original == null ||
            original != selectedFurniture || !activeFurniture.Contains(original)) return;

        furnitureDrag.Cancel();
        isImportingFurniture = true;
        EditableFurniture replacement = null;
        try
        {
            string sourcePath = WindowsGlbFileDialog.SelectFile();
            if (string.IsNullOrEmpty(sourcePath)) return;
            string modelId = importedModels.Cache(sourcePath);
            if (modelId == original.ModelId) return;

            replacement = await CreateFurnitureFromModelAsync(original.FurnitureId, modelId);
            if (this == null || original == null || !isActiveAndEnabled || !isEditMode)
                return;

            replacement.transform.SetParent(original.transform.parent, false);
            new FurniturePose(original.transform).Apply(replacement);
            replacement.name = original.name;
            replacement.DisplayAdjustment = original.DisplayAdjustment;
            replacement.Function = original.Function;
            EditableFurniture installed = replacement;
            SwapFurniture(original, installed);
            replacement = null;
            editHistory.Record(() => SwapFurniture(installed, original), () => SwapFurniture(original, installed));
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"家具のモデルを交換できませんでした: {ex.Message}");
        }
        finally
        {
            if (replacement != null) Destroy(replacement.gameObject);
            isImportingFurniture = false;
        }
    }

    private void SwapFurniture(EditableFurniture current, EditableFurniture replacement)
    {
        int index = activeFurniture.IndexOf(current);
        selectionHighlight.Clear();
        current.gameObject.SetActive(false);
        activeFurniture[index] = replacement;
        replacement.gameObject.SetActive(true);
        selectedFurniture = replacement;
        NotifyFurnitureLayoutChanged();
    }

    private async void DuplicateFurniture()
    {
        EditableFurniture source = selectedFurniture;
        if (source == null || !activeFurniture.Contains(source)) return;
        if (transformPanel != null && !transformPanel.TryApplyPending()) return;

        FurniturePose pose = new FurniturePose(source.transform, source.transform.position + Vector3.right * 0.3f);
        string modelId = source.ModelId;
        if (initialFurniture.Contains(source))
            modelId = SceneCopyPrefix + source.FurnitureId;
        string displayName = source.name;
        FurnitureFunction function = source.Function;
        StatusDisplayAdjustment adjustment = source.DisplayAdjustment;
        string id = $"furniture-{Guid.NewGuid():N}";

        isImportingFurniture = true;
        EditableFurniture copy = null;
        try
        {
            selectionHighlight.Clear();
            copy = await CreateFurnitureFromModelAsync(id, modelId);
            if (this == null || !isActiveAndEnabled || !isEditMode)
            {
                Destroy(copy.gameObject);
                return;
            }

            pose.Apply(copy);
            copy.name = displayName;
            copy.DisplayAdjustment = adjustment;
            copy.Function = function;
            SetFurniturePresent(copy, true);
            EditableFurniture added = copy;
            editHistory.Record(() => SetFurniturePresent(added, false), () => SetFurniturePresent(added, true));
        }
        catch (Exception ex)
        {
            if (copy != null)
            {
                activeFurniture.Remove(copy);
                selectedFurniture = source;
                Destroy(copy.gameObject);
            }
            Debug.LogWarning($"家具を複製できませんでした: {ex.Message}");
        }
        finally
        {
            isImportingFurniture = false;
        }
    }

    private EditableFurniture FindSceneCopySource(string modelId)
    {
        string sourceId = modelId.Substring(SceneCopyPrefix.Length);
        EditableFurniture source = initialFurniture.Find(
            item => item != null && string.Equals(item.FurnitureId, sourceId, StringComparison.Ordinal));
        if (source == null) throw new InvalidDataException($"複製元の家具が見つかりません: {sourceId}");
        return source;
    }

    private async Task<EditableFurniture> CreateFurnitureFromModelAsync(string id, string modelId)
    {
        EditableFurniture furniture;
        if (modelId != null && modelId.StartsWith(SceneCopyPrefix, StringComparison.Ordinal))
        {
            EditableFurniture source = FindSceneCopySource(modelId);
            furniture = Instantiate(source, source.transform.parent, false);
        }
        else if (modelId != null && prefabCatalog.TryGetValue(modelId, out var prefab))
        {
            furniture = Instantiate(prefab);
        }
        else
        {
            return await LoadImportedFurnitureAsync(importedModels.GetPath(modelId), id, modelId);
        }

        furniture.gameObject.SetActive(false);
        furniture.InitializeIdentity(id, modelId);
        LegacyFurnitureDefaults.Configure(furniture);
        if (!furniture.TryGetComponent<FurnitureStatusDisplay>(out _)) furniture.gameObject.AddComponent<FurnitureStatusDisplay>();
        return furniture;
    }

    private void AddDefaultFurniture() => TryAddPrefabFurniture(defaultFurnitureModelId);

    public bool TryAddPrefabFurniture(string modelId)
    {
        if (!isEditMode || isLoadingLayout || isImportingFurniture || furnitureSpawnPoint == null ||
            string.IsNullOrWhiteSpace(modelId) || !prefabCatalog.TryGetValue(modelId, out EditableFurniture prefab)) return false;
        furnitureDrag.Cancel();
        EditableFurniture furniture = Instantiate(prefab, furnitureSpawnPoint.position, furnitureSpawnPoint.rotation);
        furniture.InitializeIdentity($"furniture-{Guid.NewGuid():N}", modelId);
        LegacyFurnitureDefaults.Configure(furniture);
        if (!furniture.TryGetComponent<FurnitureStatusDisplay>(out _)) furniture.gameObject.AddComponent<FurnitureStatusDisplay>();
        SetFurniturePresent(furniture, true);
        editHistory.Record(() => SetFurniturePresent(furniture, false), () => SetFurniturePresent(furniture, true));
        return true;
    }

    public async void ImportFurniture()
    {
        if (!isEditMode || isLoadingLayout || isImportingFurniture)
        {
            return;
        }

        if (furnitureSpawnPoint == null)
        {
            Debug.LogWarning("Furniture Spawn Point を設定してください。");
            return;
        }

        furnitureDrag.Cancel();
        isImportingFurniture = true;
        EditableFurniture furniture = null;

        try
        {
            string sourcePath = WindowsGlbFileDialog.SelectFile();
            if (string.IsNullOrEmpty(sourcePath))
            {
                Debug.Log("家具の取り込みをキャンセルしました。");
                return;
            }

            string modelId = importedModels.Cache(sourcePath);
            furniture = await LoadImportedFurnitureAsync(
                importedModels.GetPath(modelId), $"furniture-{Guid.NewGuid():N}", modelId);

            if (this == null || !isEditMode || furnitureSpawnPoint == null)
            {
                Destroy(furniture.gameObject);
                return;
            }

            furniture.transform.SetPositionAndRotation(
                furnitureSpawnPoint.position, furnitureSpawnPoint.rotation);
            furniture.name = Path.GetFileNameWithoutExtension(sourcePath);
            furniture.gameObject.SetActive(true);
            activeFurniture.Add(furniture);
            selectedFurniture = furniture;
            EditableFurniture added = furniture;
            editHistory.Record(() => SetFurniturePresent(added, false), () => SetFurniturePresent(added, true));
            NotifyFurnitureLayoutChanged();
            Debug.Log($"家具を追加しました: {furniture.name}。配置をSaveで保存できます。");
        }
        catch (Exception ex)
        {
            if (furniture != null)
            {
                Destroy(furniture.gameObject);
            }

            Debug.LogError($"家具の読み込みに失敗しました: {ex.Message}");
        }
        finally
        {
            isImportingFurniture = false;
        }
    }

    private void RemoveSelectedFurniture()
    {
        furnitureDrag.Cancel();
        EditableFurniture furniture = selectedFurniture;

        if (furniture == null || !activeFurniture.Remove(furniture))
        {
            return;
        }

        selectedFurniture = null;
        if (IsInitialFurnitureId(furniture.FurnitureId))
        {
            removedInitialFurnitureIds.Add(furniture.FurnitureId);
        }

        furniture.gameObject.SetActive(false);
        editHistory.Record(() => SetFurniturePresent(furniture, true), () => SetFurniturePresent(furniture, false));
        NotifyFurnitureLayoutChanged();

        Debug.Log($"家具を削除しました: {furniture.FurnitureId}");
    }

    private string RestoreInitialFurniture()
    {
        if (restorableFurniture == null) return "Default furniture unavailable.";
        if (!removedInitialFurnitureIds.Contains(restorableFurniture.FurnitureId)) return "Furniture is already in this room.";
        if (!isEditMode || isLoadingLayout || isImportingFurniture || !transformPanel.TryApplyPending())
            return "Could not restore the furniture.";

        furnitureDrag.Cancel();
        FurniturePose previousPose = new FurniturePose(restorableFurniture.transform);
        string previousName = restorableFurniture.name;

        Restore();
        editHistory.Record(() =>
        {
            SetFurniturePresent(restorableFurniture, false);
            previousPose.Apply(restorableFurniture);
            restorableFurniture.name = previousName;
        }, Restore);
        return "Furniture restored. Press Save.";

        void Restore()
        {
            restorableFurniturePose.Apply(restorableFurniture);
            restorableFurniture.name = restorableFurnitureName;
            SetFurniturePresent(restorableFurniture, true);
        }
    }

    private void ApplyDisplayAdjustment(EditableFurniture furniture, StatusDisplayAdjustment adjustment)
    {
        if (!isEditMode || isLoadingLayout || isImportingFurniture || furniture == null ||
            furniture != selectedFurniture || furniture.Function != FurnitureFunction.StatusDisplay || !adjustment.IsValid) return;

        StatusDisplayAdjustment previous = furniture.DisplayAdjustment;
        if (previous.offset.Equals(adjustment.offset) && previous.angles.Equals(adjustment.angles) &&
            previous.sizeOffset == adjustment.sizeOffset) return;

        furniture.DisplayAdjustment = adjustment;
        editHistory.Record(() => furniture.DisplayAdjustment = previous, () => furniture.DisplayAdjustment = adjustment);
    }

    private void ToggleStatusDisplay(EditableFurniture furniture)
    {
        if (!isEditMode || furniture == null || furniture != selectedFurniture || !activeFurniture.Contains(furniture)) return;

        FurnitureFunction previous = furniture.Function;
        FurnitureFunction updated = previous == FurnitureFunction.StatusDisplay
            ? FurnitureFunction.None : FurnitureFunction.StatusDisplay;
        SetFurnitureFunction(furniture, updated);
        editHistory.Record(() => SetFurnitureFunction(furniture, previous), () => SetFurnitureFunction(furniture, updated));
    }

    private void SetFurnitureFunction(EditableFurniture furniture, FurnitureFunction function)
    {
        if (furniture == null) return;
        furniture.Function = function;
        NotifyFurnitureLayoutChanged();
    }

    private Task<EditableFurniture> LoadImportedFurnitureAsync(string path, string id, string modelId) =>
        ImportedFurnitureLoader.LoadAsync(path, id, modelId, () => this != null);

    private void InitializePrefabCatalog()
    {
        prefabCatalog.Clear();
        if (defaultFurniturePrefab != null) Add(defaultFurnitureModelId, defaultFurniturePrefab);
        foreach (FurniturePrefabEntry entry in furniturePrefabs ?? Array.Empty<FurniturePrefabEntry>())
        {
            if (entry == null || entry.prefab == null) throw new InvalidOperationException("家具Prefabが未設定です。");
            Add(entry.modelId, entry.prefab);
        }
        void Add(string id, EditableFurniture prefab)
        {
            if (string.IsNullOrWhiteSpace(id) || ImportedModelId.IsImported(id) || id.StartsWith(SceneCopyPrefix, StringComparison.Ordinal) || prefabCatalog.ContainsKey(id))
                throw new InvalidOperationException("家具カタログのIDが空、予約済み、または重複しています: " + id);
            prefabCatalog.Add(id, prefab);
        }
    }

}
