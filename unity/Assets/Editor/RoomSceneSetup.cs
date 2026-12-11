using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Puts the classic room (RoomModelPrefabs) into the demo scene in place of the temporary Kenney room:
// the room shell at the world origin, the room furniture at the spec layout as the scene's initial furniture,
// the shark chair moved into a free corner, the character, the spawn point and the camera inside the room,
// and a ceiling light. Safe to run again: it finds what it made by name and replaces it.
//
//   Unity.exe -batchmode -nographics -quit -projectPath unity -executeMethod RoomSceneSetup.Apply -logFile <log>
public static class RoomSceneSetup
{
    private const string ShellName = "RoomShell";
    private const string LightName = "RoomCeilingLight";

    // Initial furniture: prefab, furniture id, room position (cm) and yaw (spec layout).
    private static readonly (string Prefab, string Id, float X, float Z, float Yaw)[] Furniture =
    {
        ("RoomDesk", "room-desk-01", 355f, 27.5f, 0f),
        ("RoomChair", "room-chair-01", 355.5f, 92.5f, 180f),
        ("RoomBookshelf", "room-bookshelf-01", 480f, 145f, 90f),
        ("RoomBed", "room-bed-01", 50f, 100f, 0f),
        ("RoomNightstand", "room-nightstand-01", 132.5f, 20f, 0f),
        ("RoomDresser", "room-dresser-01", 220f, 277.5f, 180f),
    };

    // Old temporary room objects (scene roots) that the new room replaces.
    private static readonly string[] OldRoots = { "Room", "Desk" };

    [MenuItem("Serene/Room Models/Put the Classic Room in the Demo Scene")]
    public static void Apply()
    {
        var scene = EditorSceneManager.OpenScene(SereneStartup.ScenePath, OpenSceneMode.Single);
        var roots = scene.GetRootGameObjects();
        GameObject Root(string name) => roots.FirstOrDefault(r => r != null && r.name == name);

        var controller = UnityEngine.Object.FindFirstObjectByType<FurnitureEditController>();
        var actions = UnityEngine.Object.FindFirstObjectByType<CharacterActionController>();
        if (controller == null || actions == null) throw new InvalidOperationException("scene has no furniture editor or character");
        var controllerSo = new SerializedObject(controller);
        var actionsSo = new SerializedObject(actions);

        // 1. Remove the temporary room, its desk and the Kenney furniture (the group object itself stays: the
        //    editor needs it, empty, as its scene furniture group).
        foreach (string name in OldRoots)
        {
            var old = Root(name);
            if (old != null) { UnityEngine.Object.DestroyImmediate(old); Debug.Log("ROOM_SCENE removed " + name); }
        }
        var group = (Transform)controllerSo.FindProperty("sceneFurnitureGroup").objectReferenceValue;
        if (group != null)
            foreach (Transform child in group.Cast<Transform>().ToArray())
            {
                Debug.Log("ROOM_SCENE removed scene furniture " + child.name);
                UnityEngine.Object.DestroyImmediate(child.gameObject);
            }
        foreach (string name in new[] { ShellName, LightName }.Concat(Furniture.Select(f => f.Prefab)))
        {
            var previous = Root(name);
            if (previous != null) UnityEngine.Object.DestroyImmediate(previous);
        }

        // 2. The room shell at the origin. Its floor and rug are what the character walks on.
        var shell = Instantiate(RoomModelPrefabs.ShellName, null, Vector3.zero, 0f);
        Transform floor = Deep(shell.transform, "Room_Floor");
        Transform rug = Deep(shell.transform, "Rug");
        actionsSo.FindProperty("roomGeometry").objectReferenceValue = shell.transform;
        var floors = actionsSo.FindProperty("walkableFloors");
        floors.arraySize = 2;
        floors.GetArrayElementAtIndex(0).objectReferenceValue = floor;
        floors.GetArrayElementAtIndex(1).objectReferenceValue = rug;

        // 3. Furniture at the layout, saved by the editor as the room's initial furniture.
        var placed = new List<EditableFurniture>();
        foreach (var (prefab, id, x, z, yaw) in Furniture)
        {
            var go = Instantiate(prefab, null, RoomModelPrefabs.RoomPoint(x, 0f, z), yaw);
            var item = go.GetComponent<EditableFurniture>();
            var itemSo = new SerializedObject(item);
            itemSo.FindProperty("furnitureId").stringValue = id;
            itemSo.ApplyModifiedPropertiesWithoutUndo();
            placed.Add(item);
        }
        // The shark chair stays (the team's furniture): the free corner between the dresser and the bookshelf.
        var shark = Root("SharkChair");
        if (shark != null)
        {
            shark.transform.SetPositionAndRotation(RoomModelPrefabs.RoomPoint(425f, 0f, 262f), Quaternion.Euler(0f, 210f, 0f));
            placed.Add(shark.GetComponent<EditableFurniture>());
        }
        var save = controllerSo.FindProperty("furnitureToSave");
        save.arraySize = placed.Count;
        for (int i = 0; i < placed.Count; i++) save.GetArrayElementAtIndex(i).objectReferenceValue = placed[i];
        controllerSo.FindProperty("restoreFurnitureId").stringValue = "room-desk-01";

        // 4. Catalog: the room furniture can be added again and restored from a saved layout by model id.
        var catalog = controllerSo.FindProperty("furniturePrefabs");
        var entries = RoomModelPrefabs.Items.Where(i => i.Editable).ToArray();
        catalog.arraySize = entries.Length;
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = catalog.GetArrayElementAtIndex(i);
            entry.FindPropertyRelative("modelId").stringValue = entries[i].ModelId;
            entry.FindPropertyRelative("prefab").objectReferenceValue =
                AssetDatabase.LoadAssetAtPath<EditableFurniture>(RoomModelPrefabs.PrefabPath(entries[i].Name));
        }

