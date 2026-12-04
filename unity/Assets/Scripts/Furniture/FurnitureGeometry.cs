using UnityEngine;

internal static class FurnitureGeometry
{
    public static bool TryGetLocalBounds(Transform root, out Bounds bounds)
    {
        bounds = default;
        bool hasBounds = false;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            Bounds local = renderer.localBounds;
            Matrix4x4 toRoot = root.worldToLocalMatrix * renderer.localToWorldMatrix;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 point = toRoot.MultiplyPoint3x4(new Vector3(
                    (corner & 1) == 0 ? local.min.x : local.max.x,
                    (corner & 2) == 0 ? local.min.y : local.max.y,
                    (corner & 4) == 0 ? local.min.z : local.max.z));
                if (hasBounds) bounds.Encapsulate(point);
                else { bounds = new Bounds(point, Vector3.zero); hasBounds = true; }
            }
        }
        return hasBounds && float.IsFinite(bounds.size.x) && float.IsFinite(bounds.size.y) &&
            float.IsFinite(bounds.size.z) && bounds.size.x > 0f;
    }
}
