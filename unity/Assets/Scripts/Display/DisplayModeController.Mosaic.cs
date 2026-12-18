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
        if (subject == null || !subject.gameObject.activeInHierarchy)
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
            float bottom = Mathf.Floor(body.yMin) - size;
            for (int y = -1; y <= rows; ++y)
            {
                // Adjacent tiles share edges so the fully covered frame stays opaque.
                float top = Mathf.Floor(body.yMin) + (y + 1) * size;
                if (y >= 0 && y + 1 < rows)
                    top += Mathf.Round(size * (Noise(0, y, 1) - 0.5f) * 0.52f);
                float left = Mathf.Floor(body.xMin) - size;
                for (int x = -1; x <= cols; ++x)
                {
                    float right = Mathf.Floor(body.xMin) + (x + 1) * size;
                    if (x >= 0 && x + 1 < cols)
                        right += Mathf.Round(size * (Noise(x, y, 2) - 0.5f) * 0.68f);

                    bool edge = x < 0 || y < 0 || x == cols || y == rows;
                    float delay = 0.45f * Noise(x, y, 3) + 0.2f * Mathf.Max(0, y) / rows;
                    float t = Mathf.SmoothStep(0f, 1f, (amount - delay) / 0.35f);
                    if (edge) t *= 0.8f * Noise(x, y, 4);
                    if (t > 0f)
                    {
                        Color tint = Pastels[(int)(Noise(x, y, 5) * Pastels.Length)];
                        float gap = (1f - t) * 0.38f;
                        float dx = (right - left) * gap;
                        float dy = (top - bottom) * gap;
                        float shift = (Noise(x, y, 6) - 0.5f) * size * (1f - t);
                        DrawBlock(viewport, tint, t, left + dx + shift, bottom + dy,
                            right - dx + shift, top - dy);

                        // A few short, soft streaks only while the tiles are moving.
                        if (!edge && t < 1f && Noise(x, y, 7) < 0.09f)
                        {
                            float mid = (left + right) * 0.5f + shift;
                            float span = size * (0.85f + Noise(x, y, 8) * 0.65f);
                            float line = bottom + (top - bottom) * Noise(x, y, 9);
                            DrawBlock(viewport, tint, 1.8f * t * (1f - t), mid - span, line,
                                mid + span, line + Mathf.Max(1f, size * 0.13f));
                        }
                    }
                    left = right;
                }
                bottom = top;
            }
        }
        finally { GUI.color = saved; }
    }

    // Stable per cell and channel, independent of Unity's global random state.
    private static float Noise(int x, int y, int channel)
    {
        unchecked
        {
            uint h = (uint)x * 0x9e3779b9u ^ (uint)y * 0x85ebca6bu ^ (uint)channel * 0xc2b2ae35u;
            h ^= h >> 16;
            h *= 0x7feb352du;
            h ^= h >> 15;
            h *= 0x846ca68bu;
            h ^= h >> 16;
            return (h & 0xffffu) / 65536f;
        }
    }

    private static void DrawBlock(Rect viewport, Color tint, float alpha,
        float left, float bottom, float right, float top)
    {
        float x0 = Mathf.Max(left, viewport.xMin);
        float y0 = Mathf.Max(bottom, viewport.yMin);
        float x1 = Mathf.Min(right, viewport.xMax);
        float y1 = Mathf.Min(top, viewport.yMax);
        if (x1 <= x0 || y1 <= y0) return;
        tint.a = alpha;
        GUI.color = tint;
        GUI.DrawTexture(new Rect(x0, Screen.height - y1, x1 - x0, y1 - y0), Texture2D.whiteTexture);
    }
}
