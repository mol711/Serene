using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static RuntimeUi;

internal sealed class FurnitureListPanel
{
    private const int PageSize = 5;
    private const float NavigationWidth = 232f;
    private const float NavigationButtonWidth = NavigationWidth / 3f;
    private const float NavigationHeight = 68f;
    private const float MissingModelsHeight = 28f;
    private const float BodyHeight = 218f;
    private const float ShortcutsBodyHeight = 256f;
    private const float CameraBodyHeight = 336f;
    private readonly RectTransform canvas;
    private readonly RectTransform container;
    private readonly RectTransform body;
    private readonly GameObject listContent;
    private readonly GameObject shortcutContent;
    private readonly GameObject cameraContent;
    private readonly GameObject roomContent;
    private readonly TMP_Text header;
    private readonly TMP_Text roomsHeader;
    private readonly TMP_Text missingModels;
    private readonly string roomsTitle;
    private readonly TMP_Text pageLabel;
    private readonly Button previous;
    private readonly Button next;
    private readonly Button[] rows = new Button[PageSize];
    private readonly TMP_Text[] rowLabels = new TMP_Text[PageSize];
    private readonly EditableFurniture[] rowTargets = new EditableFurniture[PageSize];
    private readonly string[] rowNames = new string[PageSize];
    private int renderedPage = -1;
    private readonly List<EditableFurniture> visibleFurniture = new List<EditableFurniture>();
    private int page;

