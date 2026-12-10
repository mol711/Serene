using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Play-mode check for the generated room models (tools/room-models).
// Uses the prefabs built by RoomModelPrefabs (chair with a side-approach seat), puts the desk in front of the
// chair as in the room layout, lets the character sit, and renders check images (seq-*.png: the sitting motion).
// The room shell is loaded from its GLB through the same runtime loader as the furniture import. Nothing is saved: no layout Save, no scene save.
//
// Command line (GUI editor, not -batchmode, because Play mode is needed):
//   Unity.exe -projectPath unity -executeMethod RoomModelCheck.Run -roomModels <dir with GLBs>
//             -roomCheckOut <output dir> [-roomCheckQuit] -logFile <log>
// Log lines start with ROOM_CHECK. The final line is ROOM_CHECK_OK or ROOM_CHECK_FAIL.
public static class RoomModelCheck
{
    private const string PendingKey = "Serene.RoomModelCheck.Pending";
    private const string ModelsKey = "Serene.RoomModelCheck.Models";
    private const string OutKey = "Serene.RoomModelCheck.Out";
    private const string QuitKey = "Serene.RoomModelCheck.Quit";
    private const string ResultKey = "Serene.RoomModelCheck.Result";
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    public static void Run()
    {
        string[] args = Environment.GetCommandLineArgs();
        string Arg(string name, string fallback)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }
        string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        Start(Arg("-roomModels", Path.Combine(root, "artifacts", "room-models")),
              Arg("-roomCheckOut", Path.Combine(root, "artifacts", "room-check")),
              Array.IndexOf(args, "-roomCheckQuit") >= 0);
    }

    [MenuItem("Serene/Check Room Models (Play)")]
    public static void RunFromMenu()
    {
        string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        Start(Path.Combine(root, "artifacts", "room-models"), Path.Combine(root, "artifacts", "room-check"), false);
    }

    private static void Start(string models, string output, bool quit)
    {
        SessionState.SetString(PendingKey, "1");
        SessionState.SetString(ModelsKey, models);
        SessionState.SetString(OutKey, output);
        SessionState.SetBool(QuitKey, quit);
        SessionState.SetInt(ResultKey, 1);
        if (EditorApplication.isPlaying)
        {
            Debug.LogWarning("ROOM_CHECK stop Play first; the check starts a fresh Play session.");
            return;
        }
        EditorSceneManager.OpenScene(SereneStartup.ScenePath, OpenSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    private static void Hook()
    {
        EditorApplication.playModeStateChanged += state =>
        {
            if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetString(PendingKey, "") == "1")
            {
                SessionState.EraseString(PendingKey);
                RunChecks();
            }
            else if (state == PlayModeStateChange.EnteredEditMode && SessionState.GetBool(QuitKey, false))
            {
                SessionState.SetBool(QuitKey, false);
                EditorApplication.Exit(SessionState.GetInt(ResultKey, 1));
            }
        };
    }

    private static async void RunChecks()
    {
        string models = SessionState.GetString(ModelsKey, "");
        string output = SessionState.GetString(OutKey, "");
        Directory.CreateDirectory(output);
        string stage = "startup";
        var failures = new List<string>();
        try
        {
            await Task.Delay(2000);
            var controller = UnityEngine.Object.FindFirstObjectByType<FurnitureEditController>();
            var actions = UnityEngine.Object.FindFirstObjectByType<CharacterActionController>();
            Require(controller != null && actions != null, "scene has no furniture editor or character");
            var active = (List<EditableFurniture>)Field(controller, "activeFurniture");
            var spawn = (Transform)Field(controller, "furnitureSpawnPoint");
            Require(spawn != null, "no furniture spawn point");

            stage = "load prefabs";
            // The chair, desk and bookshelf come from the prefabs built by RoomModelPrefabs (the chair prefab
            // carries the side-approach seat). The room shell is loaded from its GLB at run time.
            var chair = FromPrefab("RoomChair", "room-check-chair");
            var desk = FromPrefab("RoomDesk", "room-check-desk");
            var shelf = FromPrefab("RoomBookshelf", "room-check-bookshelf");
            foreach (var f in new[] { chair, desk, shelf })
            {
                var box = f.GetComponent<BoxCollider>();
                Debug.Log($"ROOM_CHECK size {f.name}: {Cm(box.size)} cm, renderers {f.GetComponentsInChildren<Renderer>(true).Length}");
            }
            Expect(Near(chair.GetComponent<BoxCollider>().size, new Vector3(0.45f, 0.851f, 0.45f), 0.01f), "chair size", failures);
            Expect(Near(desk.GetComponent<BoxCollider>().size.y, 1.099f, 0.01f), "desk height", failures);
            Expect(Near(shelf.GetComponent<BoxCollider>().size, new Vector3(1.90f, 2.40f, 0.40f), 0.01f), "bookshelf size", failures);

            stage = "front direction";
            // The desk hutch (the tall part) must be at the back (+Z) and the chair back rest at +Z.
            Expect(TallPartZ(chair) > 0.1f, $"chair back rest at +Z (got {TallPartZ(chair):F2})", failures);
            Expect(TallPartZ(desk) > 0.1f, $"desk hutch at +Z (got {TallPartZ(desk):F2})", failures);

            stage = "clear the test area";
            // The spawn point sits beside the scene's own desk and chair, which would block the side of the new
            // chair. Hide the scene furniture for this Play session only (nothing is saved).
            int hidden = 0;
            foreach (var other in active.ToArray())
            {
                other.gameObject.SetActive(false);
                active.Remove(other);
                hidden++;
            }
            Debug.Log($"ROOM_CHECK hid {hidden} scene furniture items for the check (Play session only)");

            stage = "place chair and desk";
            // Room layout: desk centre 65 cm in front of the chair centre, desk front facing the chair.
            chair.transform.SetPositionAndRotation(spawn.position, spawn.rotation);
            chair.gameObject.SetActive(true);
            desk.transform.SetPositionAndRotation(chair.transform.TransformPoint(new Vector3(0f, 0f, -0.65f)),
                chair.transform.rotation * Quaternion.Euler(0f, 180f, 0f));
            desk.gameObject.SetActive(true);
            active.Add(chair);
            active.Add(desk);
            var seat = chair.GetComponent<FurnitureSeat>();
            Require(seat != null, "chair prefab has no FurnitureSeat");
            Require(seat.TryGetPose(out _, out Vector3 approach, out _), "seat pose is invalid");
            Vector3 approachLocal = chair.transform.InverseTransformPoint(approach);
            Debug.Log($"ROOM_CHECK chair at {chair.transform.position}; approach point in chair space (cm): {Cm(approachLocal)}");
            await Task.Delay(300);
            var path = Method(actions, "TryFindPathFromStart");
            bool reachable = (bool)path.Invoke(actions, new object[] { approach, active, null });
            Expect(reachable, "with the desk in front, the side approach point is reachable", failures);
            Capture(output, "1-before-gameview.png");

            stage = "sit";
            Vector3 seatTop = chair.transform.TransformPoint(new Vector3(0f, 0.45f, 0f));
            Vector3 seqFrom = seatTop + chair.transform.TransformDirection(new Vector3(1.6f, 0.5f, -1.0f));
            Vector3 seqAt = seatTop + chair.transform.TransformDirection(new Vector3(0.2f, -0.1f, -0.1f));
            object sitting = Enum.Parse(typeof(CharacterAction), "Sitting");
            bool started = (bool)Method(actions, "TryStartChairAction").Invoke(actions,
                new object[] { chair, sitting, active, (Func<bool>)(() => false), null });
            Require(started, "TryStartChairAction refused (no path to the chair or seat pose invalid)");
            float waited = 0f, nextFrame = 0f;
            int frame = 0;
            while (!(bool)Property(actions, "IsSeatedIdle") && waited < 30f)
            {
                if (waited >= nextFrame && frame < 12)
                {
                    RenderView(output, $"seq-{frame:00}.png", seqFrom, seqAt);
                    frame++;
                    nextFrame += 0.4f;
                }
                await Task.Delay(100);
                waited += 0.1f;
            }
            Require((bool)Property(actions, "IsSeatedIdle"), "character did not reach seated idle in 30 s");
            await Task.Delay(800);
            RenderView(output, $"seq-{frame:00}.png", seqFrom, seqAt);
            var animator = actions.GetComponentInChildren<Animator>();
            Transform hips = animator != null ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
            if (hips != null)
            {
                Vector3 local = chair.transform.InverseTransformPoint(hips.position);
                Debug.Log($"ROOM_CHECK seated after {waited:F1} s. hips in chair space (cm): {Cm(local)}; seat top y 45");
                Expect(Mathf.Abs(local.x) < 0.08f && local.y > 0.45f && local.y < 0.70f && Mathf.Abs(local.z) < 0.15f,
                    "hips sit on the seat", failures);
                Vector3 facing = Vector3.ProjectOnPlane(animator.transform.forward, Vector3.up).normalized;
                float angle = Vector3.Angle(facing, chair.transform.TransformDirection(Vector3.back));
                Debug.Log($"ROOM_CHECK seated facing differs from chair front by {angle:F0} deg");
                Expect(angle < 20f, "character faces the chair front (the desk)", failures);
                Vector3 toDesk = chair.transform.InverseTransformPoint(desk.transform.position);
                Debug.Log($"ROOM_CHECK desk centre in chair space (cm): {Cm(toDesk)}");
            }
            Capture(output, "2-seated-gameview.png");
            RenderView(output, "3-seated-close.png", seatTop + chair.transform.TransformDirection(new Vector3(1.1f, 0.5f, -1.4f)), seatTop);
            RenderView(output, "4-seated-at-desk.png", seatTop + chair.transform.TransformDirection(new Vector3(1.3f, 0.6f, 0.9f)),
                seatTop + chair.transform.TransformDirection(new Vector3(0f, 0.2f, -0.4f)));

            stage = "room render";
            var room = await LoadRoot(Path.Combine(models, "room.glb"));
            Vector3 origin = new Vector3(60f, 0f, 0f);
            room.transform.position = origin;
            foreach (Transform child in room.GetComponentsInChildren<Transform>(true))
                if (child.name.StartsWith("Room_Ceiling")) child.gameObject.SetActive(false);
            Place(Clone(desk), origin, 355f, 27.5f, 0f);
            Place(Clone(chair), origin, 355.5f, 92.5f, 180f);
            Place(Clone(shelf), origin, 480f, 145f, 90f);
            var light = new GameObject("RoomCheckLight").AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 8f;
            light.intensity = 3f;
            light.transform.position = origin + new Vector3(0f, 2.4f, 0f);
            await Task.Delay(300);
            RenderView(output, "5-room-layout.png", origin + RoomPoint(430f, 285f, 1.7f), origin + RoomPoint(300f, 40f, 0.9f));
            RenderView(output, "6-room-wide.png", origin + RoomPoint(250f, 299f, 2.6f), origin + RoomPoint(250f, 0f, 0.8f), 70f);

            if (failures.Count == 0)
            {
                SessionState.SetInt(ResultKey, 0);
                Debug.Log("ROOM_CHECK_OK");
            }
            else
            {
                Debug.LogError("ROOM_CHECK_FAIL: " + string.Join("; ", failures));
            }
        }
        catch (Exception ex)
        {
            Debug.LogError("ROOM_CHECK_FAIL: " + stage + ": " + ex);
        }
        finally
        {
            await Task.Delay(500);
            if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
        }
    }

    // Room cm (x right along the window wall, z toward the door) -> Unity offset from the room origin (floor centre).
    private static Vector3 RoomPoint(float x, float z, float height) => new Vector3((x - 250f) / 100f, height, (150f - z) / 100f);

    private static void Place(EditableFurniture f, Vector3 origin, float x, float z, float yaw)
    {
        f.transform.SetPositionAndRotation(origin + RoomPoint(x, z, 0f), Quaternion.Euler(0f, yaw, 0f));
        f.gameObject.SetActive(true);
    }

    private static EditableFurniture Clone(EditableFurniture f)
    {
        var copy = UnityEngine.Object.Instantiate(f);
        foreach (var seat in copy.GetComponents<FurnitureSeat>()) UnityEngine.Object.Destroy(seat);
        return copy;
    }

    private static EditableFurniture FromPrefab(string name, string id)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<EditableFurniture>(RoomModelPrefabs.PrefabPath(name));
        Require(prefab != null, "missing prefab " + RoomModelPrefabs.PrefabPath(name) + " (run RoomModelPrefabs.Build)");
        var f = UnityEngine.Object.Instantiate(prefab);
        f.name = name;
        Method(f, "InitializeIdentity").Invoke(f, new object[] { id, prefab.ModelId });
        f.gameObject.SetActive(false);
        return f;
    }

    private static async Task<EditableFurniture> Load(string path, string id)
    {
        Require(File.Exists(path), "missing " + path);
        Type loader = typeof(EditableFurniture).Assembly.GetType("ImportedFurnitureLoader");
        var task = (Task<EditableFurniture>)loader.GetMethod("LoadAsync", Any)
            .Invoke(null, new object[] { path, id, id, (Func<bool>)(() => true) });
        var f = await task;
        f.name = Path.GetFileNameWithoutExtension(path);
        return f;
    }

    private static async Task<GameObject> LoadRoot(string path)
    {
        var f = await Load(path, "room-check-room");
        UnityEngine.Object.Destroy(f.GetComponent<BoxCollider>());
        f.gameObject.SetActive(true);
        return f.gameObject;
    }

    private static float TallPartZ(EditableFurniture f)
    {
        float top = float.MinValue, sum = 0f;
        int count = 0;
        var points = new List<Vector3>();
        foreach (var mf in f.GetComponentsInChildren<MeshFilter>(true))
        {
            Matrix4x4 m = f.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
            foreach (var v in mf.sharedMesh.vertices) points.Add(m.MultiplyPoint3x4(v));
        }
        foreach (var p in points) top = Mathf.Max(top, p.y);
        foreach (var p in points)
            if (p.y > top - 0.05f) { sum += p.z; count++; }
        return count > 0 ? sum / count : 0f;
    }

    private static void Capture(string output, string file)
    {
        ScreenCapture.CaptureScreenshot(Path.Combine(output, file));
        Debug.Log("ROOM_CHECK game view capture requested: " + file);
    }

    private static void RenderView(string output, string file, Vector3 from, Vector3 at, float fov = 50f)
    {
        var go = new GameObject("RoomCheckCamera");
        var cam = go.AddComponent<Camera>();
        cam.fieldOfView = fov;
        cam.nearClipPlane = 0.05f;
        cam.transform.position = from;
        cam.transform.LookAt(at);
        var rt = new RenderTexture(1280, 800, 24);
        cam.targetTexture = rt;
        cam.Render();
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        tex.Apply();
        RenderTexture.active = previous;
        File.WriteAllBytes(Path.Combine(output, file), tex.EncodeToPNG());
        cam.targetTexture = null;
        UnityEngine.Object.Destroy(go);
        UnityEngine.Object.Destroy(rt);
        UnityEngine.Object.Destroy(tex);
        Debug.Log("ROOM_CHECK rendered " + file);
    }

    private static object Field(object target, string name) => target.GetType().GetField(name, Any).GetValue(target);
    private static void SetField(object target, string name, object value) => target.GetType().GetField(name, Any).SetValue(target, value);
    private static object Property(object target, string name) => target.GetType().GetProperty(name, Any).GetValue(target);
    private static MethodInfo Method(object target, string name) => target.GetType().GetMethod(name, Any);
    private static string Cm(Vector3 v) => $"({v.x * 100f:F1}, {v.y * 100f:F1}, {v.z * 100f:F1})";
    private static bool Near(float a, float b, float tolerance) => Mathf.Abs(a - b) <= tolerance;
    private static bool Near(Vector3 a, Vector3 b, float tolerance) => Near(a.x, b.x, tolerance) && Near(a.y, b.y, tolerance) && Near(a.z, b.z, tolerance);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Expect(bool condition, string message, List<string> failures)
    {
        Debug.Log((condition ? "ROOM_CHECK pass: " : "ROOM_CHECK FAIL: ") + message);
        if (!condition) failures.Add(message);
    }
}
