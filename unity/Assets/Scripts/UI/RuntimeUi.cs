using UnityEngine;
using TMPro;

internal static class RuntimeUi
{
    internal static RectTransform Box(Transform parent, string name, float x, float y, float width, float height)
    {
        RectTransform rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(width, height);
        return rect;
    }

    internal static TMP_Text Label(Transform parent, string text, float x, float y, float width, float height, int size)
    {
        TMP_Text label = Box(parent, "Label", x, y, width, height).gameObject.AddComponent<TextMeshProUGUI>();
        label.text = text;
        label.fontSize = size;
        label.color = RuntimeUiTheme.Text;
        label.raycastTarget = false;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        return label;
    }

}
