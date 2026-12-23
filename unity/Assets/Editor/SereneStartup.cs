using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// UserSettings and Library are deliberately excluded from the shared project.
// Restore the entry scene only when Unity has opened its untouched empty scene.
public static class SereneStartup
{
    internal const string ScenePath = "Assets/Scenes/Phase0Renderer.unity";
    private const string SessionKey = "Serene.StartupChecked";

    [InitializeOnLoadMethod]
    private static void Initialize()
    {
        if (!Application.isBatchMode && !AssetDatabase.IsAssetImportWorkerProcess())
            EditorApplication.delayCall += OpenInitialScene;
    }

    private static void OpenInitialScene()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            EditorApplication.delayCall += OpenInitialScene;
            return;
        }
        if (SessionState.GetBool(SessionKey, false) || EditorApplication.isPlayingOrWillChangePlaymode) return;
        SessionState.SetBool(SessionKey, true);
        if (!EnsureModelImports()) return;
        Scene scene = SceneManager.GetActiveScene();
        if (SceneManager.sceneCount != 1 || !string.IsNullOrEmpty(scene.path) || scene.isDirty) return;
        // A new default scene contains at most a camera and a light. Do not replace
        // a deliberately constructed unsaved scene, even if its dirty flag is clear.
        foreach (GameObject root in scene.GetRootGameObjects())
            if (root.GetComponent<Camera>() == null && root.GetComponent<Light>() == null) return;
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        Debug.Log("Serene: demo scene opened. Press Play, click the Game view, then press E to edit furniture.");
    }

    // UniVRM/UniGLTF use Shader.Find during import. On a clean project their
    // first import can run before shader registration and leave a DefaultAsset.
    // Retry only failed model assets after the initial import has completed.
    [MenuItem("Serene/Repair Failed Model Imports", priority = 1)]
    public static void RepairModelImports() => EnsureModelImports();

    internal static bool EnsureModelImports()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return false;
        string[] failed = AssetDatabase.GetAllAssetPaths()
            .Where(path => path.StartsWith("Assets/", StringComparison.Ordinal) &&
                (path.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) &&
                AssetDatabase.LoadAssetAtPath<GameObject>(path) == null).ToArray();
        if (failed.Length == 0) return true;

        foreach (string path in new[] {
            "Packages/com.unity.render-pipelines.universal/Shaders/Lit.shader",
            "Packages/com.unity.render-pipelines.universal/Shaders/Unlit.shader",
            "Packages/com.vrmc.vrm/MToon10/Shaders/vrmc_materials_mtoon.shader",
            "Packages/com.vrmc.vrm/MToon10/Shaders/vrmc_materials_mtoon_urp.shader" })
            AssetDatabase.LoadAssetAtPath<Shader>(path);

        bool success = true;
        foreach (string path in failed)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) != null)
                Debug.Log("SERENE_MODEL_IMPORT_REPAIRED: " + path);
            else
            {
                Debug.LogError("Model import failed: " + path + ". Check the asset's import error in the Inspector.");
                success = false;
            }
        }
        return success;
    }

    [MenuItem("Serene/Open Demo Scene", priority = 0)]
    public static void OpenDemoScene()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
        {
            if (!EnsureModelImports()) return;
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }
    }
}
