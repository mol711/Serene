using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UniGLTF;

internal static class ImportedFurnitureLoader
{
    public static async Task<EditableFurniture> LoadAsync(
        string path, string furnitureId, string modelId, Func<bool> isOwnerAlive)
    {
        GameObject furnitureRoot = null;
        RuntimeGltfInstance instance = null;
        try
        {
            instance = await GltfUtility.LoadAsync(path, new RuntimeOnlyAwaitCaller());
            if (!isOwnerAlive())
            {
                throw new OperationCanceledException("シーンが終了しました。");
            }

            furnitureRoot = new GameObject("ImportedFurniture");
            Transform model = instance.Root.transform;
            model.SetParent(furnitureRoot.transform, false);
            instance.ShowMeshes();

            Renderer[] renderers = instance.Root.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0)
            {
                throw new InvalidOperationException("家具に表示可能なメッシュがありません。");
            }

            Bounds bounds = renderers[0].bounds;
            foreach (Renderer renderer in renderers)
            {
                bounds.Encapsulate(renderer.bounds);
            }

            if (!float.IsFinite(bounds.center.x) || !float.IsFinite(bounds.center.y) || !float.IsFinite(bounds.center.z) ||
                !float.IsFinite(bounds.size.x) || !float.IsFinite(bounds.size.y) || !float.IsFinite(bounds.size.z) ||
                bounds.size.x <= 0f || bounds.size.y <= 0f || bounds.size.z <= 0f)
            {
                throw new InvalidDataException("家具の形状の範囲が不正です。");
            }

            Vector3 bottomCenter = new Vector3(
                bounds.center.x, bounds.min.y, bounds.center.z);
            model.position -= bottomCenter;

            BoxCollider collider = furnitureRoot.AddComponent<BoxCollider>();
            collider.center = new Vector3(0f, bounds.size.y / 2f, 0f);
            collider.size = bounds.size;

            EditableFurniture furniture = furnitureRoot.AddComponent<EditableFurniture>();
            furniture.InitializeIdentity(furnitureId, modelId);
            furnitureRoot.AddComponent<FurnitureStatusDisplay>();
            furnitureRoot.SetActive(false);
            return furniture;
        }
        catch
        {
            if (furnitureRoot != null)
            {
                UnityEngine.Object.Destroy(furnitureRoot);
            }
            else if (instance != null)
            {
                UnityEngine.Object.Destroy(instance.Root);
            }

            throw;
        }
    }

}
