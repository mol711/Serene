using static RuntimeUi;
using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Runtime UI: no scene references or Inspector setup required.
internal sealed class FurnitureTransformPanel : IDisposable
{
    private readonly GameObject root;
    private readonly RectTransform canvasRect;
    private readonly RectTransform panel;
    private readonly FurnitureListPanel furnitureList;
    private readonly TMP_Text title;
    private readonly TMP_Text message;
    private readonly TMP_Text functionButtonLabel;
    private readonly GameObject sampleStatusButton;
    private readonly GameObject adjustStatusButton;
    private readonly RectTransform statusAdjustments;
    private bool showStatusAdjustments;
    private readonly float basePanelHeight;
    private readonly TMP_FontAsset nameFont;
    private readonly TMP_InputField nameInput;
    private readonly TMP_InputField[] fields = new TMP_InputField[9];
    private readonly Func<EditableFurniture, string, Vector3, Vector3, Vector3, bool> apply;
    private EditableFurniture target;
    private Vector3 shownPosition;
    private Quaternion shownRotation;
    private Vector3 shownScale;
    private bool dirty;
    private Vector2 headerDragStart;

    public static bool IsTextInputFocused
    {
        get
        {
            GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            TMP_InputField input = selected != null ? selected.GetComponentInParent<TMP_InputField>() : null;
            return input != null && input.isFocused;
        }
    }

