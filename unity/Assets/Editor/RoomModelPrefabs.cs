using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

// Copies the generated room GLBs (tools/room-models) into Assets/3Dmodels/Team/Room and builds furniture
// prefabs from them: EditableFurniture, a selection BoxCollider from the mesh bounds, and for the chair a
// FurnitureSeat that is approached from the front, or from a side when the front is blocked (a desk in front).
// The prefabs are not registered in the scene; add them to the furniture catalog when the room is adopted.
//
//   Unity.exe -batchmode -nographics -quit -projectPath unity -executeMethod RoomModelPrefabs.Build
//             -roomModels <dir with GLBs> -logFile <log>
public static class RoomModelPrefabs
{
    internal const string Folder = "Assets/3Dmodels/Team/Room";

    // Editable: the user can move it (EditableFurniture and a selection collider). The room shell, the window,
    // the door and the curtains are part of the room and stay where RoomShell puts them.
    internal static readonly (string Item, string Name, string ModelId, bool Editable)[] Items =
    {
        ("chair", "RoomChair", "room-chair", true),
        ("desk", "RoomDesk", "room-desk", true),
        ("bookshelf", "RoomBookshelf", "room-bookshelf", true),
        ("room", "RoomShellModel", "", false),
        ("window", "RoomWindow", "", false),
        ("door", "RoomDoor", "", false),
        ("curtain", "RoomCurtain", "", false),
        ("nightstand", "RoomNightstand", "room-nightstand", true),
        ("dresser", "RoomDresser", "room-dresser", true),
        ("bed", "RoomBed", "room-bed", true),
        ("clock", "RoomClock", "", false),
        ("painting", "RoomPainting", "", false),
        ("rug", "RoomRug", "", false),
        ("vase", "RoomVase", "", false),
        ("gramophone", "RoomGramophone", "", false),
        ("wall_shelf", "RoomWallShelf", "", false),
        ("ceiling_lamp", "RoomCeilingLamp", "", false),
    };

    // The gramophone stands in the bookshelf's display compartment (tools/room-models bookshelf.display_anchor:
    // bay centre x 22.6 cm, compartment floor 73.1 cm), so it moves with the bookshelf. It stood on the desk for a
    // while (designer feedback 2026-12-15); the user moved it back to the bookshelf the same day.
    internal static readonly Vector3 GramophoneInBookshelf = new Vector3(0.226f, 0.731f, 0f);
    // The jug with its flowers stands, at 60 %, on the dresser (top 80 cm) by the right wall, at the end toward the
    // back wall (local -X under yaw 90) and near the open front (-Z), so it shows at the back right of the camera's
    // view (user feedback 2026-12-16; it stood on the night table, out of view, before).
    internal static readonly Vector3 VaseOnDresser = new Vector3(-0.42f, 0.80f, -0.14f);
    internal const float VaseOnDresserScale = 0.6f;

