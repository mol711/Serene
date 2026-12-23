using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Serene.Characters;
using Serene.Shared;
using Serene.Shared.Contract;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UniVRM10;

public static class SereneBuild
{
    private const string ScenePath = SereneStartup.ScenePath;

    [MenuItem("Serene/Validate Project")]
    public static void Validate()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new BuildFailedException("Stop Play mode before validating or building.");
        // Do not discard a teammate's unsaved scene when validating interactively.
        if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            throw new BuildFailedException("Validation cancelled.");
        if (!SereneStartup.EnsureModelImports())
            throw new BuildFailedException("Model import failed. Check the Console and model Inspector.");

        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        int errors = 0;
        foreach (var root in scene.GetRootGameObjects())
        foreach (var transform in root.GetComponentsInChildren<Transform>(true))
        {
            var go = transform.gameObject;
            if (PrefabUtility.IsPrefabAssetMissing(go))
            {
                Debug.LogError("Missing prefab: " + go.name, go);
                errors++;
            }
            int missingScripts = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go);
            if (missingScripts > 0) Debug.LogError("Missing scripts: " + go.name + " (" + missingScripts + ")", go);
            errors += missingScripts;
            foreach (var component in go.GetComponents<Component>())
            {
                if (component == null) continue;
                var serialized = new SerializedObject(component);
                var property = serialized.GetIterator();
                while (property.Next(true))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference ||
                        property.objectReferenceValue != null || property.objectReferenceEntityIdValue.Equals(EntityId.None))
                        continue;
                    Debug.LogError("Missing reference: " + go.name + "." + property.propertyPath, go);
                    errors++;
                }
            }
        }

        foreach (var root in scene.GetRootGameObjects())
        foreach (var character in root.GetComponentsInChildren<CharacterActionController>(true))
            errors += ValidateAnimations(character);
        errors += ValidateEntryScene(scene);
        errors += ValidateSharedAssets();
        errors += ValidateGestureAndExpressionMaps();
        errors += ValidateCharacterRoster();
        errors += ValidateMessageContract();
        if (errors != 0) throw new BuildFailedException("Validation errors: " + errors);
        Debug.Log("SERENE_VALIDATION_OK: scene references, character roster, gesture/expression maps and configured animation states checked.");
    }

    // Unity's Newtonsoft.Json must produce the same JSON and framing as the desktop app (message-contract 4.1).
    private static int ValidateMessageContract()
    {
        string failure = Serene.Shared.Contract.ContractSelfCheck.Run();
        if (failure == null) return 0;
        Debug.LogError("Message contract self-check failed: " + failure);
        return 1;
    }

    private static int ValidateSharedAssets()
    {
        int errors = 0;
        foreach (string path in AssetDatabase.GetAllAssetPaths())
        {
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) ||
                !(path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) ||
                  path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) ||
                  path.EndsWith(".controller", StringComparison.OrdinalIgnoreCase))) continue;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (asset == null)
                {
                    Debug.LogError("Missing asset script: " + path);
                    errors++;
                    continue;
                }
                var property = new SerializedObject(asset).GetIterator();
                while (property.Next(true))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference ||
                        property.objectReferenceValue != null || property.objectReferenceEntityIdValue.Equals(EntityId.None)) continue;
                    Debug.LogError("Missing asset reference: " + path + "." + property.propertyPath, asset);
                    errors++;
                }
            }
        }
        return errors;
    }

    private static int ValidateEntryScene(UnityEngine.SceneManagement.Scene scene)
    {
        var roots = scene.GetRootGameObjects();
        int errors = 0;
        if (!roots.SelectMany(root => root.GetComponentsInChildren<Camera>(true)).Any(camera => camera.isActiveAndEnabled))
        {
            Debug.LogError("Entry scene has no active camera.");
            errors++;
        }
        var editors = roots.SelectMany(root => root.GetComponentsInChildren<FurnitureEditController>(true)).ToArray();
        if (editors.Length == 0)
        {
            Debug.LogError("Entry scene has no furniture editor.");
            errors++;
        }
        foreach (var editor in editors)
        {
            var serialized = new SerializedObject(editor);
            foreach (string field in new[] { "roomCamera", "characterActions", "sceneFurnitureGroup", "saveButton" })
            {
                if (serialized.FindProperty(field)?.objectReferenceValue != null) continue;
                Debug.LogError("Required reference missing: " + editor.name + "." + field, editor);
                errors++;
            }
            string defaultId = serialized.FindProperty("defaultFurnitureModelId").stringValue;
            var catalog = serialized.FindProperty("furniturePrefabs");
            if (!Enumerable.Range(0, catalog.arraySize).Any(i =>
                catalog.GetArrayElementAtIndex(i).FindPropertyRelative("modelId").stringValue == defaultId))
            {
                Debug.LogError("The furniture added with N is not in the catalog: " + defaultId, editor);
                errors++;
            }
        }
        if (!roots.SelectMany(root => root.GetComponentsInChildren<CharacterActionController>(true)).Any())
        {
            Debug.LogError("Entry scene has no animated demo character.");
            errors++;
        }
        return errors;
    }

    private static int ValidateAnimations(CharacterActionController character)
    {
        var animator = character.GetComponentInChildren<Animator>(true);
        RuntimeAnimatorController runtime = animator != null ? animator.runtimeAnimatorController : null;
        while (runtime is AnimatorOverrideController overrides) runtime = overrides.runtimeAnimatorController;
        var controller = runtime as AnimatorController;
        if (controller == null) { Debug.LogError("Animator controller missing: " + character.name); return 1; }
        var states = new Dictionary<string, Motion>();
        foreach (var layer in controller.layers) CollectStates(layer.stateMachine, layer.name, states);
        var settings = character.AnimationSettings;
        var names = Enum.GetValues(typeof(CharacterAction)).Cast<CharacterAction>()
            .Where(action => action != CharacterAction.Gesturing)
            .Select(settings.StateName)
            .Concat(new[] { settings.sitDown, settings.standUp });
        int errors = 0;
        foreach (string name in names)
        {
            if (!string.IsNullOrWhiteSpace(name) && states.TryGetValue(name, out Motion motion) && motion != null) continue;
            Debug.LogError("Missing animator state or motion: " + name, character);
            errors++;
        }
        return errors;
    }

    private static void CollectStates(AnimatorStateMachine machine, string path, Dictionary<string, Motion> states)
    {
        foreach (var child in machine.states) states[path + "." + child.state.name] = child.state.motion;
        foreach (var child in machine.stateMachines) CollectStates(child.stateMachine, path + "." + child.stateMachine.name, states);
    }

    private static int ValidateGestureAndExpressionMaps()
    {
        int errors = 0;

        GestureTable gestureTable = Resources.Load<GestureTable>(GestureTable.ResourcePath);
        if (gestureTable == null)
        {
            Debug.LogError("Missing or unreadable GestureTable at Assets/Resources/" + GestureTable.ResourcePath + ".asset. Run Serene > Create Gesture Placeholders.");
            errors++;
        }
        else
        {
            AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(SereneGesturePlaceholders.AnimatorControllerPath);
            if (controller == null)
            {
                Debug.LogError("Animator controller missing: " + SereneGesturePlaceholders.AnimatorControllerPath);
                errors++;
            }
            else
            {
                var states = new Dictionary<string, Motion>(StringComparer.Ordinal);
                foreach (var layer in controller.layers) CollectStates(layer.stateMachine, layer.name, states);

                foreach (string requiredGesture in new[] { Gestures.Wave, Gestures.Nod, Gestures.Stretch, Gestures.Sleepy, Gestures.Think, Gestures.Surprise })
                {
                    if (!gestureTable.TryGetStateName(requiredGesture, out _))
                    {
                        Debug.LogError("GestureTable is missing required gesture entry: " + requiredGesture, gestureTable);
                        errors++;
                    }
                }

                if (gestureTable.Entries != null)
                {
                    foreach (GestureTable.Entry entry in gestureTable.Entries)
                    {
                        if (entry == null || string.IsNullOrWhiteSpace(entry.gestureName) || string.IsNullOrWhiteSpace(entry.stateName))
                        {
                            Debug.LogError("GestureTable contains an entry with an empty gestureName or stateName.", gestureTable);
                            errors++;
                            continue;
                        }
                        string trimmed = entry.stateName.Trim();
                        string fullPath = trimmed.IndexOf('.') >= 0 ? trimmed : "Base Layer." + trimmed;
                        if (!states.TryGetValue(fullPath, out Motion motion) || motion == null)
                        {
                            Debug.LogError($"GestureTable state '{fullPath}' (for '{entry.gestureName}') is missing or has no motion in {SereneGesturePlaceholders.AnimatorControllerPath}.", gestureTable);
                            errors++;
                        }
                    }
                }
            }
        }

        ExpressionMap expressionMap = Resources.Load<ExpressionMap>(ExpressionMap.ResourcePath);
        if (expressionMap == null)
        {
            Debug.LogError("Missing or unreadable ExpressionMap at Assets/Resources/" + ExpressionMap.ResourcePath + ".asset. Run Serene > Create Gesture Placeholders.");
            errors++;
        }
        else
        {
            string[] requiredExpressions =
            {
                Expressions.Neutral,
                Expressions.Happy,
                Expressions.Angry,
                Expressions.Sad,
                Expressions.Relaxed,
                Expressions.Surprised
            };
            foreach (string required in requiredExpressions)
            {
                if (!expressionMap.HasEntry(required))
                {
                    Debug.LogError("ExpressionMap is missing required expression entry: " + required, expressionMap);
                    errors++;
                }
            }
        }

        return errors;
    }

    private static int ValidateCharacterRoster()
    {
        CharacterRoster roster = Resources.Load<CharacterRoster>(CharacterRoster.ResourcePath);
        if (roster == null)
        {
            Debug.LogError("Missing or unreadable CharacterRoster at Assets/Resources/" + CharacterRoster.ResourcePath + ".asset. Run Serene > Create Character Roster.");
            return 1;
        }

        if (roster.Entries == null || roster.Entries.Count == 0)
        {
            Debug.LogError("CharacterRoster must contain at least one character entry.", roster);
            return 1;
        }

        int errors = 0;
        var seenModelIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < roster.Entries.Count; i++)
        {
            CharacterRoster.Entry entry = roster.Entries[i];
            if (entry == null)
            {
                Debug.LogError($"CharacterRoster entry [{i}] is null.", roster);
                errors++;
                continue;
            }

            string modelId = entry.modelId ?? string.Empty;
            if (!CharacterModelId.IsValid(modelId))
            {
                Debug.LogError($"CharacterRoster entry [{i}] has invalid modelId '{modelId}' (expected lowercase ASCII letters, digits and hyphens).", roster);
                errors++;
            }
            else if (!seenModelIds.Add(modelId))
            {
                Debug.LogError($"CharacterRoster contains duplicate modelId '{modelId}'.", roster);
                errors++;
            }

            if (entry.prefab == null)
            {
                Debug.LogError($"CharacterRoster entry '{modelId}' is missing a VRM prefab.", roster);
                errors++;
                continue;
            }

            Animator animator = entry.prefab.GetComponentInChildren<Animator>(true);
            bool isHumanoid = animator != null &&
                ((animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman) || animator.isHuman);
            if (!isHumanoid)
            {
                Debug.LogError($"CharacterRoster entry '{modelId}' prefab must have a Humanoid Animator.", entry.prefab);
                errors++;
            }

            if (entry.prefab.GetComponent<Vrm10Instance>() == null)
            {
                Debug.LogError($"CharacterRoster entry '{modelId}' prefab must have a Vrm10Instance on its root.", entry.prefab);
                errors++;
            }
        }

        return errors;
    }

    [MenuItem("Serene/Build Windows Renderer")]
    public static void BuildWindows()
    {
        Validate();
        string output = Path.GetFullPath(Path.Combine(Application.dataPath,
            "../../artifacts/renderer/" + RuntimeContract.ApplicationName + ".exe"));
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = output,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        });
        if (report.summary.result != BuildResult.Succeeded)
            throw new BuildFailedException("Renderer build failed: " + report.summary.result);
        Debug.Log("Renderer built: " + output);
    }
}
