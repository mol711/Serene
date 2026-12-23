using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

// Creates placeholder gesture states (Gesture_Wave, Gesture_Nod) in ShinoAnimator.controller
// and default Resources assets (GestureTable.asset, ExpressionMap.asset) without overwriting existing work.
// Batch entry point: -executeMethod SereneGesturePlaceholders.Create
public static class SereneGesturePlaceholders
{
    public const string AnimatorControllerPath = "Assets/Animator/ShinoAnimator.controller";
    public const string PlaceholderFbxPath = "Assets/Animations/UAL1_Standard.fbx";
    public const string GestureTableAssetPath = "Assets/Resources/Serene/GestureTable.asset";
    public const string ExpressionMapAssetPath = "Assets/Resources/Serene/ExpressionMap.asset";

    private static readonly string[] PlaceholderStateNames = { "Gesture_Wave", "Gesture_Nod" };

    [MenuItem("Serene/Create Gesture Placeholders")]
    public static void Create()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Stop Play mode before creating gesture placeholders.");

        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AnimatorControllerPath);
        if (controller == null)
            throw new InvalidOperationException("Animator controller not found: " + AnimatorControllerPath);
        if (controller.layers == null || controller.layers.Length == 0 || controller.layers[0].stateMachine == null)
            throw new InvalidOperationException("Base Layer state machine is missing in: " + AnimatorControllerPath);

        AnimatorStateMachine baseLayer = controller.layers[0].stateMachine;
        AnimatorState idleState = baseLayer.states
            .Select(child => child.state)
            .FirstOrDefault(state => state != null && string.Equals(state.name, "Idle", StringComparison.Ordinal));
        if (idleState == null)
            throw new InvalidOperationException("Base Layer Idle state not found in: " + AnimatorControllerPath);

        AnimationClip interactClip = FindInteractClip();
        if (interactClip == null)
            throw new InvalidOperationException("Placeholder clip 'Interact' not found in: " + PlaceholderFbxPath);

        int createdStates = 0;
        int keptStates = 0;
        bool controllerModified = false;

        for (int i = 0; i < PlaceholderStateNames.Length; i++)
        {
            string stateName = PlaceholderStateNames[i];
            bool exists = baseLayer.states.Any(
                child => child.state != null && string.Equals(child.state.name, stateName, StringComparison.Ordinal));
            if (exists)
            {
                keptStates++;
                Debug.Log("SereneGesturePlaceholders: kept existing state " + stateName);
                continue;
            }

            AnimatorState state = baseLayer.AddState(stateName, new Vector3(500f, 240f + i * 60f, 0f));
            state.motion = interactClip;

            // Motion Studio spec 10.3: exit transition to Idle only (no incoming transition).
            AnimatorStateTransition toIdle = state.AddTransition(idleState);
            toIdle.hasExitTime = true;
            toIdle.exitTime = 0.95f;
            toIdle.hasFixedDuration = true;
            toIdle.duration = 0.15f;
            toIdle.offset = 0f;
            toIdle.interruptionSource = TransitionInterruptionSource.None;

            createdStates++;
            controllerModified = true;
            Debug.Log("SereneGesturePlaceholders: created state " + stateName + " with clip " + interactClip.name);
        }

        if (controllerModified)
            EditorUtility.SetDirty(controller);

        EnsureResourcesSereneFolder();

        bool createdGestureTable = EnsureGestureTableAsset();
        bool createdExpressionMap = EnsureExpressionMapAsset();

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log(
            $"SERENE_GESTURE_PLACEHOLDERS_OK: states created={createdStates}, kept={keptStates}, " +
            $"GestureTable={(createdGestureTable ? "created" : "kept")}, " +
            $"ExpressionMap={(createdExpressionMap ? "created" : "kept")}.");
    }

    private static AnimationClip FindInteractClip()
    {
        UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(PlaceholderFbxPath);
        if (assets == null) return null;

        AnimationClip fallback = null;
        foreach (UnityEngine.Object obj in assets)
        {
            var clip = obj as AnimationClip;
            if (clip == null || string.IsNullOrEmpty(clip.name)) continue;
            if (clip.name.StartsWith("__preview__", StringComparison.Ordinal)) continue;

            if (string.Equals(clip.name, "Armature|Interact", StringComparison.Ordinal) ||
                string.Equals(clip.name, "Interact", StringComparison.Ordinal))
                return clip;

            if (fallback == null && clip.name.EndsWith("|Interact", StringComparison.Ordinal))
                fallback = clip;
        }
        return fallback;
    }

    private static void EnsureResourcesSereneFolder()
    {
        if (!AssetDatabase.IsValidFolder("Assets/Resources"))
            AssetDatabase.CreateFolder("Assets", "Resources");
        if (!AssetDatabase.IsValidFolder("Assets/Resources/Serene"))
            AssetDatabase.CreateFolder("Assets/Resources", "Serene");
    }

    private static bool EnsureGestureTableAsset()
    {
        if (AssetDatabase.LoadMainAssetAtPath(GestureTableAssetPath) != null)
        {
            Debug.Log("SereneGesturePlaceholders: kept existing " + GestureTableAssetPath);
            return false;
        }

        GestureTable table = ScriptableObject.CreateInstance<GestureTable>();
        table.SetDefaultEntries();
        AssetDatabase.CreateAsset(table, GestureTableAssetPath);
        Debug.Log("SereneGesturePlaceholders: created " + GestureTableAssetPath);
        return true;
    }

    private static bool EnsureExpressionMapAsset()
    {
        if (AssetDatabase.LoadMainAssetAtPath(ExpressionMapAssetPath) != null)
        {
            Debug.Log("SereneGesturePlaceholders: kept existing " + ExpressionMapAssetPath);
            return false;
        }

        ExpressionMap map = ScriptableObject.CreateInstance<ExpressionMap>();
        map.SetDefaultEntries();
        AssetDatabase.CreateAsset(map, ExpressionMapAssetPath);
        Debug.Log("SereneGesturePlaceholders: created " + ExpressionMapAssetPath);
        return true;
    }
}
