using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Puts the classic room (RoomModelPrefabs) into the demo scene in place of the temporary Kenney room:
// the room shell at the world origin, the room furniture at the layout as the scene's initial furniture,
// the shark chair moved into a free corner, the character, the spawn point and the camera inside the room,
// and a ceiling light. Safe to run again: it finds what it made by name and replaces it.
//
// Layout: the designer's sketch (2026-12-13). The camera stands by the door wall, a little left of the room's
// middle, and looks straight at the back wall: the bookshelf, the painting and the clock on the back wall, a
// window on the left wall above the bed's foot, the bed along the left wall in the foreground, and the desk
// (with the gramophone and a stack of books) just in front of the camera with the chair on its far side, so
// Mogana sits facing the camera and works at the laptop. The right wall's window, the door (behind the camera),
// the dresser and the night table stay out of view. Designer feedback 2026-12-15: the left wall's shelf became the
// window, the gramophone moved from the bookshelf to the desk, and the character starts inside the camera's view.
// User feedback 2026-12-16: the camera moved 30 cm right (the desk's left edge at the frame's left edge) and the
// flowers moved from the night table to the dresser's back end, at the back right of the view.
//
public static class RoomSceneSetup
{
    private const string ShellName = "RoomShell";
    private const string LightName = "RoomCeilingLight";

    // Initial furniture: prefab, furniture id, room position (cm) and yaw. Yaw 0 = the model's front faces the
    // door wall (room +z); the chair's sitter faces its front, the desk's drawers are on its front.
    internal static readonly (string Prefab, string Id, float X, float Z, float Yaw)[] Furniture =
    {
        ("RoomDesk", "room-desk-01", 180f, 212.5f, 180f),         // drawers toward the chair (back wall side)
        ("RoomChair", "room-chair-01", 180.5f, 147.5f, 0f),       // sitter faces the desk and the camera
        ("RoomBookshelf", "room-bookshelf-01", 115f, 24f, 0f),       // back 4 cm off the back wall
        // Furniture by a wall keeps clear of the wall trim (skirting 3, chair rail 3.5, window sills 6 cm proud) so it
        // does not cut into the walls.
        ("RoomBed", "room-bed-01", 57f, 196f, 180f),              // head by the door wall, foot toward the back
        ("RoomNightstand", "room-nightstand-01", 132f, 276f, 180f),
        ("RoomDresser", "room-dresser-01", 473f, 54f, 90f),       // right wall, between the corner and the window
    };

    // Camera (room cm) and its vertical field of view.
    internal static readonly Vector3 CameraFrom = new Vector3(180f, 112f, 292f);   // 2026-12-16: 30 cm right, the desk's left edge at the frame's left edge
    internal static readonly Vector3 CameraAt = new Vector3(190f, 75f, 0f);
    internal const float CameraFieldOfView = 60f;
    // Where the character stands when the scene starts (room cm: x, z).
    internal static readonly Vector2 CharacterStart = new Vector2(260f, 115f);   // 2026-12-16: 25 cm left with the camera move, her head clear of the clock's pendulum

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
        // The shark chair stays (the team's furniture): the free corner by the door and the right wall, out of view.
        var shark = Root("SharkChair");
        if (shark != null)
        {
            shark.transform.SetPositionAndRotation(RoomModelPrefabs.RoomPoint(450f, 0f, 255f), Quaternion.Euler(0f, 210f, 0f));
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

        // 5. Spawn point for added furniture: the open floor on the rug, right of the chair.
        var spawn = (Transform)controllerSo.FindProperty("furnitureSpawnPoint").objectReferenceValue;
        if (spawn != null) spawn.SetPositionAndRotation(RoomModelPrefabs.RoomPoint(320f, 0f, 120f), Quaternion.identity);

        controllerSo.ApplyModifiedPropertiesWithoutUndo();
        actionsSo.ApplyModifiedPropertiesWithoutUndo();

        // 6. The character stands on the rug right of the desk, inside the camera's view (designer feedback
        //    2026-12-15: she stood at the right edge), turned a little toward the camera side of the room.
        Transform character = actions.transform;
        character.SetPositionAndRotation(RoomModelPrefabs.RoomPoint(CharacterStart.x, 0f, CharacterStart.y), Quaternion.Euler(0f, 200f, 0f));

        // 7. Camera by the door wall, looking straight at the back wall over the desk (the sketch's view).
        var camera = (Camera)controllerSo.FindProperty("roomCamera").objectReferenceValue;
        if (camera != null)
        {
            camera.transform.position = RoomModelPrefabs.RoomPoint(CameraFrom.x, CameraFrom.y, CameraFrom.z);
            camera.transform.LookAt(RoomModelPrefabs.RoomPoint(CameraAt.x, CameraAt.y, CameraAt.z));
            camera.fieldOfView = CameraFieldOfView;
            camera.nearClipPlane = 0.05f;
        }

        // 8. Light: the sun comes in through the window on the right wall only (the walls and ceiling cast
        //    shadows), at a low angle so it lays a patch on the floor; a warm light at the ceiling lamp and the
        //    ambient light fill the room.
        var sun = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None).FirstOrDefault(l => l.type == LightType.Directional);
        if (sun != null) sun.transform.rotation = Quaternion.Euler(30f, 255f, 0f);   // from the window side (+X), a little from the back
        var lamp = new GameObject(LightName).AddComponent<Light>();
        lamp.type = LightType.Point;
        lamp.color = new Color(1f, 0.9f, 0.78f);
        lamp.range = 7f;
        lamp.intensity = 3f;
        lamp.shadows = LightShadows.Soft;
        lamp.transform.position = RoomModelPrefabs.RoomPoint(250f, 205f, 80f);   // among the lamp's lanterns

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
