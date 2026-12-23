using UnityEngine;

// Use a fixed camera-facing plane, then map its movement onto the horizontal axes.
// A horizontal ray/plane intersection becomes unbounded near the camera horizon.
internal sealed class FurnitureDragInteraction
{
    public const float DragThresholdSquared = 25f;
    private EditableFurniture target;
    private Plane plane;
    private Vector3 originalPosition;
    private Vector3 pressWorldPosition;
    private Vector3 cameraRight;
    private Vector3 cameraUp;
    private Vector3 horizontalRight;
    private Vector3 horizontalUp;
    private Vector2 pressPosition;
    private bool moved;
    private bool notifiedDragging;

    public bool IsActive => target != null;
    public bool HasMoved => IsActive && moved;
    public event System.Action<EditableFurniture, Vector3> Committed;
    public event System.Action<bool> DraggingChanged;

    public void Begin(Camera camera, EditableFurniture furniture, Vector2 pointer)
    {
        End();
        if (camera == null || furniture == null) return;
        originalPosition = furniture.transform.position;
        Vector3 cameraForward = camera.transform.forward;
        if (Vector3.Dot(originalPosition - camera.transform.position, cameraForward) <= camera.nearClipPlane) return;
        plane = new Plane(cameraForward, originalPosition);
        Ray ray = camera.ScreenPointToRay(pointer);
        if (!plane.Raycast(ray, out float distance)) return;
        pressWorldPosition = ray.GetPoint(distance);
        cameraRight = camera.transform.right;
        cameraUp = camera.transform.up;
        horizontalRight = GroundDirection(cameraRight, cameraForward);
        horizontalUp = GroundDirection(cameraUp, cameraForward);
        pressPosition = pointer;
        target = furniture;
    }

    public void Move(Camera camera, Vector2 pointer, float snapStep)
    {
        if (target == null || !target.gameObject.activeInHierarchy || camera == null)
        {
            End();
            return;
        }
        // Do not move on a click or while the pointer is outside the rendered view.
        if (!camera.pixelRect.Contains(pointer)) return;
        if (!moved && (pointer - pressPosition).sqrMagnitude < DragThresholdSquared) return;
        Ray ray = camera.ScreenPointToRay(pointer);
        if (!plane.Raycast(ray, out float distance)) return;
        Vector3 delta = ray.GetPoint(distance) - pressWorldPosition;
        Vector3 position = originalPosition +
            horizontalRight * Vector3.Dot(delta, cameraRight) +
            horizontalUp * Vector3.Dot(delta, cameraUp);
        if (snapStep > 0f && float.IsFinite(snapStep))
        {
            // Round the absolute world coordinates so separate pieces share the same grid.
            position.x = Mathf.Round(position.x / snapStep) * snapStep;
            position.z = Mathf.Round(position.z / snapStep) * snapStep;
        }
        position.y = originalPosition.y;
        if (!float.IsFinite(position.x) || !float.IsFinite(position.z)) return;
        target.transform.position = position;
        moved = true;
        UpdateDraggingState();
    }

    private static Vector3 GroundDirection(Vector3 viewAxis, Vector3 cameraForward)
    {
        Vector3 ground = Vector3.ProjectOnPlane(viewAxis, Vector3.up);
        float projection = ground.magnitude;
        if (projection < 0.0001f)
        {
            ground = Vector3.ProjectOnPlane(cameraForward, Vector3.up);
        }
        // Compensate for the view angle, but cap amplification at four times.
        // This preserves a usable depth movement even with a nearly level camera.
        return ground.normalized / Mathf.Max(projection, 0.25f);
    }

    public void End()
    {
        EditableFurniture completed = target;
        bool changed = completed != null && moved && completed.transform.position != originalPosition;
        target = null;
        moved = false;
        try
        {
            if (changed) Committed?.Invoke(completed, originalPosition);
        }
        finally
        {
            UpdateDraggingState();
        }
    }

    public void Cancel()
    {
        if (target != null && moved) target.transform.position = originalPosition;
        moved = false;
        End();
    }

    private void UpdateDraggingState()
    {
        bool dragging = HasMoved;
        if (dragging == notifiedDragging) return;
        notifiedDragging = dragging;
        DraggingChanged?.Invoke(dragging);
    }
}
