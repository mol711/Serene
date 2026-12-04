using System;
using System.Collections.Generic;
using UnityEngine;

internal static class SceneFurnitureRegistry
{
    public static void Register(Transform sceneFurnitureGroup, List<EditableFurniture> initialFurniture, string sceneModelPrefix)
    {
        if (sceneFurnitureGroup == null) return;

        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (EditableFurniture existing in initialFurniture)
            if (existing != null) usedIds.Add(existing.FurnitureId);
        foreach (Transform model in sceneFurnitureGroup)
            if (model.TryGetComponent(out EditableFurniture existing)) usedIds.Add(existing.FurnitureId);

        foreach (Transform model in sceneFurnitureGroup)
        {
            if (model.GetComponentInChildren<Collider>(true) == null)
            {
                if (!FurnitureGeometry.TryGetLocalBounds(model, out Bounds bounds)) continue;

                BoxCollider collider = model.gameObject.AddComponent<BoxCollider>();
                collider.center = bounds.center;
                collider.size = bounds.size;
            }

            if (!model.TryGetComponent(out EditableFurniture furniture))
            {
                furniture = model.gameObject.AddComponent<EditableFurniture>();
                string modelId = sceneModelPrefix + model.name.ToLowerInvariant();
                int suffix = 1;
                string id;
                do { id = modelId + "-" + (suffix++).ToString("D2"); } while (!usedIds.Add(id));
                furniture.InitializeIdentity(id, modelId);
            }
            if (!initialFurniture.Contains(furniture)) initialFurniture.Add(furniture);
            LegacyFurnitureDefaults.Configure(furniture);
            if (!model.TryGetComponent<FurnitureStatusDisplay>(out _))
                model.gameObject.AddComponent<FurnitureStatusDisplay>();
        }
    }

}
