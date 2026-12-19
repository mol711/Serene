using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

public sealed partial class FurnitureEditController
{
    private void Update()
    {
        // Mascot mode shows only the character: no furniture editing.
        if (MascotRuntime.IsActive)
        {
            if (isEditMode) SetEditMode(false);
            else furnitureDrag.Cancel();
            return;
        }

        if (isLoadingLayout || isImportingFurniture)
        {
            ClearFurnitureClicks();
            furnitureDrag.Cancel();
            return;
        }

        Keyboard keyboard = Keyboard.current;

        if (FurnitureTransformPanel.IsTextInputFocused)
        {
            ClearFurnitureClicks();
            furnitureDrag.Cancel();
            return;
        }

        if (keyboard != null && keyboard.eKey.wasPressedThisFrame)
        {
            SetEditMode(!isEditMode);
        }

        if (keyboard != null &&
            !(keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed) &&
            keyboard.digit8Key.wasPressedThisFrame)
        {
            AmbientBehavior ambient = characterActions != null ? characterActions.GetComponent<AmbientBehavior>() : null;
            if (ambient == null || !ambient.TriggerNextNow())
                Debug.LogWarning("待機行動を開始できません。座れるベッドか椅子と通路を確認してください。");
        }

        if (!isEditMode)
        {
            if (keyboard != null && keyboard.digit7Key.wasPressedThisFrame &&
                !keyboard.ctrlKey.isPressed && !keyboard.altKey.isPressed && !keyboard.shiftKey.isPressed &&
                characterActions != null && characterActions.InSeatedPose)
                characterActions.PlayGesture("Gesture_Wave");
            return;
        }

        if (keyboard != null && (keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed))
        {
            ClearFurnitureClicks();
            bool redo = keyboard.yKey.wasPressedThisFrame ||
                (keyboard.zKey.wasPressedThisFrame && (keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed));
            bool undo = keyboard.zKey.wasPressedThisFrame && !redo;
            if (undo || redo)
            {
                // An unfinished drag is cancelled first, without consuming an older edit.
                if (furnitureDrag.IsActive) furnitureDrag.Cancel();
                else
                {
                    selectionHighlight.Clear();
                    if (redo) editHistory.Redo();
                    else editHistory.Undo();
                }
            }
            else if (keyboard.dKey.wasPressedThisFrame && !furnitureDrag.IsActive)
            {
                DuplicateFurniture();
            }
            else if (Mouse.current == null || !Mouse.current.leftButton.isPressed) furnitureDrag.End();
            // Ctrl+Z must not also trigger the existing Z scale shortcut.
            return;
        }

        PreviewCharacterAction(keyboard);
        UpdateFurniturePointer(Mouse.current, keyboard);

        if (keyboard != null && keyboard.nKey.wasPressedThisFrame)
        {
            AddDefaultFurniture();
        }

        if (keyboard != null && keyboard.deleteKey.wasPressedThisFrame)
        {
            RemoveSelectedFurniture();
        }

        if (keyboard != null && selectedFurniture != null && !furnitureDrag.IsActive)
        {
            EditableFurniture edited = selectedFurniture;
            FurniturePose before = new FurniturePose(edited.transform);
            MoveFurniture(keyboard);
            RotateAndScaleFurniture(keyboard);
            RecordTransformEdit(edited, before);
        }

        if (keyboard != null && keyboard.iKey.wasPressedThisFrame)
        {
            ImportFurniture();
        }
    }

    private void PreviewCharacterAction(Keyboard keyboard)
    {
        if (keyboard == null || characterActions == null) return;

        if (keyboard.digit1Key.wasPressedThisFrame) characterActions.TrySetAction(CharacterAction.Idle);
        else if (keyboard.digit2Key.wasPressedThisFrame) characterActions.TrySetAction(CharacterAction.Walking);
        else if (keyboard.digit3Key.wasPressedThisFrame) characterActions.TrySetAction(CharacterAction.Sitting);
        else if (keyboard.digit4Key.wasPressedThisFrame) characterActions.TrySetAction(CharacterAction.Working);
        else if (keyboard.digit5Key.wasPressedThisFrame || keyboard.digit6Key.wasPressedThisFrame)
        {
            CharacterAction seatedAction = keyboard.digit6Key.wasPressedThisFrame ? CharacterAction.Working : CharacterAction.Sitting;
            FurnitureStatusDisplay workDisplay = seatedAction == CharacterAction.Working
                ? FindNearestStatusDisplay(selectedFurniture)
                : null;
            if (!characterActions.TryStartChairAction(selectedFurniture, seatedAction, activeFurniture,
                () => furnitureDrag.HasMoved, workDisplay))
                Debug.LogWarning("椅子での動作を開始できません。座れる家具を選び、椅子の前と通路を空けてください。");
        }
        else if (keyboard.digit7Key.wasPressedThisFrame)
        {
            if (!characterActions.TryPlayNextGesture())
                Debug.LogWarning("ジェスチャーを再生できません。立って待機している状態で、Gesture_ ステートがあることを確認してください。");
        }
        else if (keyboard.mKey.wasPressedThisFrame)
        {
            if (modelSwitcher != null && modelSwitcher.TrySwitchToNext(out CharacterActionController updatedActions))
                characterActions = updatedActions;
        }
    }