    // Moving parts by GLB node name (tools/room-models puts each part's origin on its hinge or outer edge).
    // Unity local axes of the model: front = -Z, room side of the window and door = -Z.
    // Hinge angles: + turns a part's +X edge toward -Z (Quaternion.AngleAxis around +Y).
    internal static readonly (string Node, FurnitureMovingPart.MotionKind Kind, Vector3 Axis, float Amount, float Seconds, bool StartOpen, string Group)[] MovingParts =
    {
        ("Window_LeafLeft", FurnitureMovingPart.MotionKind.Hinge, Vector3.up, 90f, 1.2f, false, "window"),     // opens into the room
        ("Window_LeafRight", FurnitureMovingPart.MotionKind.Hinge, Vector3.up, -90f, 1.2f, false, "window"),
        ("Door_Leaf", FurnitureMovingPart.MotionKind.Hinge, Vector3.up, 90f, 1.4f, false, "door"),             // opens outward
        // Curtains: modelled closed; open = gathered to the window edge (OPEN_SCALE in curtain.py).
        ("Curtain_Left", FurnitureMovingPart.MotionKind.Gather, Vector3.right, CurtainOpenScale, 1.6f, true, "curtain"),
        ("Curtain_Right", FurnitureMovingPart.MotionKind.Gather, Vector3.right, CurtainOpenScale, 1.6f, true, "curtain"),
        ("Desk_HutchDoor", FurnitureMovingPart.MotionKind.Hinge, Vector3.up, 100f, 0.8f, false, "hutch"),   // only on a desk built with a hutch
        // Drawers slide out toward the front (-Z) by most of their depth; doors swing toward the front.
        ("Nightstand_Drawer0", FurnitureMovingPart.MotionKind.Slide, Vector3.back, 0.22f, 0.6f, false, ""),
        ("Nightstand_Drawer1", FurnitureMovingPart.MotionKind.Slide, Vector3.back, 0.22f, 0.6f, false, ""),
        ("Nightstand_Drawer2", FurnitureMovingPart.MotionKind.Slide, Vector3.back, 0.22f, 0.6f, false, ""),
        ("Dresser_DoorLeft", FurnitureMovingPart.MotionKind.Hinge, Vector3.up, 100f, 0.9f, false, "dresser"),
        ("Dresser_DoorRight", FurnitureMovingPart.MotionKind.Hinge, Vector3.up, -100f, 0.9f, false, "dresser"),
    };
    internal const float CurtainOpenScale = (80f - 115f / 2f) / 80f;

    // Room layout (spec, room cm: x to the right along the window wall, z toward the door wall) to the room
    // shell's local metres: the shell's origin is the floor centre, the window wall is +Z.
    internal static Vector3 RoomPoint(float xCm, float yCm, float zCm) => new Vector3((xCm - 250f) / 100f, yCm / 100f, (150f - zCm) / 100f);

    // Parts of RoomShell: model, room position (cm) and yaw (0 = the model's front faces the door, -Z).
    // The sketch layout (2026-12-13): the camera stands by the door wall and looks at the back wall (z = 0, the
    // old window wall) with the clock and the painting; the window and curtains are on the right wall (yaw 90:
    // the front faces -x), out of view. Designer feedback (2026-12-15): the wall shelf on the left wall became a
    // second window (yaw -90: the front faces +x), in view, without curtains. It comes last, so lookups by name
    // find the right wall's window first.
    internal static readonly (string Name, Vector3 RoomCm, float Yaw)[] ShellParts =
    {
        ("RoomShellModel", new Vector3(250f, 0f, 150f), 0f),
        ("RoomWindow", new Vector3(500f, 60f, WindowCentreZ), 90f),
        ("RoomCurtain", new Vector3(500f, 0f, WindowCentreZ), 90f),
        ("RoomDoor", new Vector3(342.5f, 0f, 300f), 180f),
        ("RoomClock", new Vector3(350f, 140f, 0f), 0f),        // back wall, bottom at 140
        ("RoomPainting", new Vector3(272f, 125f, 0f), 0f),     // back wall, centre at 150
        ("RoomRug", new Vector3(250f, 0f, 110f), 0f),
        ("RoomCeilingLamp", new Vector3(250f, 270f, 80f), 0f),
        ("RoomWindow", new Vector3(0f, 60f, LeftWindowCentreZ), -90f),
    };
    // Window opening on the right wall: room z 115-230 (tools/room-models/items/room.py WINDOW_OPENING).
    internal const float WindowCentreZ = 172.5f;
    // Window opening on the left wall: room z 12.5-127.5 (room.py LEFT_WINDOW_OPENING).
    internal const float LeftWindowCentreZ = 70f;
    internal const string ShellName = "RoomShell";

    // Chair seat (local, metres; front = -Z). Front approach: 0.42 m in front of the centre (chair half depth
    // 0.225 m + character radius 0.18 m + margin). Side approaches, tried only when the front is blocked:
    // 0.45 m to either side (half width 0.225 m + radius 0.18 m + margin).
    internal static readonly Vector3 ChairHips = new Vector3(0f, 0.40f, 0.03f);   // seat top 40 cm
    // Hips bone height above the seat: Mogana's hips bone is 17.5 cm above the underside of her body when
    // seated (Unity check 2026-12-10); 17 cm lets the body press into the seat by 0.5 cm instead of sinking.
    internal const float ChairHipsAboveSeat = 0.17f;
    internal static readonly Vector3 ChairFrontApproach = new Vector3(0f, 0f, -0.50f);
    internal static readonly Vector3[] ChairSideApproaches = { new Vector3(0.45f, 0f, 0f), new Vector3(-0.45f, 0f, 0f) };

