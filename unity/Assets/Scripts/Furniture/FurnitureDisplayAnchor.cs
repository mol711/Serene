using UnityEngine;

[DisallowMultipleComponent]
public sealed class FurnitureDisplayAnchor : MonoBehaviour
{
    [SerializeField] private Transform anchorSpace;
    [SerializeField] private Vector3 localPosition = Vector3.up;
    [SerializeField] private Vector3 localEulerAngles;
    [SerializeField, Min(0.001f)] private float width = 1f;

    public bool TryGetPlacement(out Transform parent, out Vector3 position, out Quaternion rotation, out float scale)
    {
        parent = anchorSpace != null ? anchorSpace : transform;
        position = localPosition;
        rotation = Quaternion.Euler(localEulerAngles);
        scale = width / 600f;
        return IsFinite(localPosition) && IsFinite(localEulerAngles) && float.IsFinite(width) && width > 0f;
    }

    internal void ConfigureLegacyMonitor(MeshFilter mesh)
    {
        anchorSpace = mesh.transform;
        Bounds bounds = mesh.sharedMesh.bounds;
        float sign = Mathf.Abs(bounds.min.z) <= Mathf.Abs(bounds.max.z) ? -1f : 1f;
        float front = sign < 0f ? bounds.min.z : bounds.max.z;
        float back = sign < 0f ? bounds.max.z : bounds.min.z;
        Vector3 outward = new Vector3(0f, Mathf.Sin(8f * Mathf.Deg2Rad), sign * Mathf.Cos(8f * Mathf.Deg2Rad));
        localPosition = new Vector3(bounds.center.x, bounds.min.y + bounds.size.y * 0.582f, Mathf.Lerp(front, back, 0.501f))
            + outward * (bounds.size.z * 0.01f);
        localEulerAngles = Quaternion.LookRotation(-outward, Vector3.up).eulerAngles;
        width = Mathf.Min(bounds.size.x * 0.90f, bounds.size.y * 0.72f * 600f / 350f);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
}
