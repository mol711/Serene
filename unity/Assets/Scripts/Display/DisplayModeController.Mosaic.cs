using UnityEngine;

// Draw after camera rendering. This leaves the character's materials, the room still
// exported by Camera.Render and the Windows wallpaper untouched.
public sealed partial class DisplayModeController
{
    private static readonly Color[] Pastels =
    {
        new Color32(251, 218, 229, 255), new Color32(224, 216, 251, 255),
        new Color32(201, 231, 249, 255), new Color32(205, 241, 228, 255),
        new Color32(255, 241, 212, 255)
    };

    private static readonly HumanBodyBones[] Anchors =
    {
        HumanBodyBones.Head, HumanBodyBones.Hips, HumanBodyBones.Chest,
        HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
        HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm,
        HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
        HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
        HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot
    };

    private CharacterActionController subject;
    private FurnitureEditController roomView;
    private Animator skeleton;

    private void OnGUI()
    {
        if (mosaic.Amount <= 0 || Event.current.type != EventType.Repaint) return;
        Camera view;
        if (mascotRoot != null)
        {
            MascotStage stage = mascotRoot.GetComponent<MascotStage>();
            if (!stage.IsFramed) return;
            view = stage.Camera;
        }
        else
        {
            if (roomView == null) roomView = FindFirstObjectByType<FurnitureEditController>();
            view = roomView != null ? roomView.RoomViewCamera : Camera.main;
        }
        if (view == null || !view.isActiveAndEnabled || view.cullingMask == 0) return;
        if (subject == null)
        {
            subject = FindFirstObjectByType<CharacterActionController>();
            if (subject == null) return;
            skeleton = subject.GetComponentInChildren<Animator>();
        }

        // Project the current pose, including hands and bent knees. Skinned mesh
        // bounds often include the entire animation range, even in a close-up.
        Transform root = subject.transform;
        bool human = skeleton != null && skeleton.isHuman;
        Vector3 center = view.WorldToScreenPoint(root.position + Vector3.up * 0.85f);
        if (human)
        {
            Transform hips = skeleton.GetBoneTransform(HumanBodyBones.Hips);
            if (hips != null) center = view.WorldToScreenPoint(hips.position);
        }
        if (center.z <= view.nearClipPlane) return;
        float height = human ? Mathf.Clamp(skeleton.humanScale * 1.7f, 0.5f, 3f) : 1.7f;
        Vector3 above = view.ScreenToWorldPoint(center) + view.transform.up * height;
        float pixels = Mathf.Abs(view.WorldToScreenPoint(above).y - center.y);
        if (pixels < 2f) return;
        Rect bounds = new Rect(center.x, center.y, 0, 0);
        if (human)
        {
            foreach (HumanBodyBones bone in Anchors)
            {
                Transform joint = skeleton.GetBoneTransform(bone);
                if (joint == null) continue;
                Vector3 point = view.WorldToScreenPoint(joint.position);
                if (point.z <= view.nearClipPlane) continue;
                bounds.xMin = Mathf.Min(bounds.xMin, point.x);
                bounds.xMax = Mathf.Max(bounds.xMax, point.x);
                bounds.yMin = Mathf.Min(bounds.yMin, point.y);
                bounds.yMax = Mathf.Max(bounds.yMax, point.y);
            }
        }
        else
        {
            bounds.yMin -= pixels * 0.5f;
            bounds.yMax += pixels * 0.5f;
        }
        float margin = pixels * (human ? 0.17f : 0.32f);
        bounds = Rect.MinMaxRect(bounds.xMin - margin, bounds.yMin - pixels * 0.11f,
            bounds.xMax + margin, bounds.yMax + pixels * 0.23f);
        DrawTiles(bounds, view.pixelRect, (float)mosaic.Amount);
    }

    private static void DrawTiles(Rect body, Rect viewport, float amount)
    {
        if (!body.Overlaps(viewport)) return;
        int size = Mathf.Max(6, Mathf.CeilToInt(Mathf.Max(body.height / 25f, body.width / 18f)));
        int rows = Mathf.CeilToInt((body.height + 1) / size);
        int cols = Mathf.CeilToInt((body.width + 1) / size);
        Color saved = GUI.color;
        try
        {
            for (int y = -1; y <= rows; ++y)
            for (int x = -1; x <= cols; ++x)
            {
                // Stable pattern, slightly earlier at the feet. The outer tiles
                // soften the outline without leaving holes at full coverage.
                int seed = (1009 + x * 73 + y * 151 + x * y * 17) % 101;
                float delay = 0.45f * seed / 100f + 0.2f * Mathf.Max(0, y) / rows;
                float t = Mathf.SmoothStep(0f, 1f, (amount - delay) / 0.35f);
                if (x < 0 || y < 0 || x == cols || y == rows) t *= 0.8f * seed / 100f;
                if (t <= 0) continue;
                float inset = size * (1f - t) * 0.38f;
                float left = Mathf.Floor(body.xMin) + x * size;
                float bottom = Mathf.Floor(body.yMin) + y * size;
                float x0 = Mathf.Max(left + inset, viewport.xMin);
                float y0 = Mathf.Max(bottom + inset, viewport.yMin);
                float x1 = Mathf.Min(left + size - inset, viewport.xMax);
                float y1 = Mathf.Min(bottom + size - inset, viewport.yMax);
                if (x1 <= x0 || y1 <= y0) continue;
                Color tint = Pastels[seed % Pastels.Length];
                tint.a = t;
                GUI.color = tint;
                GUI.DrawTexture(new Rect(x0, Screen.height - y1, x1 - x0, y1 - y0), Texture2D.whiteTexture);
            }
        }
        finally { GUI.color = saved; }
    }
}
