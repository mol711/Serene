using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Serene.Shared;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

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
        errors += ValidateMessageContract();
        if (errors != 0) throw new BuildFailedException("Validation errors: " + errors);
        Debug.Log("SERENE_VALIDATION_OK: scene references and configured animation states checked.");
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
            foreach (string field in new[] { "roomCamera", "characterActions", "sceneFurnitureGroup", "saveButton", "defaultFurniturePrefab" })
            {
                if (serialized.FindProperty(field)?.objectReferenceValue != null) continue;
                Debug.LogError("Required reference missing: " + editor.name + "." + field, editor);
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
        var names = Enum.GetValues(typeof(CharacterAction)).Cast<CharacterAction>().Select(settings.StateName)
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
