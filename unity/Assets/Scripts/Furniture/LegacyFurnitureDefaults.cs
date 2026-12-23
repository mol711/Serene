using UnityEngine;

// Compatibility for saved sample IDs. New furniture uses explicit components, not model names.
internal static class LegacyFurnitureDefaults
{
    public static void Configure(EditableFurniture furniture)
    {
        if (furniture.ModelId == "kenney-chaircushion" && !furniture.TryGetComponent<FurnitureSeat>(out _) &&
            furniture.TryGetComponent(out BoxCollider box))
            furniture.gameObject.AddComponent<FurnitureSeat>().ConfigureFromBounds(box);

        if (furniture.ModelId == "kenney-computerscreen" && !furniture.TryGetComponent<FurnitureDisplayAnchor>(out _))
        {
            var mesh = furniture.GetComponentInChildren<MeshFilter>(true);
            if (mesh != null && mesh.sharedMesh != null)
                furniture.gameObject.AddComponent<FurnitureDisplayAnchor>().ConfigureLegacyMonitor(mesh);
        }
    }
}
