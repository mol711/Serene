using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Animations;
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
            Require(controller.TryAddPrefabFurniture("room-chair") && furniture.Count == count + 1, "Add failed.");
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
        Check("layout saved with the removed shark chair loads without it", TestRetiredFurnitureLayout);
        Check("layout cannot both place and delete the same ID", TestConflictingLayout);
        Check("upper body layer exists with upper-only avatar mask", TestUpperBodyLayerAndMask);
        Check("upper body overlay selects Working_Upper and Sitting_Upper and targets zero otherwise", TestUpperBodyOverlayDecision);
        Check("upper body overlay keeps zero weight when target state has no motion", TestUpperBodyOverlayZeroWeightWithoutMotion);
        Check("ambient behavior and doze effect attach on CharacterActionController", TestAmbientComponentsAttach);
        Check("ambient.pause stops active ambient activity and clears doze", TestAmbientPauseStopsActivity);
        Check("upper body overlay selects Reading_Upper only for Sitting + read and targets zero without motion", TestUpperBodyOverlayReadingDecision);
        Check("reading prop attaches once, parents book to hand, and hides on ambient.pause", TestReadingPropAttachesAndHidesOnPause);
        Check("idle gesture picker avoids immediate repeats, respects env interval, and cancels on pause", TestIdleGesturePicker);
        Check("SitDown and StandUp clips do not wrap final frame RootT.y back to frame 0", TestSitStandNoLastFrameWrap);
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
        File.WriteAllText(path, "{\"version\":10,\"items\":[{\"id\":\"chair\",\"modelId\":\"room-chair\",\"position\":{\"x\":1},\"localRotation\":{\"w\":1},\"localScale\":{\"x\":1,\"y\":1,\"z\":1}}],\"removedInitialIds\":[\"desk-01\"]}");
        object layout = Load(path);
        Runtime.GetType("RoomLayoutStore").GetMethod("Save", Static).Invoke(null, new object[] { path, layout });
        object restored = Load(path);
        var items = (Array)restored.GetType().GetField("items").GetValue(restored);
        var removed = (string[])restored.GetType().GetField("removedInitialIds").GetValue(restored);
        Require(items.Length == 1 && removed.Length == 1 && removed[0] == "desk-01", "Saved room changed on reload.");
        Require(File.Exists(path + ".bak"), "Previous layout was not backed up.");
    });

    private static void TestRetiredFurnitureLayout() => WithFile(path =>
    {
        const string pose = "\"localRotation\":{\"w\":1},\"localScale\":{\"x\":1,\"y\":1,\"z\":1}}";
        File.WriteAllText(path, "{\"version\":10,\"items\":[" +
            "{\"id\":\"shark-chair-01\",\"modelId\":\"shark-chair\"," + pose + "," +
            "{\"id\":\"furniture-a\",\"modelId\":\"shark-chair\"," + pose + "," +
            "{\"id\":\"furniture-b\",\"modelId\":\"scene-copy:shark-chair-01\"," + pose + "," +
            "{\"id\":\"room-chair-01\",\"modelId\":\"room-chair\"," + pose + "],\"removedInitialIds\":[]}");
        object layout = Load(path);
        var items = (Array)layout.GetType().GetField("items").GetValue(layout);
        Require(items.Length == 1 && (string)items.GetValue(0).GetType().GetField("id").GetValue(items.GetValue(0)) == "room-chair-01",
            "Only the shark chairs must be dropped from an older layout.");
    });

    private static void TestConflictingLayout() => WithFile(path =>
    {
        File.WriteAllText(path, "{\"version\":10,\"items\":[{\"id\":\"chair\",\"localRotation\":{\"w\":1},\"localScale\":{\"x\":1,\"y\":1,\"z\":1}}],\"removedInitialIds\":[\"chair\"]}");
        bool rejected = false;
        try { Load(path); }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException) { rejected = true; }
        Require(rejected, "Contradictory deleted furniture was accepted.");
    });

    private static void TestUpperBodyLayerAndMask()
    {
        const string controllerPath = "Assets/Animator/ShinoAnimator.controller";
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
        Require(controller != null, $"AnimatorController was not found at '{controllerPath}'.");

        AnimatorControllerLayer upperLayer = null;
        int upperIndex = -1;
        for (int i = 0; i < controller.layers.Length; i++)
        {
            if (controller.layers[i] != null && string.Equals(controller.layers[i].name, UpperBodyOverlay.LayerName, StringComparison.Ordinal))
            {
                upperLayer = controller.layers[i];
                upperIndex = i;
                break;
            }
        }

        Require(upperLayer != null && upperIndex > 0, "ShinoAnimator is missing the 'Upper Body' layer below Base Layer.");
        Require(upperLayer.blendingMode == AnimatorLayerBlendingMode.Override, "Upper Body layer blending mode must be Override.");
        Require(Mathf.Approximately(upperLayer.defaultWeight, 0f), "Upper Body layer default weight must be 0.");
        Require(upperLayer.stateMachine != null, "Upper Body layer has no state machine.");

        var stateNames = new HashSet<string>(StringComparer.Ordinal);
        Motion waveUpperMotion = null;
        foreach (ChildAnimatorState child in upperLayer.stateMachine.states)
        {
            if (child.state != null)
            {
                stateNames.Add(child.state.name);
                if (string.Equals(child.state.name, UpperBodyOverlay.WaveUpperStateName, StringComparison.Ordinal))
                    waveUpperMotion = child.state.motion;
            }
        }
        Require(stateNames.Contains(UpperBodyOverlay.EmptyStateName), "Upper Body layer is missing state 'Empty'.");
        Require(stateNames.Contains(UpperBodyOverlay.WorkingUpperStateName), "Upper Body layer is missing state 'Working_Upper'.");
        Require(stateNames.Contains(UpperBodyOverlay.SittingUpperStateName), "Upper Body layer is missing state 'Sitting_Upper'.");
        Require(stateNames.Contains(UpperBodyOverlay.ReadingUpperStateName), "Upper Body layer is missing state 'Reading_Upper'.");
        Require(stateNames.Contains(UpperBodyOverlay.WaveUpperStateName), "Upper Body layer is missing state 'Wave_Upper'.");
        Require(waveUpperMotion != null, "Upper Body layer state 'Wave_Upper' must have a Motion clip assigned.");
        Require(upperLayer.stateMachine.defaultState != null &&
                string.Equals(upperLayer.stateMachine.defaultState.name, UpperBodyOverlay.EmptyStateName, StringComparison.Ordinal),
                "Upper Body layer default state must be 'Empty'.");

        AvatarMask mask = upperLayer.avatarMask;
        Require(mask != null, "Upper Body layer is missing an AvatarMask.");

        AvatarMaskBodyPart[] requiredEnabled =
        {
            AvatarMaskBodyPart.Body,
            AvatarMaskBodyPart.Head,
            AvatarMaskBodyPart.LeftArm,
            AvatarMaskBodyPart.RightArm,
            AvatarMaskBodyPart.LeftFingers,
            AvatarMaskBodyPart.RightFingers,
        };
        foreach (AvatarMaskBodyPart part in requiredEnabled)
            Require(mask.GetHumanoidBodyPartActive(part), $"UpperBodyMask must enable {part}.");

        AvatarMaskBodyPart[] requiredDisabled =
        {
            AvatarMaskBodyPart.Root,
            AvatarMaskBodyPart.LeftLeg,
            AvatarMaskBodyPart.RightLeg,
            AvatarMaskBodyPart.LeftFootIK,
            AvatarMaskBodyPart.RightFootIK,
            AvatarMaskBodyPart.LeftHandIK,
            AvatarMaskBodyPart.RightHandIK,
        };
        foreach (AvatarMaskBodyPart part in requiredDisabled)
            Require(!mask.GetHumanoidBodyPartActive(part), $"UpperBodyMask must disable {part}.");
    }

    private static void TestUpperBodyOverlayDecision()
    {
        int workingHash = Animator.StringToHash("Base Layer.Working");
        int sittingHash = Animator.StringToHash("Base Layer.Sitting");
        int idleHash = Animator.StringToHash("Base Layer.Idle");
        int walkingHash = Animator.StringToHash("Base Layer.Walking");
        int sitDownHash = Animator.StringToHash("Base Layer.SitDown");
        int standUpHash = Animator.StringToHash("Base Layer.StandUp");

        UpperBodyOverlay.Decision working = UpperBodyOverlay.Decide(workingHash, false, workingHash, sittingHash, true, true);
        Require(working.StateName == UpperBodyOverlay.WorkingUpperStateName && Mathf.Approximately(working.TargetWeight, 1f),
            "Working state must select Working_Upper with target weight 1.");

        UpperBodyOverlay.Decision sitting = UpperBodyOverlay.Decide(sittingHash, false, workingHash, sittingHash, true, true);
        Require(sitting.StateName == UpperBodyOverlay.SittingUpperStateName && Mathf.Approximately(sitting.TargetWeight, 1f),
            "Sitting state must select Sitting_Upper with target weight 1.");

        foreach (int seatedHash in new[] { sittingHash, workingHash })
        {
            var wave = UpperBodyOverlay.Decide(seatedHash, false, workingHash, sittingHash, true, true,
                gestureUpperStateName: UpperBodyOverlay.WaveUpperStateName, hasGestureMotion: true);
            Require(wave.StateName == UpperBodyOverlay.WaveUpperStateName && wave.TargetWeight == 1f,
                "Seated waving must override both sitting and working overlays.");
        }

        UpperBodyOverlay.Decision workingTransition = UpperBodyOverlay.Decide(workingHash, true, workingHash, sittingHash, true, true);
        Require(workingTransition.StateName == null && Mathf.Approximately(workingTransition.TargetWeight, 0f),
            "Base Layer transition during Working must target weight 0.");

        UpperBodyOverlay.Decision sittingTransition = UpperBodyOverlay.Decide(sittingHash, true, workingHash, sittingHash, true, true);
        Require(sittingTransition.StateName == null && Mathf.Approximately(sittingTransition.TargetWeight, 0f),
            "Base Layer transition during Sitting must target weight 0.");

        foreach (int otherHash in new[] { idleHash, walkingHash, sitDownHash, standUpHash })
        {
            UpperBodyOverlay.Decision other = UpperBodyOverlay.Decide(otherHash, false, workingHash, sittingHash, true, true);
            Require(other.StateName == null && Mathf.Approximately(other.TargetWeight, 0f),
                "Non-seated Base Layer states must target weight 0.");
        }

        Require(Mathf.Abs(UpperBodyOverlay.StepWeight(0f, 1f, 0.125f) - 0.5f) < 1e-4f, "Fade-in half step did not reach 0.5.");
        Require(Mathf.Approximately(UpperBodyOverlay.StepWeight(0f, 1f, 0.25f), 1f), "Fade-in full step did not reach 1.");
        Require(Mathf.Approximately(UpperBodyOverlay.StepWeight(1f, 0f, 0.25f), 0f), "Fade-out full step did not reach 0.");
    }

    private static void TestUpperBodyOverlayZeroWeightWithoutMotion()
    {
        int workingHash = Animator.StringToHash("Base Layer.Working");
        int sittingHash = Animator.StringToHash("Base Layer.Sitting");

        UpperBodyOverlay.Decision workingNoMotion = UpperBodyOverlay.Decide(workingHash, false, workingHash, sittingHash, false, true);
        Require(Mathf.Approximately(workingNoMotion.TargetWeight, 0f),
            "Working_Upper without Motion must keep target weight 0.");
        Require(Mathf.Approximately(UpperBodyOverlay.StepWeight(0f, workingNoMotion.TargetWeight, 0.25f), 0f),
            "Weight must remain 0 when Working_Upper has no Motion.");

        UpperBodyOverlay.Decision sittingNoMotion = UpperBodyOverlay.Decide(sittingHash, false, workingHash, sittingHash, true, false);
        Require(Mathf.Approximately(sittingNoMotion.TargetWeight, 0f),
            "Sitting_Upper without Motion must keep target weight 0.");
        Require(Mathf.Approximately(UpperBodyOverlay.StepWeight(0f, sittingNoMotion.TargetWeight, 0.25f), 0f),
            "Weight must remain 0 when Sitting_Upper has no Motion.");
        Require(Mathf.Approximately(UpperBodyOverlay.StepWeight(0.5f, sittingNoMotion.TargetWeight, 0.25f), 0f),
            "Active weight must fade back to 0 when target state has no Motion.");
    }

    private static void TestAmbientComponentsAttach()
    {
        var go = new GameObject("Regression ambient character");
        try
        {
            // Awake does not run in edit mode, so check the helper CharacterActionController.Awake calls.
            Require(AmbientBehavior.EnsureOn(go) != null, "AmbientBehavior.EnsureOn must attach AmbientBehavior.");
            Require(AmbientBehavior.EnsureOn(go) == go.GetComponent<AmbientBehavior>(), "AmbientBehavior.EnsureOn must not add a second copy.");
            Require(go.GetComponent<DozeEffect>() != null, "CharacterActionController must attach DozeEffect at runtime.");
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }

    private static void TestAmbientPauseStopsActivity()
    {
        var go = new GameObject("Regression ambient pause");
        try
        {
            AmbientBehavior ambient = AmbientBehavior.EnsureOn(go);
            DozeEffect doze = go.GetComponent<DozeEffect>();
            Require(ambient != null && doze != null, "AmbientBehavior and DozeEffect must be present.");

            int changes = 0;
            ambient.ActivityChanged += () => changes++;
            ambient.ActivateForTest(Serene.Shared.Contract.AmbientActivities.Doze);
            Require(ambient.CurrentActivity == Serene.Shared.Contract.AmbientActivities.Doze, "Test activity did not activate.");
            Require(doze.IsDozing, "DozeEffect must turn on for doze activity.");

            ambient.Pause(Serene.Shared.Contract.AmbientPauseRules.DefaultPauseSeconds);
            Require(ambient.CurrentActivity == null, "ambient.pause must clear the active ambient activity.");
            Require(!doze.IsDozing, "ambient.pause must wake up DozeEffect.");
            Require(ambient.IsPaused, "ambient.pause(300) must enter paused state.");
            Require(changes >= 2, "ActivityChanged must fire on start and pause.");

            ambient.Pause(0);
            Require(!ambient.IsPaused, "ambient.pause(0) must clear pause immediately.");
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }

    private static void TestUpperBodyOverlayReadingDecision()
    {
        int workingHash = Animator.StringToHash("Base Layer.Working");
        int sittingHash = Animator.StringToHash("Base Layer.Sitting");
        int idleHash = Animator.StringToHash("Base Layer.Idle");
        int walkingHash = Animator.StringToHash("Base Layer.Walking");
        int sitDownHash = Animator.StringToHash("Base Layer.SitDown");
        int standUpHash = Animator.StringToHash("Base Layer.StandUp");

        UpperBodyOverlay.Decision readingWithMotion = UpperBodyOverlay.Decide(
            sittingHash, false, workingHash, sittingHash, true, true, isReading: true, hasReadingMotion: true);
        Require(readingWithMotion.StateName == UpperBodyOverlay.ReadingUpperStateName && Mathf.Approximately(readingWithMotion.TargetWeight, 1f),
            "Sitting + read with Reading_Upper motion must select Reading_Upper with target weight 1.");

        UpperBodyOverlay.Decision readingNoMotion = UpperBodyOverlay.Decide(
            sittingHash, false, workingHash, sittingHash, true, true, isReading: true, hasReadingMotion: false);
        Require(readingNoMotion.StateName == UpperBodyOverlay.ReadingUpperStateName && Mathf.Approximately(readingNoMotion.TargetWeight, 0f),
            "Sitting + read without Reading_Upper motion must keep target weight 0.");
        Require(Mathf.Approximately(UpperBodyOverlay.StepWeight(0f, readingNoMotion.TargetWeight, 0.25f), 0f),
            "Weight must remain 0 when Reading_Upper has no motion.");
        Require(Mathf.Approximately(UpperBodyOverlay.StepWeight(0.5f, readingNoMotion.TargetWeight, 0.25f), 0f),
            "Active weight must fade back to 0 when Reading_Upper has no motion.");

        UpperBodyOverlay.Decision sittingNotReading = UpperBodyOverlay.Decide(
            sittingHash, false, workingHash, sittingHash, true, true, isReading: false, hasReadingMotion: true);
        Require(sittingNotReading.StateName == UpperBodyOverlay.SittingUpperStateName && Mathf.Approximately(sittingNotReading.TargetWeight, 1f),
            "Sitting without read activity must stay on Sitting_Upper.");

        UpperBodyOverlay.Decision workingWhileReadingFlag = UpperBodyOverlay.Decide(
            workingHash, false, workingHash, sittingHash, true, true, isReading: true, hasReadingMotion: true);
        Require(workingWhileReadingFlag.StateName == UpperBodyOverlay.WorkingUpperStateName && Mathf.Approximately(workingWhileReadingFlag.TargetWeight, 1f),
            "Working state must stay on Working_Upper even if reading flag is true.");

        UpperBodyOverlay.Decision sittingTransition = UpperBodyOverlay.Decide(
            sittingHash, true, workingHash, sittingHash, true, true, isReading: true, hasReadingMotion: true);
        Require(sittingTransition.StateName == null && Mathf.Approximately(sittingTransition.TargetWeight, 0f),
            "Base Layer transition during Sitting + read must target weight 0.");

        foreach (int otherHash in new[] { idleHash, walkingHash, sitDownHash, standUpHash })
        {
            UpperBodyOverlay.Decision other = UpperBodyOverlay.Decide(
                otherHash, false, workingHash, sittingHash, true, true, isReading: true, hasReadingMotion: true);
            Require(other.StateName == null && Mathf.Approximately(other.TargetWeight, 0f),
                "Non-seated Base Layer states must target weight 0 even when reading flag is true.");
        }

        UpperBodyOverlay.Decision seatedWave = UpperBodyOverlay.Decide(
            sittingHash, false, workingHash, sittingHash, true, true,
            isReading: true, hasReadingMotion: true,
            gestureUpperStateName: UpperBodyOverlay.WaveUpperStateName, hasGestureMotion: true);
        Require(seatedWave.StateName == UpperBodyOverlay.WaveUpperStateName && Mathf.Approximately(seatedWave.TargetWeight, 1f),
            "Sitting + Wave_Upper must override Reading_Upper with target weight 1.");

        UpperBodyOverlay.Decision transitionWave = UpperBodyOverlay.Decide(
            sittingHash, true, workingHash, sittingHash, true, true,
            gestureUpperStateName: UpperBodyOverlay.WaveUpperStateName, hasGestureMotion: true);
        Require(transitionWave.StateName == null && Mathf.Approximately(transitionWave.TargetWeight, 0f),
            "Base Layer transition during Wave_Upper must target weight 0.");

        UpperBodyOverlay.Decision idleWave = UpperBodyOverlay.Decide(
            idleHash, false, workingHash, sittingHash, true, true,
            gestureUpperStateName: UpperBodyOverlay.WaveUpperStateName, hasGestureMotion: true);
        Require(idleWave.StateName == null && Mathf.Approximately(idleWave.TargetWeight, 0f),
            "Non-seated Base Layer states must keep target weight 0 even with Wave_Upper active.");
    }

    private static void TestReadingPropAttachesAndHidesOnPause()
    {
        var go = new GameObject("Regression reading character");
        try
        {
            ReadingProp first = ReadingProp.EnsureOn(go);
            ReadingProp second = ReadingProp.EnsureOn(go);
            Require(first != null && ReferenceEquals(first, second), "ReadingProp.EnsureOn must attach once.");
            Require(go.GetComponents<ReadingProp>().Length == 1, "ReadingProp must not be duplicated.");

            Require(ReadingProp.ShouldShowBook(true, 0.51f, true), "Book must show when on Reading_Upper with weight > 0.5.");
            Require(!ReadingProp.ShouldShowBook(true, 0.5f, true), "Book must stay hidden at weight == 0.5.");
            Require(!ReadingProp.ShouldShowBook(true, 0f, true), "Book must stay hidden at weight 0.");
            Require(!ReadingProp.ShouldShowBook(false, 1f, true), "Book must stay hidden outside Reading_Upper.");
            Require(!ReadingProp.ShouldShowBook(true, 1f, false), "Book must hide when reading activity is inactive.");

            var handBone = new GameObject("RightHand");
            handBone.transform.SetParent(go.transform, false);
            Require(first.AttachToTransform(handBone.transform), "ReadingProp must attach procedural book to hand transform.");
            Require(first.BookInstance != null && first.BookInstance.transform.parent == handBone.transform,
                "Book instance must be parented to the hand transform.");
            Require(!first.IsVisible, "Newly attached book must start hidden.");
            Require(first.BookInstance.GetComponentsInChildren<MeshRenderer>(true).Length >= 3,
                "Procedural open book must have cover and page renderers.");
            Require(first.BookInstance.GetComponentsInChildren<Collider>(true).Length == 0,
                "Procedural open book must not keep colliders.");

            var nextHandBone = new GameObject("RightHand_Switched");
            nextHandBone.transform.SetParent(go.transform, false);
            Require(first.AttachToTransform(nextHandBone.transform) && first.BookInstance.transform.parent == nextHandBone.transform,
                "ReadingProp must re-parent the book when re-attached to a new hand bone.");

            AmbientBehavior ambient = AmbientBehavior.EnsureOn(go);
            Require(ReferenceEquals(go.GetComponent<ReadingProp>(), first), "AmbientBehavior.EnsureOn must reuse existing ReadingProp.");
            ambient.ActivateForTest(Serene.Shared.Contract.AmbientActivities.Read);
            first.SetVisible(true);
            Require(first.IsVisible, "Book should be visible before ambient.pause.");

            ambient.Pause(Serene.Shared.Contract.AmbientPauseRules.DefaultPauseSeconds);
            Require(ambient.CurrentActivity == null, "ambient.pause must stop read activity.");
            Require(!first.IsVisible, "ambient.pause must hide the book immediately.");
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }

    private static void TestIdleGesturePicker()
    {
        string[] defaults = Serene.Characters.IdleGesturePicker.DefaultGestureStates;
        Require(defaults.Length == 4 &&
                Array.IndexOf(defaults, "Gesture_Stretch") >= 0 &&
                Array.IndexOf(defaults, "Gesture_Sleepy") >= 0 &&
                Array.IndexOf(defaults, "Gesture_Think") >= 0 &&
                Array.IndexOf(defaults, "Gesture_Surprise") >= 0,
            "The mascot must keep all four standing gestures.");
        Require(!Serene.Characters.IdleGesturePicker.FitsRoom("Gesture_Surprise", true) &&
                !Serene.Characters.IdleGesturePicker.FitsRoom("Gesture_Surprise", false) &&
                !Serene.Characters.IdleGesturePicker.FitsRoom("Gesture_Sleepy", false) &&
                Serene.Characters.IdleGesturePicker.FitsRoom("Gesture_Sleepy", true) &&
                Serene.Characters.IdleGesturePicker.FitsRoom("Gesture_Think", false) &&
                Serene.Characters.IdleGesturePicker.FitsRoom("Gesture_Stretch", false),
            "Room gestures must be quiet, with sleepiness reserved for a planned rest.");

        var picker = new Serene.Characters.IdleGesturePicker(nextRandom: () => 0.0);
        string previous = null;
        for (int i = 0; i < 6; i++)
        {
            Require(picker.TryPick(defaults, out string picked), "TryPick failed with non-empty candidates.");
            Require(!string.Equals(picked, previous, StringComparison.Ordinal),
                $"TryPick repeated '{picked}' consecutively.");
            previous = picked;
        }

        var singlePicker = new Serene.Characters.IdleGesturePicker(nextRandom: () => 0.5);
        Require(singlePicker.TryPick(new[] { "Gesture_Stretch" }, out string singleFirst) &&
                singleFirst == "Gesture_Stretch",
            "TryPick must succeed with a single candidate.");
        Require(singlePicker.TryPick(new[] { "Gesture_Stretch" }, out string singleSecond) &&
                singleSecond == "Gesture_Stretch",
            "TryPick must still pick the only available candidate.");
        Require(!singlePicker.TryPick(Array.Empty<string>(), out _),
            "TryPick must return false on empty candidates.");

        double defaultDelay = picker.NextDelaySeconds();
        Require(picker.NextDelaySeconds(inRoom: true) > Serene.Characters.IdleGesturePicker.DefaultMaxIntervalSeconds,
            "Conspicuous room gestures should be less frequent than mascot gestures.");
        Require(defaultDelay >= Serene.Characters.IdleGesturePicker.DefaultMinIntervalSeconds &&
                defaultDelay <= Serene.Characters.IdleGesturePicker.DefaultMaxIntervalSeconds,
            $"Default delay {defaultDelay} outside expected range.");

        Require(Serene.Characters.IdleGesturePicker.IntervalSecondsFromEnv("5") == 5.0,
            "IntervalSecondsFromEnv('5') must return 5.");
        Require(Serene.Characters.IdleGesturePicker.IntervalSecondsFromEnv("0") == null &&
                Serene.Characters.IdleGesturePicker.IntervalSecondsFromEnv("-1") == null &&
                Serene.Characters.IdleGesturePicker.IntervalSecondsFromEnv("abc") == null,
            "IntervalSecondsFromEnv must reject non-positive or invalid values.");
        var envPicker = new Serene.Characters.IdleGesturePicker(nextRandom: () => 0.9, fixedIntervalSeconds: 5.0);
        Require(Math.Abs(envPicker.NextDelaySeconds() - 5.0) < 1e-6,
            "Fixed interval must override default delay.");
    }

    private static void TestSitStandNoLastFrameWrap()
    {
        CheckClip("Assets/Animations/Team/SitDown.anim", expectDescending: true);
        CheckClip("Assets/Animations/Team/StandUp.anim", expectDescending: false);

        static void CheckClip(string path, bool expectDescending)
        {
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            Require(clip != null, $"AnimationClip not found at '{path}'.");
            AnimationCurve rootTy = null;
            foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
            {
                if (string.Equals(binding.propertyName, "RootT.y", StringComparison.Ordinal))
                {
                    rootTy = AnimationUtility.GetEditorCurve(clip, binding);
                    break;
                }
            }
            Require(rootTy != null && rootTy.length >= 3, $"'{path}' is missing a RootT.y curve with >= 3 keys.");
            Keyframe[] keys = rootTy.keys;
            float startY = keys[0].value;
            float prevY = keys[keys.Length - 2].value;
            float endY = keys[keys.Length - 1].value;
            if (expectDescending)
                Require(endY < startY - 0.15f, $"'{path}' must descend in RootT.y (start={startY:F3}, end={endY:F3}).");
            else
                Require(endY > startY + 0.15f, $"'{path}' must ascend in RootT.y (start={startY:F3}, end={endY:F3}).");
            Require(Mathf.Abs(endY - prevY) < 0.05f,
                $"'{path}' last RootT.y keyframe wrapped sharply (prev={prevY:F3}, end={endY:F3}).");
        }
    }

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
