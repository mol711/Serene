using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Edit-mode checks use temporary objects/files only; no user layout or scene is saved.
public static class SereneRegressionChecks
{
    private static readonly Assembly Runtime = typeof(EditableFurniture).Assembly;
    private static readonly BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private static readonly BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    [MenuItem("Serene/Run Play Editing Checks")]
    public static async void RunPlayChecks()
    {
        if (!EditorApplication.isPlaying)
        {
            Debug.LogWarning("Start a fresh Play session before running editing checks. The checks stop Play when finished.");
            return;
        }
        Keyboard keyboard = Keyboard.current;
        var controller = UnityEngine.Object.FindFirstObjectByType<FurnitureEditController>();
        string stage = "startup";
        try
        {
            Require(controller != null && controller.isActiveAndEnabled, "Furniture editor is not active.");
            await Task.Delay(300);
            Require(!(bool)Get("isLoadingLayout") && !(bool)Get("layoutLoadFailed"), "Layout initialization failed.");
            Require(!(bool)Get("isEditMode"), "Run this check from a fresh Play session.");
            Require(keyboard != null, "No keyboard is available.");
            EditorApplication.ExecuteMenuItem("Window/General/Game");
            stage = "E key enables editing";
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.E));
            await Task.Delay(300);
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            await Task.Delay(100);
            Require((bool)Get("isEditMode"), "E did not enable editing.");
            var furniture = (System.Collections.IList)Get("activeFurniture");
            int count = furniture.Count;
            stage = "add furniture";
            Require(controller.TryAddPrefabFurniture("shark-chair") && furniture.Count == count + 1, "Add failed.");
            var added = (EditableFurniture)Get("selectedFurniture");
            stage = "duplicate furniture";
            Invoke("DuplicateFurniture");
            await Task.Delay(100);
            var duplicate = (EditableFurniture)Get("selectedFurniture");
            Require(furniture.Count == count + 2 && duplicate != added && duplicate.FurnitureId != added.FurnitureId, "Duplicate failed.");
            stage = "delete and undo";
            Invoke("RemoveSelectedFurniture");
            Require(furniture.Count == count + 1, "Delete failed.");
            object history = Get("editHistory");
            bool History(string action) => (bool)history.GetType().GetMethod(action).Invoke(history, null);
            Require(History("Undo") && furniture.Count == count + 2, "Undo delete failed.");
            Require(History("Undo") && furniture.Count == count + 1, "Undo duplicate failed.");
            Require(History("Undo") && furniture.Count == count, "Undo add failed.");
            stage = "redo";
            Require(History("Redo") && furniture.Count == count + 1, "Redo add failed.");
            Debug.Log("SERENE_PLAY_CHECKS_OK: keyboard, add, duplicate, delete/undo, redo (5 workflows).");
        }
        catch (Exception ex) { Debug.LogError("SERENE_PLAY_CHECKS_FAIL: " + stage + ": " + ex); }
        finally
        {
            if (keyboard != null) InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
        }

        object Get(string name) => typeof(FurnitureEditController).GetField(name, Instance).GetValue(controller);
        void Invoke(string name) => typeof(FurnitureEditController).GetMethod(name, Instance).Invoke(controller, null);
    }

    [MenuItem("Serene/Run Regression Checks")]
    public static void Run()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play mode first.");
        int passed = 0;
        var failures = new List<string>();
        Check("same-name scene furniture gets unique stable IDs", TestSceneIds);
        Check("legacy layout rejects invalid transforms before restoring", TestLegacyLayout);
        Check("legacy position-only layout remains readable", TestPositionOnlyLayout);
        Check("current layout with deleted furniture round trips", TestCurrentLayout);
        Check("layout cannot both place and delete the same ID", TestConflictingLayout);
        Debug.Log($"SERENE_REGRESSION_RESULT: {passed}/{passed + failures.Count} passed");
        if (failures.Count > 0) throw new InvalidOperationException(string.Join("; ", failures));

        void Check(string name, Action test)
        {
            try { test(); passed++; Debug.Log("SERENE_TEST_PASS: " + name); }
            catch (Exception ex)
            {
                Exception cause = ex is TargetInvocationException wrapped ? wrapped.InnerException : ex;
                failures.Add(name + ": " + cause.Message);
                Debug.LogError("SERENE_TEST_FAIL: " + name + ": " + cause);
            }
        }
    }

    private static void TestSceneIds()
    {
        var root = new GameObject("Regression furniture");
        try
        {
            for (int i = 0; i < 2; i++)
            {
                GameObject child = GameObject.CreatePrimitive(PrimitiveType.Cube);
                child.name = "Chair";
                child.transform.SetParent(root.transform, false);
            }
            var furniture = new List<EditableFurniture>();
            MethodInfo register = Runtime.GetType("SceneFurnitureRegistry").GetMethod("Register", Static);
            register.Invoke(null, new object[] { root.transform, furniture, "sample-" });
            Require(furniture.Count == 2 && furniture[0].FurnitureId != furniture[1].FurnitureId,
                "Two chairs received the same ID; saving this room fails.");
            string first = furniture[0].FurnitureId;
            register.Invoke(null, new object[] { root.transform, furniture, "sample-" });
            Require(furniture.Count == 2 && furniture[0].FurnitureId == first, "Registration changed existing IDs.");
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    private static void TestLegacyLayout() => WithFile(path =>
    {
        File.WriteAllText(path, "{\"version\":3,\"items\":[{\"id\":\"chair\",\"position\":{},\"localRotation\":{\"w\":1},\"localScale\":{\"x\":-1,\"y\":1,\"z\":1}}]}");
        bool rejected = false;
        try { Load(path); }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException) { rejected = true; }
        Require(rejected, "Invalid scale in version 3 was accepted.");
    });

    private static void TestPositionOnlyLayout() => WithFile(path =>
    {
        File.WriteAllText(path, "{\"version\":1,\"id\":\"chair\",\"position\":{\"x\":1,\"y\":2,\"z\":3}}");
        object layout = Load(path);
        var items = (Array)layout.GetType().GetField("items").GetValue(layout);
        Require(items.Length == 1, "Version 1 placement was lost.");
        object item = items.GetValue(0);
        var position = (Vector3)item.GetType().GetField("position").GetValue(item);
        Require(position == new Vector3(1, 2, 3), "Version 1 position changed.");
    });

    private static object Load(string path) => Runtime.GetType("RoomLayoutStore").GetMethod("Load", Static).Invoke(null, new object[] { path });

    private static void TestCurrentLayout() => WithFile(path =>
    {
        File.WriteAllText(path, "{\"version\":10,\"items\":[{\"id\":\"chair\",\"modelId\":\"shark-chair\",\"position\":{\"x\":1},\"localRotation\":{\"w\":1},\"localScale\":{\"x\":1,\"y\":1,\"z\":1}}],\"removedInitialIds\":[\"desk-01\"]}");
        object layout = Load(path);
        Runtime.GetType("RoomLayoutStore").GetMethod("Save", Static).Invoke(null, new object[] { path, layout });
        object restored = Load(path);
        var items = (Array)restored.GetType().GetField("items").GetValue(restored);
        var removed = (string[])restored.GetType().GetField("removedInitialIds").GetValue(restored);
        Require(items.Length == 1 && removed.Length == 1 && removed[0] == "desk-01", "Saved room changed on reload.");
        Require(File.Exists(path + ".bak"), "Previous layout was not backed up.");
    });

    private static void TestConflictingLayout() => WithFile(path =>
    {
        File.WriteAllText(path, "{\"version\":10,\"items\":[{\"id\":\"chair\",\"localRotation\":{\"w\":1},\"localScale\":{\"x\":1,\"y\":1,\"z\":1}}],\"removedInitialIds\":[\"chair\"]}");
        bool rejected = false;
        try { Load(path); }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException) { rejected = true; }
        Require(rejected, "Contradictory deleted furniture was accepted.");
    });

    private static void WithFile(Action<string> action)
    {
        string path = Path.Combine(Application.temporaryCachePath, "serene-check-" + Guid.NewGuid().ToString("N") + ".json");
        try { action(path); }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
