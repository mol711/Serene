using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal enum StatusDisplayInput
{
    Unknown,
    EditorSample,
    External,
    CharacterScenario
}

internal enum StatusDisplayState
{
    Ready,
    Working,
    Done
}

internal sealed class FurnitureStatusDisplay : MonoBehaviour
{
    [SerializeField, HideInInspector] private TextMeshProUGUI label;
    [SerializeField, HideInInspector] private GameObject display;
    [SerializeField, HideInInspector] private Vector3 defaultPosition;
    [SerializeField, HideInInspector] private Quaternion defaultRotation;
    [SerializeField, HideInInspector] private float defaultScale;
    private StatusDisplayState state;

    public void ApplyAdjustment(StatusDisplayAdjustment adjustment)
    {
        if (display == null) return;
        Transform panel = display.transform;
        panel.localPosition = defaultPosition + defaultRotation * (adjustment.offset * (600f * defaultScale));
        panel.localRotation = defaultRotation * Quaternion.Euler(adjustment.angles);
        panel.localScale = Vector3.one * (defaultScale * (1f + adjustment.sizeOffset));
    }

    public void Show(bool enabled)
    {
        if (!enabled)
        {
            state = StatusDisplayState.Ready;
            if (display != null) display.SetActive(false);
            return;
        }

        if (label == null && !CreateDisplay()) return;
        display.SetActive(true);
        UpdateLabel();
    }

    public void NextSampleState()
    {
        StatusDisplayState next = state switch
        {
            StatusDisplayState.Ready => StatusDisplayState.Working,
            StatusDisplayState.Working => StatusDisplayState.Done,
            _ => StatusDisplayState.Ready
        };
        TrySetState(StatusDisplayInput.EditorSample, next);
    }

    internal bool TrySetState(StatusDisplayInput input, StatusDisplayState requestedState)
    {
        if (!AllowsStateUpdate(input, requestedState) || label == null || !label.isActiveAndEnabled)
            return false;

        state = requestedState;
        UpdateLabel();
        return true;
    }

    internal static bool AllowsStateUpdate(StatusDisplayInput input, StatusDisplayState state) =>
        (input is StatusDisplayInput.EditorSample or StatusDisplayInput.CharacterScenario) &&
        (state is StatusDisplayState.Ready or StatusDisplayState.Working or StatusDisplayState.Done);

    private void UpdateLabel()
    {
        (label.text, label.color) = state switch
        {
            StatusDisplayState.Working => ("Working", new Color(1f, 0.76f, 0.35f)),
            StatusDisplayState.Done => ("Done", new Color(0.55f, 1f, 0.71f)),
            _ => ("Ready", new Color(0.72f, 0.90f, 1f))
        };
    }

    private bool CreateDisplay()
    {
        if (TryGetComponent(out FurnitureDisplayAnchor anchor))
        {
            if (!anchor.TryGetPlacement(out Transform parent, out Vector3 position, out Quaternion rotation, out float scale)) return false;
            CreateCanvas(parent, position, rotation, scale);
            return true;
        }
        if (!FurnitureGeometry.TryGetLocalBounds(transform, out Bounds bounds)) return false;
        float width = bounds.size.x * 0.85f;
        Vector3 above = bounds.center + Vector3.up * (bounds.size.y * 0.5f + width * 0.33f);
        CreateCanvas(transform, above, Quaternion.identity, width / 600f);
        return true;
    }

    private void CreateCanvas(Transform parent, Vector3 position, Quaternion rotation, float scale)
    {
        display = new GameObject("Status Display", typeof(RectTransform), typeof(Canvas), typeof(Image));
        display.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        var rect = (RectTransform)display.transform;
        rect.SetParent(parent, false);
        defaultPosition = position;
        defaultRotation = rotation;
        defaultScale = scale;
        rect.sizeDelta = new Vector2(600f, 350f);
        Image background = display.GetComponent<Image>();
        background.color = new Color(0.055f, 0.085f, 0.13f);
        background.raycastTarget = false;

        label = new GameObject("Status", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        RectTransform textRect = label.rectTransform;
        textRect.SetParent(rect, false);
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = textRect.offsetMax = Vector2.zero;
        label.fontSize = 120f;
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false;
    }
}
