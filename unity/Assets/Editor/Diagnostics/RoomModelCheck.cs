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
// Uses the prefabs built by RoomModelPrefabs. Scenario "front": a chair alone, the character must sit from the
// front. Scenario "side": a chair with the desk in front (room layout), the character must stand up and sit
// from a side. Measures slide and body-to-seat gap, and renders <scenario>-seq-*.png of the sitting motion.
// The room shell is loaded from its GLB through the same runtime loader as the furniture import. Nothing is saved: no layout Save, no scene save.
//
// Command line (GUI editor, not -batchmode, because Play mode is needed):
//   Unity.exe -projectPath unity -executeMethod RoomModelCheck.Run -roomModels <dir with GLBs>
//             -roomCheckOut <output dir> [-roomCheckQuit] [-roomCheckVideo] -logFile <log>
// -roomCheckVideo also writes every frame of each sit + stand at a fixed 30 frames per game second to
// <output dir>/video/<scenario>/f0000.png (Time.captureFramerate), to be joined into a video with ffmpeg.
// -roomCheckFps N runs at a fixed N frames per game second without the video (frame-rate checks).
// Log lines start with ROOM_CHECK. The final line is ROOM_CHECK_OK or ROOM_CHECK_FAIL.
public static class RoomModelCheck
{
    private const string PendingKey = "Serene.RoomModelCheck.Pending";
    private const string ModelsKey = "Serene.RoomModelCheck.Models";
    private const string OutKey = "Serene.RoomModelCheck.Out";
    private const string QuitKey = "Serene.RoomModelCheck.Quit";
    private const string ResultKey = "Serene.RoomModelCheck.Result";
    private const string VideoKey = "Serene.RoomModelCheck.Video";
    private const int VideoFps = 30;
    // -roomCheckFps N: fixed game time per frame (1/N s) without the video, to check other frame rates.
    private const string FpsKey = "Serene.RoomModelCheck.Fps";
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
        SessionState.SetBool(VideoKey, Array.IndexOf(args, "-roomCheckVideo") >= 0);
        SessionState.SetInt(FpsKey, int.TryParse(Arg("-roomCheckFps", "0"), out int fps) ? fps : 0);
    }

    [MenuItem("Serene/Check Room Models (Play)")]
    public static void RunFromMenu()
    {
        string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        Start(Path.Combine(root, "artifacts", "room-models"), Path.Combine(root, "artifacts", "room-check"), false);
        SessionState.SetBool(VideoKey, false);
        SessionState.SetInt(FpsKey, 0);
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
        // Video: every player frame is 1/30 s of game time, however long the frame takes to render and save.
        if (SessionState.GetBool(VideoKey, false)) Time.captureFramerate = VideoFps;
        else if (SessionState.GetInt(FpsKey, 0) > 0) Time.captureFramerate = SessionState.GetInt(FpsKey, 0);
        if (Time.captureFramerate > 0) Debug.Log($"ROOM_CHECK fixed frame rate {Time.captureFramerate} fps (game time)");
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
            // No hutch since the sketch layout: the quill in its pot is the tallest thing on the desk (108 cm).
            Expect(Near(desk.GetComponent<BoxCollider>().size.y, 1.08f, 0.01f), "desk height", failures);
            Expect(Near(shelf.GetComponent<BoxCollider>().size, new Vector3(1.90f, 2.40f, 0.40f), 0.01f), "bookshelf size", failures);

            stage = "front direction";
            // The chair back rest must be at the back (+Z), and so must the quill (the tallest thing on the desk,
            // standing at its back right, away from the sitter).
            Expect(TallPartZ(chair) > 0.1f, $"chair back rest at +Z (got {TallPartZ(chair):F2})", failures);
            Expect(TallPartZ(desk) > 0.1f, $"desk quill at +Z (got {TallPartZ(desk):F2})", failures);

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

            stage = "front: chair alone";
            // Scenario 1: nothing in front of the chair, so the character must use the front approach.
            // Put the chairs on the floor the character stands on (the spawn point is a little below it).
            float floorY = actions.transform.position.y;
            Vector3 OnFloor(Vector3 p) => new Vector3(p.x, floorY, p.z);
            chair.transform.SetPositionAndRotation(OnFloor(spawn.position), spawn.rotation);
            chair.gameObject.SetActive(true);
            active.Add(chair);
            await Task.Delay(300);
            var frontVideo = Recorder.Start(output, "front", chair, new Vector3(1.4f, 1.0f, -2.0f));
            await SitAndMeasure("front", chair, null, actions, active, output, 0, failures);

            stage = "side: desk in front";
            // Scenario 2: a second chair with the desk 65 cm in front of it (room layout). The front approach is
            // under the desk, so the character must stand up from chair 1 and take a side approach.
            await StandUpFor("front", chair, actions, false, output, failures);
            await frontVideo.Stop();
            var chair2 = FromPrefab("RoomChair", "room-check-chair-2");
            chair2.gameObject.SetActive(true);
            desk.gameObject.SetActive(true);
            active.Add(chair2);
            active.Add(desk);
            bool placed = false;
            var seat2 = chair2.GetComponent<FurnitureSeat>();
            foreach (var offset in new[] { new Vector3(1.4f, 0f, 0f), new Vector3(-1.4f, 0f, 0f), new Vector3(0f, 0f, -1.6f),
                                           new Vector3(1.4f, 0f, -1.4f), new Vector3(-1.4f, 0f, -1.4f) })
            {
                chair2.transform.SetPositionAndRotation(OnFloor(spawn.TransformPoint(offset)), spawn.rotation);
                desk.transform.SetPositionAndRotation(chair2.transform.TransformPoint(new Vector3(0f, 0f, -0.65f)),
                    chair2.transform.rotation * Quaternion.Euler(0f, 180f, 0f));
                Physics.SyncTransforms();
                await Task.Delay(100);
                // The scenario expects the right side (approach 1), so the place must leave it reachable (next to a
                // wall, the character would rightly take the left side instead).
                placed = seat2.TryGetApproach(1, out Vector3 side) &&
                         (bool)Method(actions, "TryFindPathFromStart").Invoke(actions, new object[] { side, active, null });
                if (placed)
                {
                    Debug.Log($"ROOM_CHECK side scenario: chair 2 at spawn offset {offset} (m)");
                    break;
                }
            }
            Require(placed, "found no free place for the chair + desk scenario");
            var sideVideo = Recorder.Start(output, "side", chair2, new Vector3(2.0f, 1.0f, 0.4f));
            await SitAndMeasure("side", chair2, desk, actions, active, output, 1, failures);

            stage = "left: desk in front, right side blocked";
            // Scenario 3: the same chair with the bookshelf against its right side, so only the left side is free.
            await StandUpFor("side", chair2, actions, true, output, failures);
            await sideVideo.Stop();
            // The character stood up on the right side, where the shelf goes: move it behind the chair first.
            actions.transform.position = chair2.transform.TransformPoint(new Vector3(0f, 0f, 0.9f));
            shelf.gameObject.SetActive(true);
            shelf.transform.SetPositionAndRotation(chair2.transform.TransformPoint(new Vector3(0.65f, 0f, 0f)),
                chair2.transform.rotation * Quaternion.Euler(0f, 90f, 0f));
            active.Add(shelf);
            Physics.SyncTransforms();
            await Task.Delay(300);
            var leftVideo = Recorder.Start(output, "left", chair2, new Vector3(-2.0f, 1.0f, 0.4f));
            await SitAndMeasure("left", chair2, desk, actions, active, output, 2, failures);
            await StandUpFor("left", chair2, actions, true, output, failures);
            await leftVideo.Stop();

            stage = "bed: sit on the long side";
            // Scenario 4: the bed alone. The character sits on the +X long side, facing away from the bed.
            foreach (var f in new[] { chair, chair2, desk, shelf })
            {
                f.gameObject.SetActive(false);
                active.Remove(f);
            }
            var bed = FromPrefab("RoomBed", "room-check-bed");
            bed.gameObject.SetActive(true);
            active.Add(bed);
            var bedSeat = bed.GetComponent<FurnitureSeat>();
            bool bedPlaced = false;
            foreach (var offset in new[] { new Vector3(-1.0f, 0f, 0f), new Vector3(1.0f, 0f, 0f), new Vector3(0f, 0f, -1.5f),
                                           new Vector3(-1.5f, 0f, -1.0f), new Vector3(1.5f, 0f, -1.0f) })
            {
                bed.transform.SetPositionAndRotation(OnFloor(spawn.TransformPoint(offset)), spawn.rotation);
                Physics.SyncTransforms();
                await Task.Delay(100);
                bedPlaced = bedSeat.TryGetApproach(0, out Vector3 bedFront) &&
                            (bool)Method(actions, "TryFindPathFromStart").Invoke(actions, new object[] { bedFront, active, null });
                if (bedPlaced)
                {
                    Debug.Log($"ROOM_CHECK bed scenario: bed at spawn offset {offset} (m)");
                    break;
                }
            }
            Require(bedPlaced, "found no free place for the bed scenario");
            var bedVideo = Recorder.Start(output, "bed", bed, new Vector3(2.0f, 1.2f, -1.2f));
            await SitAndMeasure("bed", bed, null, actions, active, output, 0, failures);
            await StandUpFor("bed", bed, actions, false, output, failures);
            await bedVideo.Stop();

            stage = "room render";
            var room = await LoadRoot(Path.Combine(models, "room.glb"));
            Vector3 origin = new Vector3(60f, 0f, 0f);
            room.transform.position = origin;
            foreach (Transform child in room.GetComponentsInChildren<Transform>(true))
                if (child.name.StartsWith("Room_Ceiling")) child.gameObject.SetActive(false);
            foreach (var (prefab, _, x, z, yaw) in RoomSceneSetup.Furniture)
            {
                if (prefab == "RoomDesk") Place(Clone(desk), origin, x, z, yaw);
                if (prefab == "RoomChair") Place(Clone(chair), origin, x, z, yaw);
                if (prefab == "RoomBookshelf") Place(Clone(shelf), origin, x, z, yaw);
            }
            var light = new GameObject("RoomCheckLight").AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 8f;
            light.intensity = 3f;
            light.transform.position = origin + new Vector3(0f, 2.4f, 0f);
            await Task.Delay(300);
            RenderView(output, "5-room-layout.png", origin + RoomPoint(150f, 292f, 1.12f), origin + RoomPoint(160f, 0f, 0.75f));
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
            Time.captureFramerate = 0;
            await Task.Delay(500);
            if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
        }
    }

    // How far a foot travels over the floor while it is planted (ankle within 1 cm of its floor height),
    // summed over samples, for the frames where the body keeps one facing (within 3 degrees of `facing`): the
    // visible slide. A lifted foot (a step) and turning on the seat move the feet on purpose and are left out.
    // How far a planted foot gets from the spot where it was put down (the visible slide). A foot counts as
    // planted when its ankle is within 1 cm of the floor height, the body faces within 3 degrees of `facing`,
    // and SeatedFootIK is not stepping that foot. The path length (every wobble added up) is logged too, but it
    // grows with the number of samples, so it is not the pass/fail measure.
    // Reads the feet in LateUpdate, after the animation and the foot IK of the frame: reading them from the
    // check's async code can fall between moving the character and animating it, which looks like the feet
    // lagging one frame behind.
    private sealed class FootProbe : MonoBehaviour
    {
        public Animator Animator;
        public readonly Vector3[] Feet = new Vector3[2];
        public readonly Vector3[] Pins = new Vector3[2];
        public string Mode = "None";
        public int StepFoot = -1;
        // Since the last Take(): was the foot ever the stepping foot, and how high did it get. The check samples
        // every 0.1 s and renders images in between, so a whole step can fit between two samples; without this
        // a foot lifted and put down elsewhere would look like a planted foot that slid.
        private readonly bool[] steppedSince = new bool[2];
        private readonly float[] highestSince = { float.MinValue, float.MinValue };
        // How far the body turned (degrees, summed over frames) since the last TakeTurn(): feet move on purpose
        // while she turns on the seat, and a sample can land just before the turn ends.
        private float turnedSince;
        private float lastYaw = float.NaN;

        public (bool Stepped, float Highest) Take(int i)
        {
            var r = (steppedSince[i], highestSince[i]);
            steppedSince[i] = false;
            highestSince[i] = float.MinValue;
            return r;
        }

        public float TakeTurn()
        {
            float r = turnedSince;
            turnedSince = 0f;
            return r;
        }

        private void LateUpdate()
        {
            if (Animator == null) return;
            Feet[0] = Animator.GetBoneTransform(HumanBodyBones.LeftFoot).position;
            Feet[1] = Animator.GetBoneTransform(HumanBodyBones.RightFoot).position;
            var ik = Animator.GetComponent<SeatedFootIK>();
            Mode = ik != null ? Field(ik, "mode").ToString() : "None";
            StepFoot = Mode == "Stepping" ? (int)Field(ik, "stepFoot") : -1;
            if (ik != null) ((Vector3[])Field(ik, "pin")).CopyTo(Pins, 0);
            float yaw = Animator.transform.eulerAngles.y;
            if (!float.IsNaN(lastYaw)) turnedSince += Mathf.Abs(Mathf.DeltaAngle(lastYaw, yaw));
            lastYaw = yaw;
            for (int i = 0; i < 2; i++)
            {
                if (StepFoot == i) steppedSince[i] = true;
                highestSince[i] = Mathf.Max(highestSince[i], Feet[i].y);
            }
        }

        public static FootProbe For(Animator animator)
        {
            var probe = animator.GetComponent<FootProbe>();
            if (probe == null) { probe = animator.gameObject.AddComponent<FootProbe>(); probe.Animator = animator; }
            return probe;
        }
    }

    private sealed class FootSkate
    {
        private readonly Vector3?[] anchor = new Vector3?[2];
        private readonly Vector3?[] previous = new Vector3?[2];
        private readonly float[] away = new float[2];
        private readonly float[] path = new float[2];
        private float ikMiss;
        public float Max => Mathf.Max(away[0], away[1]);
        public float Path => Mathf.Max(path[0], path[1]);
        public int Samples { get; private set; }
        public string Trace { get; private set; } = "";
        public string IkMiss { get; private set; } = "IK miss 0.0 cm";

        public void Sample(Animator animator, float floorY, float angle, float facing)
        {
            var probe = FootProbe.For(animator);
            string mode = probe.Mode;
            int stepping = probe.StepFoot;
            bool turned = probe.TakeTurn() > 1f;
            for (int i = 0; i < 2; i++)
            {
                Vector3 foot = probe.Feet[i];
                if (foot == Vector3.zero) continue;   // the probe has not run yet
                float ankle = i == 0 ? animator.leftFeetBottomHeight : animator.rightFeetBottomHeight;
                var (stepped, highest) = probe.Take(i);
                bool planted = foot.y < floorY + ankle + 0.01f && Mathf.Abs(angle - facing) <= 3f && stepping != i;
                // Lifted or stepped at any frame since the last sample: a new placement, not a slide.
                // Turning on the seat since the last sample: the feet are being turned with her, not slid.
                if (planted && (stepped || turned || highest >= floorY + ankle + 0.01f)) anchor[i] = previous[i] = null;
                if (!planted) { anchor[i] = previous[i] = null; continue; }
                if (!anchor[i].HasValue) anchor[i] = foot;
                away[i] = Mathf.Max(away[i], Vector3.ProjectOnPlane(foot - anchor[i].Value, Vector3.up).magnitude);
                if (previous[i].HasValue) path[i] += Vector3.ProjectOnPlane(foot - previous[i].Value, Vector3.up).magnitude;
                previous[i] = foot;
                if (mode == "Pinned")
                {
                    Vector3 target = probe.Pins[i];
                    float miss = Vector3.ProjectOnPlane(foot - target, Vector3.up).magnitude;
                    if (miss > ikMiss) { ikMiss = miss; IkMiss = $"IK miss {miss * 100f:F1} cm"; }
                }
            }
            Trace += $" {Max * 100f:F1}";
            Samples++;
        }
    }

    // Writes one frame per player frame while running (only with -roomCheckVideo). With Time.captureFramerate
    // set, each frame is 1/30 s of game time however long rendering takes, so the frames play back at real speed.
    private sealed class Recorder
    {
        private bool running = true;
        private Task loop = Task.CompletedTask;

        public static Recorder Start(string output, string label, EditableFurniture chair, Vector3 cameraLocal)
        {
            var recorder = new Recorder();
            if (!SessionState.GetBool(VideoKey, false)) return recorder;
            string dir = Path.Combine(output, "video", label);
            Directory.CreateDirectory(dir);
            foreach (string old in Directory.GetFiles(dir, "f*.png")) File.Delete(old);
            Vector3 from = chair.transform.TransformPoint(cameraLocal);
            Vector3 at = chair.transform.TransformPoint(new Vector3(0f, 0.6f, -0.15f));
            recorder.loop = recorder.Run(dir, from, at);
            return recorder;
        }

        public async Task Stop()
        {
            running = false;
            await loop;
        }

        private async Task Run(string dir, Vector3 from, Vector3 at)
        {
            var go = new GameObject("RoomCheckVideoCamera");
            var cam = go.AddComponent<Camera>();
            cam.fieldOfView = 45f;
            cam.nearClipPlane = 0.05f;
            cam.transform.position = from;
            cam.transform.LookAt(at);
            var rt = new RenderTexture(960, 600, 24);
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            cam.targetTexture = rt;
            int frame = 0;
            while (running && frame < VideoFps * 60)
            {
                cam.Render();
                RenderTexture previous = RenderTexture.active;
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                RenderTexture.active = previous;
                File.WriteAllBytes(Path.Combine(dir, $"f{frame++:0000}.png"), tex.EncodeToPNG());
                await Task.Yield();   // the next player frame
            }
            cam.targetTexture = null;
            UnityEngine.Object.Destroy(go);
            UnityEngine.Object.Destroy(rt);
            UnityEngine.Object.Destroy(tex);
            Debug.Log($"ROOM_CHECK video: {frame} frames ({frame / (float)VideoFps:F1} s) in {dir}");
        }
    }

    // A user sit request is ignored while seated, so stand up first (as the user would).
    // Also records the standing-up motion (<label>-up-*.png) and checks the facing: from a side seat the body
    // first turns its back to the seat, so it ends facing away from the chair; from the front it stays facing front.
    // The seat's own frame: origin on the floor under the seat's hips position, local -Z = the way the seated
    // character faces (FurnitureSeat.localFacing). For the room chair this is the chair's own frame (3 cm back);
    // for the bed it faces the bed's long side.
    private readonly struct SeatFrame
    {
        private readonly Vector3 origin;
        private readonly Quaternion rotation;
        public readonly float Top;

        private SeatFrame(Vector3 origin, Quaternion rotation, float top)
        {
            this.origin = origin;
            this.rotation = rotation;
            Top = top;
        }

        public static SeatFrame Of(EditableFurniture furniture)
        {
            var seat = furniture.GetComponent<FurnitureSeat>();
            Vector3 hips = (Vector3)Field(seat, "localHipsPosition");
            Vector3 facing = furniture.transform.TransformDirection((Vector3)Field(seat, "localFacing"));
            facing = Vector3.ProjectOnPlane(facing, Vector3.up).normalized;
            return new SeatFrame(furniture.transform.TransformPoint(new Vector3(hips.x, 0f, hips.z)),
                Quaternion.LookRotation(-facing, Vector3.up), hips.y);
        }

        public Vector3 Point(Vector3 local) => origin + rotation * local;
        public Vector3 Dir(Vector3 local) => rotation * local;
        public Vector3 Local(Vector3 world) => Quaternion.Inverse(rotation) * (world - origin);
    }

    private static async Task StandUpFor(string label, EditableFurniture chair, CharacterActionController actions,
        bool fromSide, string output, List<string> failures)
    {
        var seatFrame = SeatFrame.Of(chair);
        Transform body = actions.GetComponentInChildren<Animator>().transform;
        Vector3 chairFront = seatFrame.Dir(Vector3.back);
        Vector3 seatTop = seatFrame.Point(new Vector3(0f, seatFrame.Top, 0f));
        Vector3 from = seatTop + seatFrame.Dir(new Vector3(1.6f, 0.5f, -1.0f));
        Vector3 at = seatTop + seatFrame.Dir(new Vector3(0.2f, -0.1f, -0.1f));
        Vector3 stand = (Vector3)Field(actions, "standPosition");
        float maxAngle = 0f;
        int frame = 0;
        Animator bodyAnimator = actions.GetComponentInChildren<Animator>();
        var upSkate = new FootSkate();
        float upFacing = fromSide ? 86f : 0f;   // the facing after the turn on the seat (see the sit-down log)
        actions.TrySetAction((CharacterAction)Enum.Parse(typeof(CharacterAction), "Idle"));
        float t = 0f;
        for (; t < 10f && ((bool)Field(actions, "seated") || (bool)Field(actions, "standingUp")); t += 0.1f)
        {
            float a = Vector3.Angle(Vector3.ProjectOnPlane(body.forward, Vector3.up), chairFront);
            maxAngle = Mathf.Max(maxAngle, a);
            upSkate.Sample(bodyAnimator, ((Vector3)Field(actions, "standPosition")).y, a, upFacing);
            if (frame < 10 && Mathf.Abs(t / 0.3f - Mathf.Round(t / 0.3f)) < 0.17f)
                RenderView(output, $"{label}-up-{frame++:00}.png", from, at);
            await Task.Delay(100);
        }
        await Task.Delay(500);
        RenderView(output, $"{label}-up-{frame:00}.png", from, at);
        float endAngle = Vector3.Angle(Vector3.ProjectOnPlane(body.forward, Vector3.up), chairFront);
        float offStand = Vector3.ProjectOnPlane(actions.transform.position - stand, Vector3.up).magnitude;
        Debug.Log($"ROOM_CHECK {label} stand-up: took {t:F1} s; body vs chair front largest {maxAngle:F0} deg, " +
                  $"at the end {endAngle:F0} deg; {offStand * 100f:F1} cm from the stand point");
        Expect(fromSide ? endAngle > 60f : endAngle < 20f,
            $"{label} stand-up: {(fromSide ? "turned to the side before standing" : "stood facing the front")} ({endAngle:F0} deg)", failures);
        Expect(offStand < 0.05f, $"{label} stand-up: back at the stand point", failures);
        Debug.Log($"ROOM_CHECK {label} stand-up: planted feet got at most {upSkate.Max * 100f:F1} cm from where they were put down, stepping out and standing up " +
                  $"({upSkate.Samples} samples, turning on the seat left out); per sample cm:{upSkate.Trace}");
        Expect(upSkate.Max < 0.02f, $"{label} stand-up: feet do not slide ({upSkate.Max * 100f:F1} cm)", failures);
    }

    // Lets the character sit on `chair`, records the sitting motion (seq images), and measures:
    // which approach was used, the sideways/forward slide while sitting, the gap between body and seat.
    private static async Task SitAndMeasure(string label, EditableFurniture chair, EditableFurniture desk,
        CharacterActionController actions, List<EditableFurniture> active, string output, int expectedApproach,
        List<string> failures)
    {
        var seatFrame = SeatFrame.Of(chair);
        float Seat = seatFrame.Top;   // the seat's localHipsPosition.y: seat top
        Vector3 seatTop = seatFrame.Point(new Vector3(0f, Seat, 0f));
        Vector3 seqFrom = seatTop + seatFrame.Dir(new Vector3(1.6f, 0.5f, -1.0f));
        Vector3 seqAt = seatTop + seatFrame.Dir(new Vector3(0.2f, -0.1f, -0.1f));
        object sitting = Enum.Parse(typeof(CharacterAction), "Sitting");
        bool started = (bool)Method(actions, "TryStartChairAction").Invoke(actions,
            new object[] { chair, sitting, active, (Func<bool>)(() => false), null });
        Require(started, label + ": TryStartChairAction refused (no reachable approach or invalid seat)");
        int index = (int)Property(actions, "LastSeatApproachIndex");
        float waited = 0f, nextFrame = 0f;
        int frame = 0;
        bool sawSeated = false;
        float firstAngle = float.NaN, maxAngle = 0f;
        Animator bodyAnimator = actions.GetComponentInChildren<Animator>();
        Transform body = bodyAnimator.transform;
        var sitSkate = new FootSkate();
        // The floor the character stood on when sitting down started (standPosition is set then).
        float FloorY() => ((Vector3)Field(actions, "standPosition")).y;
        Vector3 chairFront = seatFrame.Dir(Vector3.back);
        while (waited < 40f)
        {
            bool onThisChair = (string)Property(actions, "SeatFurnitureId") == chair.FurnitureId;
            if (onThisChair)
            {
                // Yaw between the body and the chair front while sitting down: 0 = facing the front.
                float a = Vector3.Angle(Vector3.ProjectOnPlane(body.forward, Vector3.up), chairFront);
                if (float.IsNaN(firstAngle)) firstAngle = a;
                maxAngle = Mathf.Max(maxAngle, a);
                sitSkate.Sample(bodyAnimator, FloorY(), a, firstAngle);
            }
            if (onThisChair && (bool)Property(actions, "IsSettledOnSeat")) { sawSeated = true; break; }
            if (onThisChair && waited >= nextFrame && frame < 14)
            {
                RenderView(output, $"{label}-seq-{frame:00}.png", seqFrom, seqAt);
                frame++;
                nextFrame = waited + 0.3f;
            }
            await Task.Delay(100);
            waited += 0.1f;
        }
        Require(sawSeated, label + ": character did not reach seated idle on the chair in 40 s");
        if (index < 0) index = (int)Property(actions, "LastSeatApproachIndex");
        // Keep sampling through the feet stepping in (about 0.6 s) after seated idle starts.
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(100);
            sitSkate.Sample(bodyAnimator, FloorY(),
                Vector3.Angle(Vector3.ProjectOnPlane(body.forward, Vector3.up), chairFront), 0f);
        }
        RenderView(output, $"{label}-seq-{frame:00}.png", seqFrom, seqAt);
        RenderView(output, $"{label}-seated.png", seatTop + seatFrame.Dir(new Vector3(1.1f, 0.5f, -1.4f)), seatTop);
        if (desk != null)
            RenderView(output, $"{label}-seated-at-desk.png", seatTop + seatFrame.Dir(new Vector3(1.3f, 0.6f, 0.9f)),
                seatTop + seatFrame.Dir(new Vector3(0f, 0.2f, -0.4f)));

        Debug.Log($"ROOM_CHECK {label}: seated after {waited:F1} s using approach {index} (0 = front, 1 = right, 2 = left)");
        Expect(index == expectedApproach, $"{label}: approach {expectedApproach} was used (got {index})", failures);
        Debug.Log($"ROOM_CHECK {label}: body vs chair front when sitting down started {firstAngle:F0} deg, " +
                  $"largest {maxAngle:F0} deg (90 = back to the seat from a side, 0 = facing the front)");
        Debug.Log($"ROOM_CHECK {label}: planted feet got at most {sitSkate.Max * 100f:F1} cm from where they were put down, sitting down and stepping in " +
                  $"({sitSkate.Samples} samples, turning on the seat left out); path {sitSkate.Path * 100f:F1} cm, {sitSkate.IkMiss}; per sample cm:{sitSkate.Trace}");
        Expect(sitSkate.Max < 0.02f, $"{label}: feet do not slide while sitting down ({sitSkate.Max * 100f:F1} cm)", failures);
        if (expectedApproach > 0)
            Expect(firstAngle > 60f, $"{label}: sat down with the back to the seat ({firstAngle:F0} deg)", failures);

        var animator = actions.GetComponentInChildren<Animator>();
        Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        Vector3 hipsLocal = seatFrame.Local(hips.position);
        Vector3 stand = (Vector3)Field(actions, "standPosition");
        Vector3 standLocal = seatFrame.Local(stand);
        Vector3 rootLocal = seatFrame.Local(actions.transform.position);
        Vector3 slide = Vector3.ProjectOnPlane(actions.transform.position - stand, Vector3.up);
        Debug.Log($"ROOM_CHECK {label}: hips in chair space (cm) {Cm(hipsLocal)}; stood at {Cm(standLocal)}; " +
                  $"root ended at {Cm(rootLocal)}; slide while sitting {slide.magnitude * 100f:F1} cm " +
                  "(the root end point is where a no-slide approach would be)");
        Expect(Mathf.Abs(hipsLocal.x) < 0.08f && hipsLocal.y > Seat && hipsLocal.y < Seat + 0.25f && Mathf.Abs(hipsLocal.z) < 0.15f,
            $"{label}: hips sit on the seat", failures);
        float angle = Vector3.Angle(Vector3.ProjectOnPlane(animator.transform.forward, Vector3.up),
            seatFrame.Dir(Vector3.back));
        Expect(angle < 20f, $"{label}: faces the chair front ({angle:F0} deg)", failures);

        // Body-to-seat gap: the lowest body vertex above the seat area. Negative = the body sinks into the seat.
        float lowest = float.PositiveInfinity, underHips = float.PositiveInfinity, soles = float.PositiveInfinity;
        string lowestOn = "";
        var baked = new Mesh();
        foreach (var skin in actions.GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            if (!skin.enabled || !skin.gameObject.activeInHierarchy) continue;
            skin.BakeMesh(baked, true);
            Matrix4x4 toWorld = Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one);
            foreach (Vector3 v in baked.vertices)
            {
                Vector3 p = seatFrame.Local(toWorld.MultiplyPoint3x4(v));
                soles = Mathf.Min(soles, p.y);
                if (Mathf.Abs(p.x) < 0.17f && p.z > -0.18f && p.z < 0.15f && p.y > Seat - 0.15f && p.y < Seat + 0.30f && p.y < lowest)
                {
                    lowest = p.y;
                    lowestOn = skin.name;
                }
                // Directly under the hips bone (the buttocks), 8 cm around it.
                Vector3 h = hipsLocal;
                if (Mathf.Abs(p.x - h.x) < 0.08f && Mathf.Abs(p.z - h.z) < 0.08f && p.y > 0.25f && p.y < h.y)
                    underHips = Mathf.Min(underHips, p.y);
            }
        }
        UnityEngine.Object.Destroy(baked);
        Debug.Log($"ROOM_CHECK {label}: lowest point of the whole body (shoe soles) at {soles * 100f:F1} cm (0 = floor)");
        Expect(Mathf.Abs(soles) < 0.025f, $"{label}: feet on the floor (soles {soles * 100f:F1} cm)", failures);
        float gap = lowest - Seat;
        Debug.Log($"ROOM_CHECK {label}: lowest body point over the seat at {lowest * 100f:F1} cm on '{lowestOn}', " +
                  $"seat top {Seat * 100f:F1} cm -> gap {gap * 100f:F1} cm (negative = sinks into the seat)");
        Debug.Log($"ROOM_CHECK {label}: lowest point within 8 cm under the hips bone at {underHips * 100f:F1} cm -> " +
                  $"gap {(underHips - Seat) * 100f:F1} cm; hips bone to that point {(hipsLocal.y - underHips) * 100f:F1} cm; " +
                  $"character root height {rootLocal.y * 100f:F1} cm (0 = feet on the floor)");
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