    public FurnitureListPanel(RectTransform canvas, Action<EditableFurniture> select, TMP_FontAsset nameFont,
        RoomCameraPreset presets, Action cancelDrag, RoomTemplate room, Func<RoomTemplate, bool> switchRoom,
        Func<string> restoreInitialFurniture, Func<bool> exportLockImage)
    {
        this.canvas = canvas;
        container = Box(canvas, "FurnitureList", 16, 16, NavigationWidth, NavigationHeight);
        body = Box(container, "FurnitureListBody", 0, NavigationHeight, NavigationWidth, BodyHeight);
        RectTransform warning = Box(container, "MissingModels", 0, NavigationHeight, NavigationWidth, MissingModelsHeight);
        warning.gameObject.AddComponent<Image>().color = RuntimeUiTheme.WarningBackground;
        missingModels = Label(warning, "", 8, 0, 216, MissingModelsHeight, 13);
        warning.gameObject.SetActive(false);
        Image bodyImage = body.gameObject.AddComponent<Image>();
        bodyImage.color = RuntimeUiTheme.PanelBackground;
        RuntimeUiTheme.AddBorder(bodyImage);
        RectTransform list = Box(body, "ListContent", 0, 0, NavigationWidth, BodyHeight);
        listContent = list.gameObject;
        shortcutContent = Label(body,
            "E   Exit edit mode\nI / N   Import GLB / Add chair\nDrag / Shift + drag   Move / Snap\nEsc   Cancel drag / chair action\nArrows / PgUp / PgDn   Move\nShift + move keys   Fine move\nQ / R   Rotate    Z / X   Scale\nCtrl+D   Duplicate    Del   Delete\nCtrl+Z   Undo    Ctrl+Y   Redo\nCtrl+Shift+Z   Redo\n1   Idle / Stand up    2   Walk\n3   Sit    4   Work\n5   Walk to chair and sit\n6   Run chair work demo",
            8, 6, 216, ShortcutsBodyHeight - 12f, 13).gameObject;
        shortcutContent.SetActive(false);
        RectTransform cameraPanel = Box(body, "CameraContent", 0, 0, NavigationWidth, CameraBodyHeight);
        cameraContent = cameraPanel.gameObject;
        TMP_Text viewLabel = Label(cameraPanel, presets.CurrentName, 8, 8, 216, 28, 16);
        if (nameFont != null) viewLabel.font = nameFont;
        viewLabel.richText = false;
        viewLabel.overflowMode = TextOverflowModes.Ellipsis;
        TMP_Text zoomLabel = Label(cameraPanel, presets.ZoomLabel, 8, 83, 216, 26, 15);
        TMP_Text cameraMessage = Label(cameraPanel, "", 8, 291, 216, 38, 13);
        Button resetView = AddButton(cameraPanel, "Reset zoom & direction", 8, 219, 216, () =>
        {
            cancelDrag();
            bool changed = presets.TryResetView();
            zoomLabel.text = presets.ZoomLabel;
            cameraMessage.text = changed ? "Zoom and direction reset." : "Could not save the reset.";
        }, out _);
        resetView.interactable = presets.CanResetView;
        void RefreshCameraLabels()
        {
            viewLabel.text = presets.CurrentName;
            zoomLabel.text = presets.ZoomLabel;
            resetView.interactable = presets.CanResetView;
        }
        presets.HistoryRestored += () =>
        {
            RefreshCameraLabels();
            cameraMessage.text = "";
        };
        void SwitchCamera(int direction)
        {
            cancelDrag();
            bool changed = presets.TrySwitch(direction);
            RefreshCameraLabels();
            cameraMessage.text = changed ? "" : "Could not save camera selection.";
        }
        void AdjustZoom(bool zoomIn)
        {
            cancelDrag();
            bool changed = presets.TryAdjustZoom(zoomIn);
            zoomLabel.text = presets.ZoomLabel;
            cameraMessage.text = changed ? "" : "Could not change and save zoom.";
        }
        void AdjustLook(int pitchDirection, int yawDirection)
        {
            cancelDrag();
            bool changed = presets.TryAdjustLook(pitchDirection, yawDirection);
            cameraMessage.text = changed ? "" : "Could not change and save camera direction.";
        }
        AddButton(cameraPanel, "Previous", 8, 44, 104, () => SwitchCamera(-1), out _).interactable = presets.CanSwitch;
        AddButton(cameraPanel, "Next", 120, 44, 104, () => SwitchCamera(1), out _).interactable = presets.CanSwitch;
        AddButton(cameraPanel, "Zoom in", 8, 116, 104, () => AdjustZoom(true), out _).interactable = presets.CanEditView;
        AddButton(cameraPanel, "Zoom out", 120, 116, 104, () => AdjustZoom(false), out _).interactable = presets.CanEditView;
        AddButton(cameraPanel, "Look left", 8, 151, 104, () => AdjustLook(0, -1), out _).interactable = presets.CanEditView;
        AddButton(cameraPanel, "Look right", 120, 151, 104, () => AdjustLook(0, 1), out _).interactable = presets.CanEditView;
        AddButton(cameraPanel, "Look up", 8, 185, 104, () => AdjustLook(-1, 0), out _).interactable = presets.CanEditView;
        AddButton(cameraPanel, "Look down", 120, 185, 104, () => AdjustLook(1, 0), out _).interactable = presets.CanEditView;
        AddButton(cameraPanel, "Export lock image", 8, 253, 216, () =>
        {
            cameraMessage.text = exportLockImage() ? "Saved lock-screen.png" : "Export failed (see log).";
        }, out _);
        cameraContent.SetActive(false);
        header = AddNavigationButton(container, "Furniture", 0, 34, () => ToggleBody(listContent));
        AddNavigationButton(container, "Shortcuts", NavigationButtonWidth, 34, () => ToggleBody(shortcutContent));
        AddNavigationButton(container, "Camera", NavigationButtonWidth * 2f, 34, () => ToggleBody(cameraContent));
        for (int column = 1; column < 3; column++)
        {
            Image divider = Box(container, "NavigationDivider", NavigationButtonWidth * column - 0.5f,
                34, 1, 30).gameObject.AddComponent<Image>();
            divider.color = RuntimeUiTheme.Border;
            divider.raycastTarget = false;
        }
        RectTransform roomPanel = Box(body, "RoomContent", 0, 0, NavigationWidth, BodyHeight);
        roomContent = roomPanel.gameObject;
        Label(roomPanel, "Choose a room to save & switch", 8, 6, 216, 28, 14);
        TMP_Text roomMessage = Label(roomPanel, "", 8, 145, 216, 48, 13);
        float roomButtonY = 39f;
        foreach (RoomTemplate option in RoomTemplate.Available)
        {
            bool current = option == room;
            string buttonLabel = current ? $"{option.Name} (current)" : option.Name;
            AddButton(roomPanel, buttonLabel, 8, roomButtonY, current ? 148 : 216, () =>
            {
                roomMessage.text = switchRoom(option) ? "Switching room..." : "Could not switch rooms (see log).";
            }, out _).interactable = !current;
            if (current)
                AddButton(roomPanel, "Reset", 160, roomButtonY, 64,
                    () => roomMessage.text = restoreInitialFurniture(), out _);
            roomButtonY += 34f;
        }
        roomContent.SetActive(false);
        roomsTitle = $"Rooms / {room.Name}";
        roomsHeader = AddNavigationButton(container, roomsTitle + " +", 0, 0,
            () => ToggleBody(roomContent), NavigationWidth);

        for (int i = 0; i < PageSize; i++)
        {
            int index = i;
            rows[i] = AddButton(list, "", 8, 8 + i * 34, 216, () => select(rowTargets[index]), out rowLabels[i]);
            rowLabels[i].overflowMode = TextOverflowModes.Ellipsis;
            rowLabels[i].richText = false;
            if (nameFont != null) rowLabels[i].font = nameFont;
        }

        previous = AddButton(list, "<", 8, 182, 42, () => page--, out _);
        next = AddButton(list, ">", 182, 182, 42, () => page++, out _);
        pageLabel = Label(list, "", 56, 182, 120, 30, 14);
        pageLabel.alignment = TextAlignmentOptions.Center;
    }

