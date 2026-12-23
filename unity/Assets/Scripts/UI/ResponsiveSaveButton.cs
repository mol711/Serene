using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal static class ResponsiveSaveButton
{
    // Gives the scene's default Unity button the same plain white look as the panels (RuntimeUiTheme). Call once.
    public static void ApplyPanelStyle(GameObject button)
    {
        if (button == null) return;
        if (button.TryGetComponent(out Image image))
        {
            image.sprite = null;
            image.type = Image.Type.Simple;
            image.color = RuntimeUiTheme.ButtonBackground;
            RuntimeUiTheme.AddBorder(image);
        }

        TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
        if (label != null)
        {
            label.color = RuntimeUiTheme.Text;
            label.alignment = TextAlignmentOptions.Center;
            label.fontStyle = FontStyles.Normal;
        }
    }

    public static void Apply(GameObject button)
    {
        if (button == null) return;
        RectTransform rect = button.GetComponent<RectTransform>();
        RectTransform parent = rect != null ? rect.parent as RectTransform : null;
        Canvas canvas = button.GetComponentInParent<Canvas>(true);
        if (parent == null || canvas == null) return;
        canvas = canvas.rootCanvas;
        if (canvas.renderMode == RenderMode.WorldSpace) return;

        // Work in visible screen pixels first, then convert into the parent's UI units.
        Rect viewport = canvas.pixelRect;
        Rect safe = Screen.safeArea;
        Rect visible = Rect.MinMaxRect(
            Mathf.Max(viewport.xMin, safe.xMin), Mathf.Max(viewport.yMin, safe.yMin),
            Mathf.Min(viewport.xMax, safe.xMax), Mathf.Min(viewport.yMax, safe.yMax));
        if (visible.width <= 0f || visible.height <= 0f) return;

        Camera camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, visible.min, camera, out Vector2 min) ||
            !RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, visible.max, camera, out Vector2 max))
        {
            return;
        }

        float scale = Mathf.Clamp(Mathf.Min(visible.width / 1280f, visible.height / 720f), 0.75f, 2f);
        float margin = Mathf.Min(20f * scale, Mathf.Min(visible.width, visible.height) * 0.04f);
        float width = Mathf.Min(160f * scale, visible.width - 2f * margin);
        float height = Mathf.Min(48f * scale, visible.height - 2f * margin);
        Vector2 unitsPerPixel = new Vector2((max.x - min.x) / visible.width, (max.y - min.y) / visible.height);

        // Bottom-right anchors keep the position relative to the current canvas size.
        rect.anchorMin = rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(1f, 0f);
        rect.localScale = Vector3.one;
        rect.localRotation = Quaternion.identity;
        rect.sizeDelta = Vector2.Scale(new Vector2(width, height), unitsPerPixel);
        rect.anchoredPosition3D = new Vector3(
            max.x - parent.rect.xMax - margin * unitsPerPixel.x,
            min.y - parent.rect.yMin + margin * unitsPerPixel.y, 0f);

        TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
        if (label != null)
        {
            label.enableAutoSizing = true;
            label.fontSizeMax = Mathf.Max(1f, rect.sizeDelta.y * 0.4f);
            label.fontSizeMin = Mathf.Min(10f, label.fontSizeMax);
        }
    }
}