    public FurnitureTransformPanel(Func<EditableFurniture, string, Vector3, Vector3, Vector3, bool> apply,
        Action<EditableFurniture> toggleStatusDisplay, Action<EditableFurniture, StatusDisplayAdjustment> applyDisplayAdjustment,
        Action<EditableFurniture> replaceModel,
        Action<EditableFurniture> select, Action<EditableFurniture> moveToSpawnPoint,
        RoomCameraPreset cameraPresets, Action cancelDrag, RoomTemplate room, Func<RoomTemplate, bool> switchRoom,
        Func<string> restoreInitialFurniture, Func<bool> exportLockImage)
    {
        this.apply = apply;
        root = new GameObject("FurnitureTransformPanel", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
        canvasRect = (RectTransform)root.transform;
        root.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        root.GetComponent<Canvas>().sortingOrder = 50;
        #if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        nameFont = TMP_FontAsset.CreateFontAsset("Meiryo", "Regular");
        #else
        nameFont = null;
        #endif
        furnitureList = new FurnitureListPanel(canvasRect, select, nameFont, cameraPresets, cancelDrag, room,
            switchRoom, restoreInitialFurniture, exportLockImage);
        float functionButtonY = moveToSpawnPoint != null ? 446 : 406;
        basePanelHeight = functionButtonY + 86;
        panel = Box(root.transform, "Panel", 0, 0, 340, basePanelHeight);
        panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(1, 1);
        panel.anchoredPosition = new Vector2(-16, -16);
        Image panelImage = panel.gameObject.AddComponent<Image>();
        panelImage.color = RuntimeUiTheme.PanelBackground;
        RuntimeUiTheme.AddBorder(panelImage);
        RectTransform header = Box(panel, "DragHeader", 0, 0, 340, 68);
        header.gameObject.AddComponent<Image>().color = RuntimeUiTheme.HeaderBackground;
        EventTrigger dragHandle = header.gameObject.AddComponent<EventTrigger>();
        var beginDrag = new EventTrigger.Entry { eventID = EventTriggerType.BeginDrag };
        beginDrag.callback.AddListener(data =>
        {
            if (data is PointerEventData pointer && pointer.button == PointerEventData.InputButton.Left)
                headerDragStart = panel.anchoredPosition;
        });
        dragHandle.triggers.Add(beginDrag);
        var drag = new EventTrigger.Entry { eventID = EventTriggerType.Drag };
        drag.callback.AddListener(data =>
        {
            if (data is PointerEventData pointer) MovePanel(pointer);
        });
        dragHandle.triggers.Add(drag);
        Label(header, "Furniture", 14, 10, 310, 26, 22);
        title = Label(header, "", 14, 40, 310, 24, 16);
        title.overflowMode = TextOverflowModes.Ellipsis;
        title.richText = false;
        if (nameFont != null) title.font = nameFont;
        Label(panel, "Name", 14, 78, 82, 32, 16);
        nameInput = Input(panel, 100, 78, 216, 0);
        if (nameFont != null) nameInput.textComponent.font = nameFont;
        string[] axes = { "X", "Y", "Z" };
        for (int col = 0; col < 3; col++) Label(panel, axes[col], 100 + col * 76, 114, 68, 22, 16);
        string[] rows = { "Position", "Rotation", "Scale" };
        for (int row = 0; row < 3; row++)
        {
            float y = 142 + row * 44;
            Label(panel, rows[row], 14, y, 82, 32, 16);
            for (int col = 0; col < 3; col++) fields[row * 3 + col] = Input(panel, 100 + col * 76, y);
        }
        Label(panel, "Position: world / Rotation: local degrees", 14, 272, 312, 22, 13).color = RuntimeUiTheme.MutedText;
        Label(panel, "Shift + drag to snap to grid", 14, 294, 312, 22, 13).color = RuntimeUiTheme.MutedText;
        message = Label(panel, "", 14, 318, 312, 42, 14);
        // Shows both hints ("Press Apply...") and errors, so use the accent color rather than an error color.
        message.color = RuntimeUiTheme.SelectedText;
        Button(panel, "Apply", 14, 366, () => TryApplyPending());
        Button(panel, "Revert fields", 178, 366, Refresh);
        if (moveToSpawnPoint != null)
        {
            Button(panel, "Move to spawn point", 14, 406, () =>
            {
                if (target == null || !TryApplyPending()) return;
                moveToSpawnPoint(target);
                Refresh();
            }, 312);
        }
        functionButtonLabel = Button(panel, "Status Display: Off", 14, functionButtonY, () =>
        {
            if (target != null && TryApplyPending()) toggleStatusDisplay(target);
        }, 312);
        Button(panel, "Replace model (GLB)", 14, functionButtonY + 40f, () =>
        {
            if (target != null && TryApplyPending()) replaceModel(target);
        }, 312);
        sampleStatusButton = Button(panel, "Next sample state", 14, functionButtonY + 80f, () =>
        {
            if (target != null && target.Function == FurnitureFunction.StatusDisplay &&
                target.TryGetComponent(out FurnitureStatusDisplay display)) display.NextSampleState();
        }).transform.parent.gameObject;
        adjustStatusButton = Button(panel, "Adjust display", 178, functionButtonY + 80f,
            () => showStatusAdjustments = !showStatusAdjustments).transform.parent.gameObject;
        statusAdjustments = Box(panel, "Status Display Adjustments", 14, functionButtonY + 120f, 312, 170);
        Label(statusAdjustments, "Move (5% of default width)", 0, 0, 312, 24, 13);
        Label(statusAdjustments, "Rotate (5°)", 0, 62, 312, 24, 13);
        for (int axis = 0; axis < 3; axis++)
        {
            int index = axis;
            float x = axis * 104f;
            Button(statusAdjustments, axes[axis] + " -", x, 26, () => AdjustAxis(index, -1, rotate: false), 48);
            Button(statusAdjustments, axes[axis] + " +", x + 50, 26, () => AdjustAxis(index, 1, rotate: false), 48);
            Button(statusAdjustments, axes[axis] + " -", x, 88, () => AdjustAxis(index, -1, rotate: true), 48);
            Button(statusAdjustments, axes[axis] + " +", x + 50, 88, () => AdjustAxis(index, 1, rotate: true), 48);
        }
        Button(statusAdjustments, "Size -", 0, 128, () => AdjustSize(-0.1f), 94);
        Button(statusAdjustments, "Size +", 104, 128, () => AdjustSize(0.1f), 94);
        Button(statusAdjustments, "Reset", 208, 128, () =>
        {
            if (target != null) applyDisplayAdjustment(target, default);
        }, 104);

        void AdjustAxis(int axis, int direction, bool rotate)
        {
            if (target == null) return;
            StatusDisplayAdjustment value = target.DisplayAdjustment;
            if (rotate) value.angles[axis] = (value.angles[axis] + direction * 5f) % 360f;
            else value.offset[axis] += direction * 0.05f;
            applyDisplayAdjustment(target, value);
        }

        void AdjustSize(float delta)
        {
            if (target == null) return;
            StatusDisplayAdjustment value = target.DisplayAdjustment;
            value.sizeOffset = Mathf.Clamp(value.sizeOffset + delta, -0.9f, 3f);
            applyDisplayAdjustment(target, value);
        }

        sampleStatusButton.SetActive(false);
        adjustStatusButton.SetActive(false);
        statusAdjustments.gameObject.SetActive(false);
        root.SetActive(false);
    }

    public void ShowRoomSelection() => furnitureList.ShowRoomSelection();
    public void ShowMissingModels(int count) => furnitureList.ShowMissingModels(count);

    public void UpdateEditor(bool visible, IReadOnlyList<EditableFurniture> furniture, EditableFurniture selection)
    {
        if (root == null) return;
        root.SetActive(visible);
        if (visible) furnitureList.Refresh(furniture, selection);
        SetTarget(visible ? selection : null);
    }

    private void SetTarget(EditableFurniture furniture)
    {
        if (furniture == null || !furniture.gameObject.activeInHierarchy)
        {
            panel.gameObject.SetActive(false);
            target = null;
            dirty = false;
            return;
        }
        panel.gameObject.SetActive(true);
        bool canPreview = furniture.Function == FurnitureFunction.StatusDisplay &&
            furniture.TryGetComponent<FurnitureStatusDisplay>(out _);
        if (target != furniture || !canPreview) showStatusAdjustments = false;
        sampleStatusButton.SetActive(canPreview);
        adjustStatusButton.SetActive(canPreview);
        statusAdjustments.gameObject.SetActive(showStatusAdjustments);
        float height = basePanelHeight + (canPreview ? 40f : 0f) +
            (showStatusAdjustments ? statusAdjustments.rect.height : 0f);
        if (panel.rect.height != height) panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
        float preferred = Mathf.Clamp(Mathf.Min(Screen.width / 1280f, Screen.height / 720f), 0.8f, 1.8f);
        Vector2 available = canvasRect.rect.size;
        if (available.x > 0f && available.y > 0f)
        {
            float fit = Mathf.Min(available.x / panel.rect.width, available.y / panel.rect.height);
            panel.localScale = Vector3.one * Mathf.Min(preferred, fit);
            PlacePanel(panel.anchoredPosition);
        }
        if (target != furniture)
        {
            target = furniture;
            Refresh();
        }
        else if (!IsTextInputFocused &&
            (title.text != target.name || shownPosition != target.transform.position ||
             shownRotation != target.transform.localRotation || shownScale != target.transform.localScale))
        {
            Refresh();
        }
        string functionText = target.Function == FurnitureFunction.StatusDisplay
            ? "Status Display: On" : "Status Display: Off";
        if (functionButtonLabel.text != functionText) functionButtonLabel.text = functionText;
    }

    private void MovePanel(PointerEventData pointer)
    {
        if (pointer.button != PointerEventData.InputButton.Left) return;
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvasRect, pointer.pressPosition, pointer.pressEventCamera, out Vector2 start) &&
            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvasRect, pointer.position, pointer.pressEventCamera, out Vector2 current))
        {
            PlacePanel(headerDragStart + current - start);
        }
    }

    private void PlacePanel(Vector2 position)
    {
        // The panel's anchor and pivot are both the top-right corner.
        Vector2 room = canvasRect.rect.size - panel.rect.size * panel.localScale.x;
        panel.anchoredPosition = new Vector2(
            Mathf.Clamp(position.x, -Mathf.Max(0f, room.x), 0f),
            Mathf.Clamp(position.y, -Mathf.Max(0f, room.y), 0f));
    }

    public bool TryApplyPending()
    {
        if (!dirty || target == null) return true;
        string name = nameInput.text.Trim();
        if (name.Length == 0)
        {
            message.text = "Enter a furniture name.";
            return false;
        }
        float[] values = new float[9];
        for (int i = 0; i < values.Length; i++)
        {
            if (!float.TryParse(fields[i].text, NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) ||
                !float.IsFinite(values[i]))
            {
                message.text = "Enter finite numbers (use a decimal point).";
                return false;
            }
        }
        if (values[6] <= 0 || values[7] <= 0 || values[8] <= 0)
        {
            message.text = "Scale must be greater than zero.";
            return false;
        }
        if (!apply(target, name, new Vector3(values[0], values[1], values[2]),
            new Vector3(values[3], values[4], values[5]), new Vector3(values[6], values[7], values[8]))) return false;
        Refresh();
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        return true;
    }

    private void Refresh()
    {
        if (target == null) return;
        title.text = target.name;
        nameInput.SetTextWithoutNotify(target.name);
        shownPosition = target.transform.position;
        shownRotation = target.transform.localRotation;
        shownScale = target.transform.localScale;
        Vector3 angles = target.transform.localEulerAngles;
        float[] values = { shownPosition.x, shownPosition.y, shownPosition.z,
            angles.x, angles.y, angles.z, shownScale.x, shownScale.y, shownScale.z };
        for (int i = 0; i < values.Length; i++) fields[i].SetTextWithoutNotify(values[i].ToString("G9", CultureInfo.InvariantCulture));
        dirty = false;
        message.text = "";
    }

    private TMP_InputField Input(Transform parent, float x, float y, float width = 68, int limit = 32)
    {
        RectTransform rect = Box(parent, "Input", x, y, width, 32);
        Image background = rect.gameObject.AddComponent<Image>();
        background.color = RuntimeUiTheme.InputBackground;
        RuntimeUiTheme.AddBorder(background);
        TMP_InputField input = rect.gameObject.AddComponent<TMP_InputField>();
        input.targetGraphic = background;
        RectTransform viewport = Box(rect, "Viewport", 5, 2, width - 10, 28);
        viewport.gameObject.AddComponent<RectMask2D>();
        TMP_Text text = Label(viewport, "", 0, 0, width - 10, 28, 16);
        text.richText = false;
        text.color = RuntimeUiTheme.Text;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        input.textViewport = viewport;
        input.textComponent = text;
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.richText = false;
        input.characterLimit = limit;
        input.onValueChanged.AddListener(_ => { dirty = true; message.text = "Press Apply or Enter to confirm."; });
        input.onSubmit.AddListener(_ => TryApplyPending());
        return input;
    }

    private static TMP_Text Button(Transform parent, string title, float x, float y, Action click, float width = 148)
    {
        RectTransform rect = Box(parent, title, x, y, width, 34);
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = RuntimeUiTheme.ButtonBackground;
        RuntimeUiTheme.AddBorder(image);
        UnityEngine.UI.Button button = rect.gameObject.AddComponent<UnityEngine.UI.Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(() => click());
        TMP_Text label = Label(rect, title, 0, 0, width, 34, 17);
        label.alignment = TextAlignmentOptions.Center;
        return label;
    }

    public void Dispose()
    {
        if (root != null) UnityEngine.Object.Destroy(root);
        if (nameFont != null)
        {
            if (nameFont.atlasTextures != null)
            {
                foreach (Texture2D atlas in nameFont.atlasTextures)
                {
                    if (atlas != null) UnityEngine.Object.Destroy(atlas);
                }
            }
            if (nameFont.material != null) UnityEngine.Object.Destroy(nameFont.material);
            UnityEngine.Object.Destroy(nameFont);
        }
    }
}