        // 5. Spawn point for added furniture: the open floor on the rug, in front of the dresser.
        var spawn = (Transform)controllerSo.FindProperty("furnitureSpawnPoint").objectReferenceValue;
        if (spawn != null) spawn.SetPositionAndRotation(RoomModelPrefabs.RoomPoint(250f, 0f, 190f), Quaternion.identity);

        controllerSo.ApplyModifiedPropertiesWithoutUndo();
        actionsSo.ApplyModifiedPropertiesWithoutUndo();

        // 6. The character stands on the rug, facing the camera side of the room.
        Transform character = actions.transform;
        character.SetPositionAndRotation(RoomModelPrefabs.RoomPoint(260f, 0f, 150f), Quaternion.Euler(0f, 160f, 0f));

        // 7. Camera in the corner by the door and the bookshelf, looking across the room toward the window and bed.
        var camera = (Camera)controllerSo.FindProperty("roomCamera").objectReferenceValue;
        if (camera != null)
        {
            camera.transform.position = RoomModelPrefabs.RoomPoint(440f, 175f, 285f);
            camera.transform.LookAt(RoomModelPrefabs.RoomPoint(200f, 70f, 60f));
            camera.nearClipPlane = 0.05f;
        }

        // 8. Light: the sun comes in through the window only (the walls and ceiling cast shadows), at a low angle
        //    so it lays a patch on the floor; a warm ceiling light and the ambient light fill the room.
        var sun = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None).FirstOrDefault(l => l.type == LightType.Directional);
        if (sun != null) sun.transform.rotation = Quaternion.Euler(32f, 200f, 0f);   // from the window side (+Z), slightly from the right
        var lamp = new GameObject(LightName).AddComponent<Light>();
        lamp.type = LightType.Point;
        lamp.color = new Color(1f, 0.9f, 0.78f);
        lamp.range = 7f;
        lamp.intensity = 3f;
        lamp.shadows = LightShadows.Soft;
        lamp.transform.position = RoomModelPrefabs.RoomPoint(250f, 245f, 150f);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log($"ROOM_SCENE_OK: {placed.Count} furniture, catalog {entries.Length} models, walkable floors {floor.name} + {rug.name}");
    }

    // Renders the demo scene from its camera to artifacts/room-check/scene-camera.png (needs graphics: no -nographics).
    public static void Preview()
    {
        EditorSceneManager.OpenScene(SereneStartup.ScenePath, OpenSceneMode.Single);
        var controller = UnityEngine.Object.FindFirstObjectByType<FurnitureEditController>();
        var camera = (Camera)new SerializedObject(controller).FindProperty("roomCamera").objectReferenceValue;
        bool async = ShaderUtil.allowAsyncCompilation;
        ShaderUtil.allowAsyncCompilation = false;
        var target = new RenderTexture(1600, 900, 24);
        camera.targetTexture = target;
        camera.Render();   // warm-up
        camera.Render();
        RenderTexture.active = target;
        var image = new Texture2D(1600, 900, TextureFormat.RGB24, false);
        image.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0);
        camera.targetTexture = null;
        RenderTexture.active = null;
        ShaderUtil.allowAsyncCompilation = async;
        string path = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "..", "artifacts", "room-check", "scene-camera.png"));
        System.IO.File.WriteAllBytes(path, image.EncodeToPNG());
        Debug.Log("ROOM_SCENE preview " + path);
    }

    private static GameObject Instantiate(string prefabName, Transform parent, Vector3 position, float yaw)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RoomModelPrefabs.PrefabPath(prefabName));
        if (prefab == null) throw new InvalidOperationException("missing prefab " + prefabName + ": run RoomModelPrefabs.Build first");
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
        return go;
    }

    private static Transform Deep(Transform root, string name) =>
        root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == name)
        ?? throw new InvalidOperationException("not found in the room: " + name);
}