    private void ToggleBody(GameObject content)
    {
        bool alreadyShowing = body.gameObject.activeSelf && content.activeSelf;
        ShowBody(alreadyShowing ? null : content);
    }

    public void ShowRoomSelection() => ShowBody(roomContent);

    public void ShowMissingModels(int count)
    {
        RectTransform warning = (RectTransform)missingModels.transform.parent;
        warning.gameObject.SetActive(count > 0);
        if (count > 0) missingModels.text = $"Missing GLB: {count} (see log)";

        float height = NavigationHeight + (count > 0 ? MissingModelsHeight : 0f);
        container.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
        body.anchoredPosition = new Vector2(0f, -height);
    }

    private void ShowBody(GameObject content)
    {
        listContent.SetActive(content == listContent);
        shortcutContent.SetActive(content == shortcutContent);
        cameraContent.SetActive(content == cameraContent);
        roomContent.SetActive(content == roomContent);
        float height = content == cameraContent ? CameraBodyHeight :
            content == shortcutContent ? ShortcutsBodyHeight : BodyHeight;
        body.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
        roomsHeader.text = roomsTitle + (content == roomContent ? " -" : " +");
        body.gameObject.SetActive(content != null);
    }

    public void Refresh(IReadOnlyList<EditableFurniture> furniture, EditableFurniture selected)
    {
        Vector2 available = canvas.rect.size;
        if (available.x > 0 && available.y > 0)
        {
            bool expanded = body.gameObject.activeSelf;
            float margin = Mathf.Min(16f, Mathf.Min(available.x, available.y) * 0.05f);
            float height = container.rect.height + (expanded ? body.rect.height : 0f);
            float fit = Mathf.Min((available.x - 2f * margin) / container.rect.width,
                (available.y - 2f * margin) / height);
            container.localScale = Vector3.one * Mathf.Min(1f, fit);
            container.anchoredPosition = new Vector2(margin, -margin);
        }

        header.text = body.gameObject.activeSelf && listContent.activeSelf ? "Furniture -" : "Furniture +";
        if (!listContent.activeInHierarchy) return;

        visibleFurniture.Clear();
        foreach (EditableFurniture item in furniture)
        {
            if (item != null && item.gameObject.activeInHierarchy) visibleFurniture.Add(item);
        }

        int count = visibleFurniture.Count;
        int pages = Mathf.Max(1, (count + PageSize - 1) / PageSize);
        page = Mathf.Clamp(page, 0, pages - 1);
        if (count == 0) pageLabel.text = "No furniture";
        else pageLabel.SetText("{0} / {1}", (float)(page + 1), (float)pages);
        previous.interactable = page > 0;
        next.interactable = page + 1 < pages;

        for (int row = 0; row < PageSize; row++)
        {
            int index = page * PageSize + row;
            EditableFurniture item = index < count ? visibleFurniture[index] : null;
            string name = item == null ? null : item.name;
            if (renderedPage != page || rowTargets[row] != item || rowNames[row] != name)
                rowLabels[row].text = item == null ? "" : $"{index + 1}. {name}";
            rowTargets[row] = item;
            rowNames[row] = name;
            rows[row].gameObject.SetActive(item != null);
            rowLabels[row].color = item == selected ? RuntimeUiTheme.SelectedText : RuntimeUiTheme.Text;
            rowLabels[row].fontStyle = item == selected ? FontStyles.Bold : FontStyles.Normal;
        }
        renderedPage = page;
    }

    private static TMP_Text AddNavigationButton(Transform parent, string text, float x, float y, Action click,
        float width = NavigationButtonWidth)
    {
        AddButton(parent, text, x, y, width, click, out TMP_Text label);
        label.rectTransform.anchoredPosition = Vector2.zero;
        label.rectTransform.sizeDelta = new Vector2(width, 30f);
        label.alignment = TextAlignmentOptions.Center;
        label.fontSize = 13f;
        return label;
    }

    private static Button AddButton(Transform parent, string text, float x, float y, float width,
        Action action, out TMP_Text label)
    {
        RectTransform rect = Box(parent, "ListButton", x, y, width, 30);
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = RuntimeUiTheme.ButtonBackground;
        RuntimeUiTheme.AddBorder(image);
        Button button = rect.gameObject.AddComponent<Button>();
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.targetGraphic = image;
        button.onClick.AddListener(() => action());
        label = Label(rect, text, 8, 0, width - 16, 30, 15);
        return button;
    }
}
