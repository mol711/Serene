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
    private static readonly (string Name, float X, float Z, float Yaw)[] Furniture =
    {
        ("RoomDesk", 355f, 27.5f, 0f),
        ("RoomChair", 355.5f, 92.5f, 180f),
        ("RoomBookshelf", 480f, 145f, 90f),
        ("RoomNightstand", 132.5f, 20f, 0f),
        ("RoomDresser", 220f, 277.5f, 180f),
        ("RoomBed", 50f, 100f, 0f),
    };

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
        foreach (var (name, x, z, yaw) in Furniture)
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
        Expect(parts.Length == 11, $"11 moving parts (window x2, door, curtain x2, desk hutch door, night table drawers x3, dresser doors x2), found {parts.Length}", failures);

        FurnitureMovingPart Part(string n) => parts.First(p => p.name == n);
        Bounds B(string n) => RendererBounds(Part(n).transform);

        // Room shell local metres: window wall interior face at z = +1.5, door wall interior face at z = -1.5.
        float windowLeftEdge = RoomModelPrefabs.RoomPoint(175f, 0f, 0f).x;
        float windowRightEdge = RoomModelPrefabs.RoomPoint(290f, 0f, 0f).x;
        float windowCentre = (windowLeftEdge + windowRightEdge) / 2f;

        var views = new (string Name, Vector3 From, Vector3 At)[]
        {
            ("window", RoomModelPrefabs.RoomPoint(150f, 150f, 260f), RoomModelPrefabs.RoomPoint(240f, 140f, 0f)),
            ("door", RoomModelPrefabs.RoomPoint(230f, 150f, 70f), RoomModelPrefabs.RoomPoint(342f, 100f, 300f)),
            ("desk", RoomModelPrefabs.RoomPoint(250f, 140f, 200f), RoomModelPrefabs.RoomPoint(355f, 90f, 10f)),
            ("bed", RoomModelPrefabs.RoomPoint(260f, 160f, 180f), RoomModelPrefabs.RoomPoint(90f, 50f, 40f)),
            ("dresser", RoomModelPrefabs.RoomPoint(240f, 150f, 120f), RoomModelPrefabs.RoomPoint(220f, 50f, 285f)),
        };

        foreach (var (label, openness) in new[] { ("closed", 0f), ("half", 0.5f), ("open", 1f) })
        {
            foreach (var p in parts) p.SetOpenImmediate(openness);
            Physics.SyncTransforms();
            foreach (var v in views) Render(output, $"{v.Name}-{label}.png", v.From, v.At);

            Bounds left = B("Curtain_Left"), right = B("Curtain_Right");
            Bounds leafL = B("Window_LeafLeft"), leafR = B("Window_LeafRight"), door = B("Door_Leaf");
            Debug.Log($"ROOM_SHELL {label}: curtains x {Cm(left.min.x)}..{Cm(left.max.x)} and {Cm(right.min.x)}..{Cm(right.max.x)} " +
                      $"(window {Cm(windowLeftEdge)}..{Cm(windowRightEdge)}); window leaves z {Cm(leafL.min.z)}..{Cm(leafL.max.z)} / " +
                      $"{Cm(leafR.min.z)}..{Cm(leafR.max.z)}; door leaf z {Cm(door.min.z)}..{Cm(door.max.z)} x {Cm(door.min.x)}..{Cm(door.max.x)}");
            if (openness == 0f)
            {
                Expect(Mathf.Abs(left.max.x - windowCentre) < 0.02f && Mathf.Abs(right.min.x - windowCentre) < 0.02f,
                       "closed curtains meet at the window centre", failures);
                Expect(leafL.max.z > 1.49f && leafR.max.z > 1.49f && leafL.min.z > 1.45f, "closed window leaves sit in the wall", failures);
                // The leaf sits 7.5-11.5 cm into the 12 cm wall; its lever handles stand 5.5 cm out of both faces.
                Expect(door.min.z > -1.70f && door.max.z < -1.50f, "closed door leaf sits in the door opening (levers stand out)", failures);
            }
            if (openness == 1f)
            {
                Expect(left.max.x <= windowLeftEdge + 0.01f && right.min.x >= windowRightEdge - 0.01f,
                       "open curtains clear the window opening", failures);
                Expect(leafL.min.z > 1.5f - 0.6f && leafR.min.z > 1.5f - 0.6f, "open window leaves stay within 60 cm of the wall", failures);
                Expect(!leafL.Intersects(left) && !leafR.Intersects(right), "open window leaves do not touch the open curtains", failures);
                // Drawers come out of the night table's front (room z 40 = shell z 1.10) and keep inside the room.
                for (int k = 0; k < 3; k++)
                {
                    Bounds d = B($"Nightstand_Drawer{k}");
                    Expect(d.min.z < 1.10f - 0.15f && d.max.z > 1.10f - 0.05f, $"night table drawer {k} slides out of the front (z {Cm(d.min.z)}..{Cm(d.max.z)})", failures);
                }
                // Dresser doors swing toward the room (its front is at room z 255 = shell z -1.05) and stay off the floor.
                Bounds dl = B("Dresser_DoorLeft"), dr = B("Dresser_DoorRight");
                Expect(dl.max.z > -1.05f + 0.25f && dr.max.z > -1.05f + 0.25f && dl.min.y > 0.05f, "dresser doors swing open toward the room", failures);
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
            Vector3 clockFace = RoomModelPrefabs.RoomPoint(435f, 198f, 0f);
            Vector3 viewer = RoomModelPrefabs.RoomPoint(435f, 170f, 120f);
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

        // The jug stands on the night table.
        var nightstand = shell.GetComponentsInChildren<Transform>().First(t => t.name.StartsWith("RoomNightstand"));
        Transform vase = nightstand.Find("Vase");
        Expect(vase != null && Mathf.Abs(RendererBounds(vase).min.y - 0.60f) < 0.01f, "the jug stands on the night table top", failures);
        Render(output, "nightstand-vase.png", RoomModelPrefabs.RoomPoint(170f, 120f, 110f), RoomModelPrefabs.RoomPoint(132f, 70f, 20f));
        Render(output, "painting.png", RoomModelPrefabs.RoomPoint(400f, 150f, 170f), RoomModelPrefabs.RoomPoint(430f, 150f, 300f));
        Render(output, "room-wide.png", RoomModelPrefabs.RoomPoint(470f, 200f, 280f), RoomModelPrefabs.RoomPoint(150f, 60f, 40f));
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