    // Bed seat: on the -X long side, facing -X. In the sketch layout the bed stands along the left wall with its
    // head by the camera (yaw 180), so -X is the room side. The mattress top is 50 cm; the hips sit 20 cm in
    // from the mattress edge (x 0.445 m), a little toward the foot end, and 3 cm lower than on the chair because
    // the mattress gives. Approach: 0.25 m outside the edge.
    internal static readonly Vector3 BedHips = new Vector3(-0.25f, 0.50f, -0.20f);
    internal const float BedHipsAboveSeat = ChairHipsAboveSeat - 0.03f;
    internal static readonly Vector3 BedApproach = new Vector3(-0.75f, 0f, -0.20f);

    internal static string PrefabPath(string name) => $"{Folder}/{name}.prefab";

    public static void Build()
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "-roomModels");
        string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        Build(i >= 0 && i + 1 < args.Length ? args[i + 1] : Path.Combine(root, "artifacts", "room-models"));
    }

    [MenuItem("Serene/Room Models/Import GLBs and Build Prefabs")]
    public static void BuildFromMenu()
    {
        string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        Build(Path.Combine(root, "artifacts", "room-models"));
    }

    private static void Build(string source)
    {
        string folderOnDisk = Path.Combine(Path.GetDirectoryName(Application.dataPath), Folder);
        Directory.CreateDirectory(folderOnDisk);
        foreach (var (item, name, _, _) in Items)
        {
            string from = Path.Combine(source, item + ".glb");
            if (!File.Exists(from)) throw new FileNotFoundException("Build the models first (tools/room-models/build.py).", from);
            File.Copy(from, Path.Combine(folderOnDisk, name + ".glb"), true);
        }
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        foreach (var (item, name, modelId, editable) in Items)
        {
            string glb = $"{Folder}/{name}.glb";
            AssetDatabase.ImportAsset(glb, ImportAssetOptions.ForceUpdate);
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(glb);
            if (model == null) throw new InvalidOperationException("GLB did not import as a model: " + glb);

            var root = new GameObject(name);
            try
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(model, root.transform);
                instance.transform.localPosition = Vector3.zero;
                instance.transform.localRotation = Quaternion.identity;

                Bounds bounds = LocalBounds(root.transform);
                if (editable)
                {
                    var box = root.AddComponent<BoxCollider>();
                    box.center = bounds.center;
                    box.size = bounds.size;

                    var furniture = root.AddComponent<EditableFurniture>();
                    var so = new SerializedObject(furniture);
                    so.FindProperty("modelId").stringValue = modelId;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
                int moving = AddMovingParts(root.transform);

                if (item == "chair")
                {
                    var seat = new SerializedObject(root.AddComponent<FurnitureSeat>());
                    seat.FindProperty("localHipsPosition").vector3Value = ChairHips;
                    seat.FindProperty("localApproachPosition").vector3Value = ChairFrontApproach;
                    seat.FindProperty("localFacing").vector3Value = Vector3.back;
                    seat.FindProperty("approachDistance").floatValue = 0f;
                    seat.FindProperty("hipsHeightOffset").floatValue = ChairHipsAboveSeat;
                    var sides = seat.FindProperty("localSideApproaches");
                    sides.arraySize = ChairSideApproaches.Length;
                    for (int s = 0; s < ChairSideApproaches.Length; s++)
                        sides.GetArrayElementAtIndex(s).vector3Value = ChairSideApproaches[s];
                    seat.ApplyModifiedPropertiesWithoutUndo();
                }

                if (item == "clock")
                {
                    Transform Find(string n) => root.GetComponentsInChildren<Transform>(true).First(t => t.name == n);
                    root.AddComponent<FurnitureClock>().Configure(Find("Clock_HourHand"), Find("Clock_MinuteHand"), Find("Clock_Pendulum"));
                }
                if (item == "bookshelf") AddChildModel(root.transform, "RoomGramophone", "Gramophone", GramophoneInBookshelf, 1f);
                if (item == "dresser") AddChildModel(root.transform, "RoomVase", "Vase", VaseOnDresser, VaseOnDresserScale);
                if (item == "bed")
                {
                    var seat = new SerializedObject(root.AddComponent<FurnitureSeat>());
                    seat.FindProperty("localHipsPosition").vector3Value = BedHips;
                    seat.FindProperty("localApproachPosition").vector3Value = BedApproach;
                    seat.FindProperty("localFacing").vector3Value = Vector3.left;
                    seat.FindProperty("approachDistance").floatValue = 0f;
                    seat.FindProperty("hipsHeightOffset").floatValue = BedHipsAboveSeat;
                    seat.ApplyModifiedPropertiesWithoutUndo();
                }

                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath(name));
                Debug.Log($"ROOM_PREFAB {name}: size {bounds.size * 100f} cm, model id {(editable ? modelId : "(part of the room)")}, moving parts {moving}");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }
        BuildShell();
        AssetDatabase.SaveAssets();
        Debug.Log("ROOM_PREFAB_OK");
    }

    // Another item's GLB as a child of this prefab (it moves with it). The GLBs are all copied before any
    // prefab is built, so the order of Items does not matter.
    private static void AddChildModel(Transform parent, string glbName, string childName, Vector3 localPosition, float scale, float yaw = 0f)
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>($"{Folder}/{glbName}.glb");
        if (model == null) throw new InvalidOperationException(glbName + " GLB missing");
        var child = (GameObject)PrefabUtility.InstantiatePrefab(model, parent);
        child.name = childName;
        child.transform.localPosition = localPosition;
        child.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
        child.transform.localScale = Vector3.one * scale;
    }

    private static int AddMovingParts(Transform root)
    {
        int count = 0;
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            foreach (var p in MovingParts)
            {
                if (t.name != p.Node) continue;
                var part = t.gameObject.AddComponent<FurnitureMovingPart>();
                part.Configure(p.Kind, p.Axis, p.Amount, p.Seconds, p.StartOpen, p.Group);
                // A collider on the part, so a click on the leaf or curtain can find it later.
                var mesh = t.GetComponent<MeshFilter>();
                if (mesh != null && mesh.sharedMesh != null)
                {
                    var c = t.gameObject.AddComponent<BoxCollider>();
                    c.center = mesh.sharedMesh.bounds.center;
                    c.size = mesh.sharedMesh.bounds.size;
                }
                count++;
            }
        }
        return count;
    }

    // RoomShell: the room shell with its window, curtains and door at the spec layout, as one prefab.
    private static void BuildShell()
    {
        var root = new GameObject(ShellName);
        try
        {
            foreach (var (name, cm, yaw) in ShellParts)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath(name));
                if (prefab == null) throw new InvalidOperationException("missing prefab " + name);
                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);
                go.transform.localPosition = RoomPoint(cm.x, cm.y, cm.z);
                go.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
            }
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath(ShellName));
            Debug.Log($"ROOM_PREFAB {ShellName}: {ShellParts.Length} parts");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    private static Bounds LocalBounds(Transform root)
    {
        bool any = false;
        var bounds = new Bounds();
        foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null) continue;
            Bounds local = filter.sharedMesh.bounds;
            Matrix4x4 toRoot = root.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 p = toRoot.MultiplyPoint3x4(new Vector3(
                    (corner & 1) == 0 ? local.min.x : local.max.x,
                    (corner & 2) == 0 ? local.min.y : local.max.y,
                    (corner & 4) == 0 ? local.min.z : local.max.z));
                if (any) bounds.Encapsulate(p);
                else { bounds = new Bounds(p, Vector3.zero); any = true; }
            }
        }
        if (!any) throw new InvalidOperationException("model has no meshes: " + root.name);
        return bounds;
    }
}
