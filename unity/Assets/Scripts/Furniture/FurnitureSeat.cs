using UnityEngine;

// Model-independent seat anchors. Values are in the furniture root's local coordinates.
[DisallowMultipleComponent]
public sealed class FurnitureSeat : MonoBehaviour
{
    [SerializeField] private Vector3 localHipsPosition = new Vector3(0f, 0.5f, 0f);
    [SerializeField] private Vector3 localApproachPosition = new Vector3(0f, 0f, -0.4f);
    [SerializeField] private Vector3 localFacing = Vector3.back;
    [SerializeField] private float hipsHeightOffset = 0.09f;
    [SerializeField, Min(0f)] private float approachDistance = 0.26f;

    public bool TryGetPose(out Vector3 hips, out Vector3 approach, out Vector3 facing)
    {
        facing = transform.TransformDirection(localFacing);
        facing.y = 0f;
        hips = transform.TransformPoint(localHipsPosition) + Vector3.up * hipsHeightOffset;
        approach = transform.TransformPoint(localApproachPosition);
        if (!IsFinite(hips) || !IsFinite(approach) || !IsFinite(facing) ||
            !float.IsFinite(approachDistance) || approachDistance < 0f || facing.sqrMagnitude < 0.001f)
            return false;
        facing.Normalize();
        approach += facing * approachDistance;
        return true;
    }

    // Compatibility setup for the original sample chair; new prefabs can set anchors directly.
    internal void ConfigureFromBounds(BoxCollider box)
    {
        Bounds bounds = new Bounds(box.center, box.size);
        float sign = Mathf.Abs(bounds.min.z) <= Mathf.Abs(bounds.max.z) ? -1f : 1f;
        localFacing = Vector3.forward * sign;
        localHipsPosition = new Vector3(bounds.center.x, bounds.min.y + bounds.size.y * (2.4f / 4.6f),
            bounds.center.z - sign * bounds.size.z * 0.12f);
        localApproachPosition = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z + sign * bounds.extents.z);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
}
