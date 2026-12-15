using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// Edit-mode check of the room shell prefab (RoomModelPrefabs.Build first): puts RoomShell and the furniture
// prefabs at the spec layout in an empty scene, moves every FurnitureMovingPart closed / half / open,
// measures where the parts end up and renders views of each state.
//
//   Unity.exe -batchmode -quit -projectPath unity -executeMethod RoomShellCheck.Run
//             -roomCheckOut <dir> -logFile <log>
// (no -nographics: the check renders images)
public static class RoomShellCheck
{
    public static void Run()
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "-roomCheckOut");
        string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        string output = i >= 0 && i + 1 < args.Length ? args[i + 1] : Path.Combine(root, "artifacts", "room-check");
        int failures = Check(Path.Combine(output, "shell"));
        if (Application.isBatchMode) EditorApplication.Exit(failures == 0 ? 0 : 1);
    }

    [MenuItem("Serene/Room Models/Check Room Shell (moving parts)")]
    public static void RunFromMenu()
    {
        string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        Check(Path.Combine(root, "artifacts", "room-check", "shell"));
    }

    private static int Check(string output)
    {
        Directory.CreateDirectory(output);
        var failures = new List<string>();
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        var shellPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RoomModelPrefabs.PrefabPath(RoomModelPrefabs.ShellName));
        Require(shellPrefab != null, "RoomShell prefab missing: run RoomModelPrefabs.Build first");
        var shell = (GameObject)PrefabUtility.InstantiatePrefab(shellPrefab);
        foreach (var (name, _, x, z, yaw) in RoomSceneSetup.Furniture)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RoomModelPrefabs.PrefabPath(name));
            Require(prefab != null, "prefab missing: " + name);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, shell.transform);
            go.transform.localPosition = RoomModelPrefabs.RoomPoint(x, 0f, z);
            go.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
        }
        AddLights();

        // Compile every shader now: the first render otherwise draws with the placeholder shader.
        bool asyncShaders = ShaderUtil.allowAsyncCompilation;
        ShaderUtil.allowAsyncCompilation = false;
        Render(output, "warmup.png", Vector3.up, Vector3.forward);
        File.Delete(Path.Combine(output, "warmup.png"));

        var parts = shell.GetComponentsInChildren<FurnitureMovingPart>(true);
        Debug.Log($"ROOM_SHELL moving parts: {string.Join(", ", parts.Select(p => $"{p.name} ({p.Kind}, group {p.Group})"))}");
        // The desk in the sketch layout has no hutch, so no hutch door.
        // Two windows since 2026-12-15 (the left wall's shelf became a window); the right wall's comes first.
        Expect(parts.Length == 12, $"12 moving parts (window leaves x4, door, curtain x2, night table drawers x3, dresser doors x2), found {parts.Length}", failures);

        FurnitureMovingPart Part(string n) => parts.First(p => p.name == n);
        Bounds B(string n) => RendererBounds(Part(n).transform);

        // The window and its curtains, the night table and the dresser are measured in their own frame, so the
        // checks hold wherever the layout puts them. Window frame: x along the wall (0 = window centre, + = the
        // viewer's right when facing the window from the room), z = 0 at the wall's interior face, -z into the room.
        Transform windowFrame = Frame(shell.transform, "WindowFrame",
            RoomModelPrefabs.RoomPoint(500f, 0f, RoomModelPrefabs.WindowCentreZ), 90f);
        Transform nightstandFrame = Placed(shell.transform, "RoomNightstand");
        Transform dresserFrame = Placed(shell.transform, "RoomDresser");
        Bounds W(string n) => LocalBounds(Part(n).transform, windowFrame);
        const float windowHalf = 1.15f / 2f;

        Vector3 Room(float x, float y, float z) => RoomModelPrefabs.RoomPoint(x, y, z);
        var views = new (string Name, Vector3 From, Vector3 At)[]
        {
            ("window", Room(250f, 150f, 150f), Room(500f, 140f, RoomModelPrefabs.WindowCentreZ)),
            ("door", Room(230f, 150f, 70f), Room(342f, 100f, 300f)),
            ("desk", Room(180f, 140f, 90f), Room(180f, 80f, 220f)),
            ("bed", Room(240f, 160f, 150f), Room(50f, 50f, 220f)),
            ("dresser", Room(340f, 150f, 60f), Room(477f, 50f, 52f)),
        };

        foreach (var (label, openness) in new[] { ("closed", 0f), ("half", 0.5f), ("open", 1f) })
        {
            foreach (var p in parts) p.SetOpenImmediate(openness);
            Physics.SyncTransforms();
            foreach (var v in views) Render(output, $"{v.Name}-{label}.png", v.From, v.At);

            Bounds left = W("Curtain_Left"), right = W("Curtain_Right");
            Bounds leafL = W("Window_LeafLeft"), leafR = W("Window_LeafRight"), door = B("Door_Leaf");
            Debug.Log($"ROOM_SHELL {label}: curtains x {Cm(left.min.x)}..{Cm(left.max.x)} and {Cm(right.min.x)}..{Cm(right.max.x)} " +
                      $"(window {Cm(-windowHalf)}..{Cm(windowHalf)}, window frame); window leaves z {Cm(leafL.min.z)}..{Cm(leafL.max.z)} / " +
                      $"{Cm(leafR.min.z)}..{Cm(leafR.max.z)}; door leaf z {Cm(door.min.z)}..{Cm(door.max.z)} x {Cm(door.min.x)}..{Cm(door.max.x)}");
            if (openness == 0f)
            {
                Expect(Mathf.Abs(left.max.x) < 0.02f && Mathf.Abs(right.min.x) < 0.02f,
                       "closed curtains meet at the window centre", failures);
                Expect(leafL.max.z > -0.01f && leafR.max.z > -0.01f && leafL.min.z > -0.05f, "closed window leaves sit in the wall", failures);
                // The leaf sits 7.5-11.5 cm into the 12 cm wall; its lever handles stand 5.5 cm out of both faces.
                Expect(door.min.z > -1.70f && door.max.z < -1.50f, "closed door leaf sits in the door opening (levers stand out)", failures);
            }
            if (openness == 1f)
            {
                Expect(left.max.x <= -windowHalf + 0.01f && right.min.x >= windowHalf - 0.01f,
                       "open curtains clear the window opening", failures);
                Expect(leafL.min.z > -0.6f && leafR.min.z > -0.6f, "open window leaves stay within 60 cm of the wall", failures);
                Expect(!leafL.Intersects(left) && !leafR.Intersects(right), "open window leaves do not touch the open curtains", failures);
                // Drawers come out of the night table's front (its own -Z face, 20 cm from its centre).
                for (int k = 0; k < 3; k++)
                {
                    Bounds d = LocalBounds(Part($"Nightstand_Drawer{k}").transform, nightstandFrame);
                    Expect(d.min.z < -0.20f - 0.15f && d.max.z > -0.20f - 0.05f, $"night table drawer {k} slides out of the front (local z {Cm(d.min.z)}..{Cm(d.max.z)})", failures);
                }
                // Dresser doors swing out of its front (its own -Z face, 22.5 cm from its centre) and stay off the floor.
                Bounds dl = LocalBounds(Part("Dresser_DoorLeft").transform, dresserFrame);
                Bounds dr = LocalBounds(Part("Dresser_DoorRight").transform, dresserFrame);
                Expect(dl.min.z < -0.225f - 0.25f && dr.min.z < -0.225f - 0.25f && B("Dresser_DoorLeft").min.y > 0.05f,
                       "dresser doors swing open toward the room", failures);
                // Corridor behind the door: 12 cm wall, then 110 cm deep.
                Expect(door.max.z < -1.5f && door.min.z > -1.5f - 0.12f - 1.10f, "open door leaf swings outward into the corridor", failures);
            }
        }
        foreach (var p in parts) p.SetOpenImmediate(0f);

        // Clock: hands at 3:00 and 10:10, pendulum at both ends of its swing.
        var clock = shell.GetComponentInChildren<FurnitureClock>();
        Expect(clock != null, "the room has a running clock", failures);
        if (clock != null)
        {
            Transform hour = clock.transform.GetComponentsInChildren<Transform>().First(t => t.name == "Clock_HourHand");
            Transform minute = clock.transform.GetComponentsInChildren<Transform>().First(t => t.name == "Clock_MinuteHand");
            Transform bob = clock.transform.GetComponentsInChildren<Transform>().First(t => t.name == "Clock_Pendulum");
            Vector3 clockFace = RoomModelPrefabs.RoomPoint(350f, 198f, 0f);
            Vector3 viewer = RoomModelPrefabs.RoomPoint(350f, 170f, 120f);
            Vector3 right = Vector3.Cross(Vector3.up, (clockFace - viewer).normalized);   // the viewer's right
            clock.ShowTime(new DateTime(2026, 12, 11, 3, 0, 0), 0f);
            Vector3 hourTip = HandDirection(hour);
            Vector3 minuteTip = HandDirection(minute);
            Debug.Log($"ROOM_SHELL clock 3:00: hour hand toward the viewer's right {Vector3.Dot(hourTip, right):F2}, minute hand up {Vector3.Dot(minuteTip, Vector3.up):F2}");
            Expect(Vector3.Dot(hourTip, right) > 0.95f && Vector3.Dot(minuteTip, Vector3.up) > 0.95f, "clock at 3:00 shows the hour hand at 3 (clockwise) and the minute hand at 12", failures);
            Render(output, "clock-0300.png", viewer, clockFace);
            clock.ShowTime(new DateTime(2026, 12, 11, 10, 10, 0), 0.25f);   // a quarter period: the pendulum at one end
            Bounds swingA = RendererBounds(bob);
            Render(output, "clock-1010.png", viewer, clockFace);
            clock.ShowTime(new DateTime(2026, 12, 11, 10, 10, 0), 0.75f);
            Bounds swingB = RendererBounds(bob);
            float travel = Mathf.Abs(swingA.center.x - swingB.center.x);
            Debug.Log($"ROOM_SHELL clock pendulum: bob centre moves {travel * 100f:F1} cm side to side");
            Expect(travel > 0.03f, "the pendulum swings", failures);
            Bounds clockBox = RendererBounds(clock.transform.GetComponentsInChildren<Transform>().First(t => t.name == "Clock"));
            Expect(swingA.min.x > clockBox.min.x + 0.03f && swingA.max.x < clockBox.max.x - 0.03f &&
                   swingB.min.x > clockBox.min.x + 0.03f && swingB.max.x < clockBox.max.x - 0.03f, "the pendulum stays inside the case", failures);
        }

        // The jug with its flowers stands on the night table (top 60 cm).
        Transform vase = nightstandFrame.Find("Vase");
        Expect(vase != null && Mathf.Abs(RendererBounds(vase).min.y - 0.60f) < 0.01f, "the jug stands on the night table", failures);
        // The gramophone stands in the bookshelf's display compartment, inside the case.
        Transform shelf = Placed(shell.transform, "RoomBookshelf");
        Transform gramophone = shelf.Find("Gramophone");
        Expect(gramophone != null, "the bookshelf carries the gramophone", failures);
        if (gramophone != null)
        {
            Bounds g = LocalBounds(gramophone, shelf);
            Debug.Log($"ROOM_SHELL gramophone in the bookshelf: x {Cm(g.min.x)}..{Cm(g.max.x)}, y {Cm(g.min.y)}..{Cm(g.max.y)}, z {Cm(g.min.z)}..{Cm(g.max.z)}");
            Expect(Mathf.Abs(g.min.y - 0.731f) < 0.01f && g.max.y < 0.731f + 0.58f, "the gramophone stands in the display compartment and fits under its top", failures);
            Expect(g.min.x > 0.226f - 0.211f && g.max.x < 0.226f + 0.211f && g.min.z > -0.21f, "the gramophone stays between the uprights and inside the front", failures);
        }
        Render(output, "left-window.png", Room(250f, 150f, 120f), Room(0f, 140f, RoomModelPrefabs.LeftWindowCentreZ));
        Render(output, "desk.png", Room(180f, 140f, 300f), Room(180f, 80f, 212f));
        Render(output, "bookshelf-gramophone.png", Room(140f, 110f, 120f), Room(137f, 100f, 15f));
        Render(output, "bed-walls.png", Room(250f, 160f, 150f), Room(40f, 60f, 240f));
        Render(output, "painting.png", Room(272f, 150f, 150f), Room(272f, 150f, 0f));
        Render(output, "ceiling-lamp.png", Room(250f, 130f, 230f), Room(250f, 215f, 80f));
        Render(output, "room-wide.png", Room(150f, 112f, 292f), Room(160f, 75f, 0f));
        ShaderUtil.allowAsyncCompilation = asyncShaders;

        Debug.Log(failures.Count == 0 ? "ROOM_SHELL_OK" : "ROOM_SHELL_FAIL: " + string.Join("; ", failures));
        return failures.Count;
    }

    private static void AddLights()
    {
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.55f, 0.52f, 0.55f);
        var key = new GameObject("CheckLight").AddComponent<Light>();
        key.type = LightType.Point;
        key.range = 8f;
        key.intensity = 2.5f;
        key.transform.position = RoomModelPrefabs.RoomPoint(250f, 230f, 150f);
        var fill = new GameObject("CheckFill").AddComponent<Light>();
        fill.type = LightType.Point;
        fill.range = 6f;
        fill.intensity = 1.2f;
        fill.transform.position = RoomModelPrefabs.RoomPoint(330f, 180f, 240f);
    }

    private static Transform Frame(Transform parent, string name, Vector3 localPosition, float yaw)
    {
        var frame = new GameObject(name).transform;
        frame.SetParent(parent, false);
        frame.localPosition = localPosition;
        frame.localRotation = Quaternion.Euler(0f, yaw, 0f);
        return frame;
    }

    private static Transform Placed(Transform shell, string prefabName) =>
        shell.GetComponentsInChildren<Transform>().First(t => t.parent == shell && t.name.StartsWith(prefabName));

    // Renderer bounds of t, as an axis-aligned box in frame's local space (exact for the 90-degree turns used here).
    private static Bounds LocalBounds(Transform t, Transform frame)
    {
        bool any = false;
        var result = new Bounds();
        foreach (var r in t.GetComponentsInChildren<Renderer>())
        {
            Bounds b = r.bounds;
            for (int c = 0; c < 8; c++)
            {
                Vector3 p = frame.InverseTransformPoint(new Vector3(
                    (c & 1) == 0 ? b.min.x : b.max.x, (c & 2) == 0 ? b.min.y : b.max.y, (c & 4) == 0 ? b.min.z : b.max.z));
                if (any) result.Encapsulate(p);
                else { result = new Bounds(p, Vector3.zero); any = true; }
            }
        }
        return result;
    }

    // Direction from a hand's pivot to its tip (the hands are modelled pointing up, along local +Y).
    private static Vector3 HandDirection(Transform hand) => hand.TransformDirection(Vector3.up).normalized;

    private static Bounds RendererBounds(Transform t)
    {
        var renderers = t.GetComponentsInChildren<Renderer>();
        Bounds b = renderers[0].bounds;
        foreach (var r in renderers) b.Encapsulate(r.bounds);
        return b;
    }

    private static void Render(string output, string file, Vector3 from, Vector3 at)
    {
        var go = new GameObject("ShellCheckCamera");
        var cam = go.AddComponent<Camera>();
        cam.fieldOfView = 60f;
        cam.nearClipPlane = 0.05f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.62f, 0.75f, 0.86f);
        cam.transform.position = from;
        cam.transform.LookAt(at);
        var rt = new RenderTexture(960, 600, 24);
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
        UnityEngine.Object.DestroyImmediate(go);
        UnityEngine.Object.DestroyImmediate(rt);
        UnityEngine.Object.DestroyImmediate(tex);
    }

    private static string Cm(float metres) => $"{metres * 100f:F1}";

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Expect(bool condition, string message, List<string> failures)
    {
        Debug.Log((condition ? "ROOM_SHELL pass: " : "ROOM_SHELL FAIL: ") + message);
        if (!condition) failures.Add(message);
    }
}
