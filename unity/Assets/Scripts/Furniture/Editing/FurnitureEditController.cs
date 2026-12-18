using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using System.Collections.Generic;
using System;
using System.IO;
using System.Threading.Tasks;
using TMPro;
using UnityEngine.Serialization;
using Serene.Shared;

public sealed partial class FurnitureEditController : MonoBehaviour
{
    private const float DoubleClickSeconds = 0.35f;
    private const float DoubleClickDistanceSquared = 64f;

    [SerializeField] private Camera roomCamera;
    internal Camera RoomViewCamera => roomCamera;
    [SerializeField] private CharacterActionController characterActions;
    [SerializeField] private string[] lockImageExcludedRootNames;
    [SerializeField] private Transform[] lockImageExcludedRoots;
    [SerializeField] private float moveStep = 0.1f;
    [SerializeField, Min(0.001f)] private float dragSnapStep = 0.1f;

    private static RoomTemplate resumeEditingInRoom;
    private bool isEditMode;
    private EditableFurniture selectedFurniture;
    private EditableFurniture pressedFurniture;
    private Vector2 furniturePressPosition;
    private float furniturePressTime;
    private EditableFurniture lastClickedFurniture;
    private Vector2 lastFurnitureClickPosition;
    private float lastFurnitureClickTime;
    private bool isLoadingLayout;
    private bool layoutLoadFailed;
    private readonly FurnitureSurfaceHighlight selectionHighlight = new FurnitureSurfaceHighlight();
    private readonly FurnitureDragInteraction furnitureDrag = new FurnitureDragInteraction();
    private readonly FurnitureEditHistory editHistory = new FurnitureEditHistory();
    private FurnitureTransformPanel transformPanel;
    private TMP_Text saveButtonLabel;
    private string defaultSaveButtonText;
    private float saveFeedbackUntil;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetRoomSwitchState()
    {
        resumeEditingInRoom = null;
    }

    private void LateUpdate()
    {
        if (MascotRuntime.IsActive)
        {
            selectionHighlight.SetSelection(null);
            return;
        }
        bool showEditor = isEditMode && !isLoadingLayout && !isImportingFurniture;
        selectionHighlight.SetSelection(isEditMode ? selectedFurniture : null);
        transformPanel?.UpdateEditor(showEditor, activeFurniture, selectedFurniture);
        if (saveButton != null && saveButton.activeInHierarchy)
        {
            if (saveFeedbackUntil > 0f && Time.unscaledTime >= saveFeedbackUntil) ClearSaveFeedback();
            ResponsiveSaveButton.Apply(saveButton);
        }
    }

    private void OnDisable()
    {
        transformPanel?.UpdateEditor(false, activeFurniture, null);
        ClearFurnitureClicks();
        furnitureDrag.Cancel();
        selectionHighlight.Clear();
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (hasFocus) return;
        ClearFurnitureClicks();
        furnitureDrag.Cancel();
    }

    private void OnDestroy()
    {
        modelSwitcher?.Dispose();
        transformPanel?.Dispose();
        selectionHighlight.Clear();
    }

    private const string SceneCopyPrefix = "scene-copy:";

    private static bool IsImportedModel(string modelId) =>
        ImportedModelId.IsImported(modelId);

    private bool isImportingFurniture;

    [SerializeField] private EditableFurniture[] furnitureToSave;
    [SerializeField, FormerlySerializedAs("kenneyFurnitureGroup")] private Transform sceneFurnitureGroup;
    [SerializeField] private string sceneModelPrefix = "kenney-";
    [SerializeField] private string restoreFurnitureId = "desk-01";
    [SerializeField] private GameObject saveButton;
    [SerializeField, FormerlySerializedAs("sharkChairPrefab")] private EditableFurniture defaultFurniturePrefab;
    [SerializeField] private string defaultFurnitureModelId = "shark-chair";
    [SerializeField] private FurniturePrefabEntry[] furniturePrefabs = Array.Empty<FurniturePrefabEntry>();
    private readonly Dictionary<string, EditableFurniture> prefabCatalog = new Dictionary<string, EditableFurniture>(StringComparer.Ordinal);
    private ImportedModelStore importedModels;
    [SerializeField] private Transform furnitureSpawnPoint;