    internal FurnitureStatusDisplay FindNearestStatusDisplay(EditableFurniture chair)
    {
        FurnitureStatusDisplay workDisplay = null;
        float nearestDistance = float.PositiveInfinity;
        foreach (EditableFurniture item in activeFurniture)
        {
            if (item == null || !item.gameObject.activeInHierarchy || item.Function != FurnitureFunction.StatusDisplay ||
                !item.TryGetComponent(out FurnitureStatusDisplay display)) continue;
            float distance = chair == null ? 0f : (item.transform.position - chair.transform.position).sqrMagnitude;
            if (distance >= nearestDistance) continue;
            nearestDistance = distance;
            workDisplay = display;
        }
        return workDisplay;
    }

    private void UpdateFurniturePointer(Mouse mouse, Keyboard keyboard)
    {
        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
        {
            ClearFurnitureClicks();
            if (!furnitureDrag.IsActive) characterActions?.CancelWalkAndSit();
            furnitureDrag.Cancel();
            return;
        }
        if (mouse == null)
        {
            ClearFurnitureClicks();
            furnitureDrag.End();
            return;
        }

        Vector2 pointer = mouse.position.ReadValue();
        bool overUI = UnityEngine.EventSystems.EventSystem.current != null &&
            UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject();
        if (mouse.leftButton.wasPressedThisFrame)
        {
            if (overUI) ClearFurnitureClicks();
            else
            {
                SelectFurniture(pointer);
                if (selectedFurniture != lastClickedFurniture) ClearFurnitureClicks();
                pressedFurniture = selectedFurniture;
                furniturePressPosition = pointer;
                furniturePressTime = Time.unscaledTime;
                furnitureDrag.Begin(roomCamera, selectedFurniture, pointer);
            }
        }

        if (pressedFurniture != null &&
            (overUI || (pointer - furniturePressPosition).sqrMagnitude >= FurnitureDragInteraction.DragThresholdSquared))
            ClearFurnitureClicks();

        if (!mouse.leftButton.isPressed)
        {
            furnitureDrag.End();
            if (mouse.leftButton.wasReleasedThisFrame) CompleteFurnitureClick(pointer);
        }
        else if (!overUI)
        {
            bool snap = keyboard != null && (keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed);
            furnitureDrag.Move(roomCamera, pointer, snap ? dragSnapStep : 0f);
        }
    }

    private void CompleteFurnitureClick(Vector2 pointer)
    {
        EditableFurniture clicked = pressedFurniture;
        pressedFurniture = null;
        float now = Time.unscaledTime;
        if (clicked == null || clicked != selectedFurniture || now - furniturePressTime > DoubleClickSeconds)
        {
            ClearFurnitureClicks();
            return;
        }

        if (clicked == lastClickedFurniture && now - lastFurnitureClickTime <= DoubleClickSeconds &&
            (pointer - lastFurnitureClickPosition).sqrMagnitude <= DoubleClickDistanceSquared)
        {
            ClearFurnitureClicks();
            if (transformPanel != null && !transformPanel.TryApplyPending()) return;
            selectedFurniture = null;
            Debug.Log("選択解除");
            return;
        }

        lastClickedFurniture = clicked;
        lastFurnitureClickPosition = pointer;
        lastFurnitureClickTime = now;
    }

    private void ClearFurnitureClicks()
    {
        pressedFurniture = null;
        lastClickedFurniture = null;
    }

    private void SelectFurniture(Vector2 screenPosition)
    {
        selectedFurniture = null;

        Ray ray = roomCamera.ScreenPointToRay(screenPosition);
        if (Physics.Raycast(ray, out RaycastHit hit))
        {
            selectedFurniture = hit.collider.GetComponentInParent<EditableFurniture>();
        }

        Debug.Log(selectedFurniture != null
            ? $"選択: {selectedFurniture.FurnitureId}"
            : "選択解除");
    }

    private void SelectFurnitureFromList(EditableFurniture furniture)
    {
        if (!isEditMode || isLoadingLayout || isImportingFurniture || furniture == null ||
            !furniture.gameObject.activeInHierarchy || !activeFurniture.Contains(furniture))
            return;

        if (!transformPanel.TryApplyPending()) return;
        ClearFurnitureClicks();
        furnitureDrag.Cancel();
        selectedFurniture = furniture;
    }

    private void MoveFurniture(Keyboard keyboard)
    {
        float step = moveStep * ((keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed) ? 0.1f : 1f);
        float x = 0f;
        float y = 0f;
        float z = 0f;

        if (keyboard.leftArrowKey.wasPressedThisFrame) x -= step;
        if (keyboard.rightArrowKey.wasPressedThisFrame) x += step;
        if (keyboard.downArrowKey.wasPressedThisFrame) z -= step;
        if (keyboard.upArrowKey.wasPressedThisFrame) z += step;
        if (keyboard.pageUpKey.wasPressedThisFrame) y += step;
        if (keyboard.pageDownKey.wasPressedThisFrame) y -= step;

        selectedFurniture.transform.position += new Vector3(x, y, z);
    }

    private void RotateAndScaleFurniture(Keyboard keyboard)
    {
        Transform furniture = selectedFurniture.transform;

        // 床に垂直なワールドY軸を中心に回す。
        if (keyboard.qKey.wasPressedThisFrame)
        {
            furniture.Rotate(Vector3.up, -15f, Space.World);
        }

        if (keyboard.rKey.wasPressedThisFrame)
        {
            furniture.Rotate(Vector3.up, 15f, Space.World);
        }

        // 3軸に同じ倍率を掛けて、元の縦横比を保つ。
        const float scaleFactor = 1.1f;

        if (keyboard.zKey.wasPressedThisFrame)
        {
            furniture.localScale /= scaleFactor;
        }

        if (keyboard.xKey.wasPressedThisFrame)
        {
            furniture.localScale *= scaleFactor;
        }
    }

}
