using System;
using System.IO;
using UnityEditor;
using UnityEngine;

// Copies the generated room GLBs (tools/room-models) into Assets/3Dmodels/Team/Room and builds furniture
// prefabs from them: EditableFurniture, a selection BoxCollider from the mesh bounds, and for the chair a
// FurnitureSeat that approaches from the side, so the chair still works when a desk stands in front of it.
// The prefabs are not registered in the scene; add them to the furniture catalog when the room is adopted.
//
//   Unity.exe -batchmode -nographics -quit -projectPath unity -executeMethod RoomModelPrefabs.Build
//             -roomModels <dir with GLBs> -logFile <log>
public static class RoomModelPrefabs
{
    internal const string Folder = "Assets/3Dmodels/Team/Room";

    internal static readonly (string Item, string Name, string ModelId)[] Items =
    {
        ("chair", "RoomChair", "room-chair"),
        ("desk", "RoomDesk", "room-desk"),
        ("bookshelf", "RoomBookshelf", "room-bookshelf"),
    };

    // Chair seat (local, metres; front = -Z). The approach point is beside the chair (+X side), outside the
    // chair (half width 0.225 m) plus the character radius (0.18 m), so a desk in front does not block it.
    internal static readonly Vector3 ChairHips = new Vector3(0f, 0.45f, 0.03f);
    internal static readonly Vector3 ChairSideApproach = new Vector3(0.45f, 0f, 0f);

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
        foreach (var (item, name, _) in Items)
        {
            string from = Path.Combine(source, item + ".glb");
            if (!File.Exists(from)) throw new FileNotFoundException("Build the models first (tools/room-models/build.py).", from);
            File.Copy(from, Path.Combine(folderOnDisk, name + ".glb"), true);
        }
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        foreach (var (item, name, modelId) in Items)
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
                var box = root.AddComponent<BoxCollider>();
                box.center = bounds.center;
                box.size = bounds.size;

                var furniture = root.AddComponent<EditableFurniture>();
                var so = new SerializedObject(furniture);
                so.FindProperty("modelId").stringValue = modelId;
                so.ApplyModifiedPropertiesWithoutUndo();

                if (item == "chair")
                {
                    var seat = new SerializedObject(root.AddComponent<FurnitureSeat>());
                    seat.FindProperty("localHipsPosition").vector3Value = ChairHips;
                    seat.FindProperty("localApproachPosition").vector3Value = ChairSideApproach;
                    seat.FindProperty("localFacing").vector3Value = Vector3.back;
                    seat.FindProperty("approachDistance").floatValue = 0f;
                    seat.ApplyModifiedPropertiesWithoutUndo();
                }

                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath(name));
                Debug.Log($"ROOM_PREFAB {name}: size {bounds.size * 100f} cm, model id {modelId}");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }
        AssetDatabase.SaveAssets();
        Debug.Log("ROOM_PREFAB_OK");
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