    private readonly List<EditableFurniture> activeFurniture =
        new List<EditableFurniture>();
    private readonly List<EditableFurniture> initialFurniture = new List<EditableFurniture>();
    // Read by the runtime pipe to report furniture in state.snapshot (message-contract 5.3).
    internal IReadOnlyList<EditableFurniture> ActiveFurniture => activeFurniture;
    internal bool IsDraggingFurniture => furnitureDrag.HasMoved;
    internal bool IsEditMode => isEditMode;
    internal bool IsLoadingLayout => isLoadingLayout;
    internal CharacterModelSwitcher ModelSwitcher => modelSwitcher;
    internal void SetActiveCharacterActions(CharacterActionController actions)
    {
        if (actions != null) characterActions = actions;
    }
    internal event Action<bool> FurnitureDraggingChanged
    {
        add => furnitureDrag.DraggingChanged += value;
        remove => furnitureDrag.DraggingChanged -= value;
    }
    internal event Action FurnitureLayoutChanged;
    private EditableFurniture restorableFurniture;
    private FurniturePose restorableFurniturePose;
    private string restorableFurnitureName;
    private readonly HashSet<string> removedInitialFurnitureIds =
        new HashSet<string>(StringComparer.Ordinal);
    private readonly List<FurniturePlacement> missingModelPlacements = new List<FurniturePlacement>();

    private RoomTemplate roomTemplate;
    private CharacterModelSwitcher modelSwitcher;
    private string LayoutPath =>
        Path.Combine(Application.persistentDataPath, roomTemplate.SettingsFile("furniture"));

    private async void Start()
    {
        importedModels = new ImportedModelStore(Path.Combine(Application.persistentDataPath, "ImportedModels"));
        if (roomCamera == null)
        {
            Debug.LogError("ルーム編集用のカメラが設定されていません。", this);
            enabled = false;
            return;
        }
        try { InitializePrefabCatalog(); }
        catch (InvalidOperationException ex)
        {
            Debug.LogError(ex.Message, this);
            enabled = false;
            return;
        }
        roomTemplate = RoomTemplate.LoadSelection();
        modelSwitcher = CharacterModelSwitcher.Initialize(this, characterActions, out CharacterActionController activeActions);
        characterActions = activeActions;
        // The room is loaded in every display mode: mascot mode only hides it, and the display can switch back to
        // the room or the wallpaper while the renderer runs (DisplayModeController).
        bool resumeEditing = resumeEditingInRoom == roomTemplate;
        resumeEditingInRoom = null;
        roomTemplate.ApplyDefaults(roomCamera);
        var cameraPresets = new RoomCameraPreset(roomCamera, roomTemplate.SettingsFile("camera"), editHistory);
        transformPanel = new FurnitureTransformPanel(ApplyFurnitureProperties, ToggleStatusDisplay, ApplyDisplayAdjustment,
            ReplaceFurnitureModel, SelectFurnitureFromList,
            furnitureSpawnPoint != null ? MoveFurnitureToSpawnPoint : null, cameraPresets,
            () => furnitureDrag.Cancel(), roomTemplate, TrySwitchRoom, RestoreInitialFurniture, ExportLockImage);
        furnitureDrag.Committed += RecordDragEdit;
        ResponsiveSaveButton.ApplyPanelStyle(saveButton);
        ResponsiveSaveButton.Apply(saveButton);
        saveButtonLabel = saveButton != null ? saveButton.GetComponentInChildren<TMP_Text>(true) : null;
        if (saveButtonLabel != null) defaultSaveButtonText = saveButtonLabel.text;
        if (saveButton != null) saveButton.SetActive(false);

        activeFurniture.Clear();
        removedInitialFurnitureIds.Clear();
        if (furnitureToSave != null) initialFurniture.AddRange(furnitureToSave);
        SceneFurnitureRegistry.Register(sceneFurnitureGroup, initialFurniture, sceneModelPrefix);
        restorableFurniture = initialFurniture.Find(item => item != null && item.FurnitureId == restoreFurnitureId);
        if (restorableFurniture != null)
        {
            restorableFurniturePose = new FurniturePose(restorableFurniture.transform);
            restorableFurnitureName = restorableFurniture.name;
        }
        foreach (EditableFurniture furniture in initialFurniture)
        {
            if (furniture != null) activeFurniture.Add(furniture);
        }

        isLoadingLayout = true;
        try
        {
            await LoadLayoutAsync();
        }
        finally
        {
            isLoadingLayout = false;
        }

        if (this == null) return;
        NotifyFurnitureLayoutChanged();
        transformPanel.ShowMissingModels(missingModelPlacements.Count);
        if (resumeEditing)
        {
            transformPanel.ShowRoomSelection();
            SetEditMode(true);
        }
    }

    private void NotifyFurnitureLayoutChanged()
    {
        if (!isLoadingLayout) FurnitureLayoutChanged?.Invoke();
    }

    private void SetEditMode(bool enabled)
    {
        ClearFurnitureClicks();
        furnitureDrag.Cancel();
        isEditMode = enabled;
        selectedFurniture = null;
        ClearSaveFeedback();
        if (saveButton != null) saveButton.SetActive(enabled);
        Debug.Log(enabled ? "編集モード ON" : "編集モード OFF");
    }

}
