using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Serene.Editor.MotionImport
{
    public enum MotionAssignTarget
    {
        Idle,
        Walking,
        Gesture,
        None,
        // The sitting flow (CharacterActionController). Played by code, so these states have no transitions.
        SitDown,
        StandUp,
        TurnRight90,        // also creates TurnLeft90 as its mirror
        Turn180,
        SeatTurnRight90,    // also creates SeatTurnLeft90 as its mirror
        // Upper Body layer overlays while seated (spec 10.5, ticket I2).
        WorkingUpper,
        SittingUpper,
        ReadingUpper,
    }

    /// <summary>
    /// Assigns Humanoid AnimationClips to ShinoAnimator.controller states (spec 10.3),
    /// logs replaced Motion asset paths/GUIDs, and runs SereneBuild.Validate().
    /// </summary>
    public static class AnimatorStateAssigner
    {
        public const string ControllerAssetPath = "Assets/Animator/ShinoAnimator.controller";
        public const string UpperBodyLayerName = "Upper Body";
        public const string UpperBodyMaskAssetPath = "Assets/Animator/UpperBodyMask.mask";
        public const string UpperBodyEmptyStateName = "Empty";
        public const string WorkingUpperStateName = "Working_Upper";
        public const string SittingUpperStateName = "Sitting_Upper";
        public const string ReadingUpperStateName = "Reading_Upper";

        public static string ResolveGestureStateName(string clipName)
        {
            if (string.IsNullOrWhiteSpace(clipName))
                return "Gesture_Unnamed";
            return clipName.StartsWith("Gesture_", StringComparison.Ordinal) ? clipName : "Gesture_" + clipName;
        }

        public static AnimatorController LoadController()
        {
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerAssetPath);
            if (controller == null)
                throw new InvalidOperationException($"AnimatorController not found at '{ControllerAssetPath}'.");
            return controller;
        }

        // State name for a sitting-flow target, and the mirrored state it also fills (null when none).
        public static bool TryGetSittingStates(MotionAssignTarget target, out string stateName, out string mirroredName)
        {
            mirroredName = null;
            switch (target)
            {
                case MotionAssignTarget.SitDown: stateName = "SitDown"; return true;
                case MotionAssignTarget.StandUp: stateName = "StandUp"; return true;
                case MotionAssignTarget.TurnRight90: stateName = "TurnRight90"; mirroredName = "TurnLeft90"; return true;
                case MotionAssignTarget.Turn180: stateName = "Turn180"; return true;
                case MotionAssignTarget.SeatTurnRight90: stateName = "SeatTurnRight90"; mirroredName = "SeatTurnLeft90"; return true;
                default: stateName = null; return false;
            }
        }

        private static string AssignSittingState(AnimatorController controller, AnimatorStateMachine machine,
            AnimationClip clip, string stateName, string mirroredName)
        {
            string summary = "";
            foreach ((string name, bool mirror) in new[] { (stateName, false), (mirroredName, true) })
            {
                if (name == null) continue;
                AnimatorState state = FindState(machine, name);
                bool created = state == null;
                if (created)
                {
                    int count = machine.states.Length;
                    state = machine.AddState(name, new Vector3(250f, 360f + count * 50f, 0f));
                }
                Motion previous = state.motion;
                state.motion = clip;
                state.mirror = mirror;
                foreach (AnimatorStateTransition t in state.transitions) state.RemoveTransition(t);
                EditorUtility.SetDirty(state);
                string line = $"{(created ? "Added" : "Updated")} state '{name}'{(mirror ? " (mirrored)" : "")} with clip " +
                              $"'{AssetDatabase.GetAssetPath(clip)}' (previous: {(previous != null ? AssetDatabase.GetAssetPath(previous) + " " + previous.name : "none")}).";
                Debug.Log($"[MotionImport] {line}");
                summary += line + " ";
            }
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return summary.Trim();
        }

        public static bool IsUpperBodyTarget(MotionAssignTarget target) =>
            target == MotionAssignTarget.WorkingUpper ||
            target == MotionAssignTarget.SittingUpper ||
            target == MotionAssignTarget.ReadingUpper;

        public static void ConfigureUpperBodyMask(AvatarMask mask)
        {
            if (mask == null) throw new ArgumentNullException(nameof(mask));
            for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
                mask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, false);

            mask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.Body, true);
            mask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.Head, true);
            mask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.LeftArm, true);
            mask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.RightArm, true);
            mask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.LeftFingers, true);
            mask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.RightFingers, true);
        }

        public static AvatarMask EnsureUpperBodyMask()
        {
            AvatarMask mask = AssetDatabase.LoadAssetAtPath<AvatarMask>(UpperBodyMaskAssetPath);
            if (mask != null)
                return mask;

            EnsureAssetFolderExists("Assets/Animator");
            mask = new AvatarMask();
            ConfigureUpperBodyMask(mask);
            AssetDatabase.CreateAsset(mask, UpperBodyMaskAssetPath);
            EditorUtility.SetDirty(mask);
            AssetDatabase.SaveAssets();
            Debug.Log($"[MotionImport] Created AvatarMask at '{UpperBodyMaskAssetPath}'.");
            return AssetDatabase.LoadAssetAtPath<AvatarMask>(UpperBodyMaskAssetPath) ?? mask;
        }

        public static AnimatorStateMachine EnsureUpperBodyLayer(AnimatorController controller)
        {
            if (controller == null) throw new ArgumentNullException(nameof(controller));

            AvatarMask mask = EnsureUpperBodyMask();
            AnimatorControllerLayer[] layers = controller.layers;
            int layerIndex = FindLayerIndex(layers, UpperBodyLayerName);
            bool layersChanged = false;

            if (layerIndex < 0)
            {
                controller.AddLayer(UpperBodyLayerName);
                layers = controller.layers;
                layerIndex = FindLayerIndex(layers, UpperBodyLayerName);
                if (layerIndex < 0)
                    throw new InvalidOperationException($"Failed to add '{UpperBodyLayerName}' layer to '{ControllerAssetPath}'.");

                AnimatorControllerLayer added = layers[layerIndex];
                added.avatarMask = mask;
                added.blendingMode = AnimatorLayerBlendingMode.Override;
                added.defaultWeight = 0f;
                added.iKPass = false;
                added.syncedLayerIndex = -1;
                layers[layerIndex] = added;
                layersChanged = true;
            }
            else
            {
                AnimatorControllerLayer existing = layers[layerIndex];
                if (existing.avatarMask == null)
                {
                    existing.avatarMask = mask;
                    layers[layerIndex] = existing;
                    layersChanged = true;
                }
                if (existing.stateMachine == null)
                {
                    var sm = new AnimatorStateMachine
                    {
                        name = UpperBodyLayerName,
                        hideFlags = HideFlags.HideInHierarchy,
                    };
                    AssetDatabase.AddObjectToAsset(sm, controller);
                    existing.stateMachine = sm;
                    layers[layerIndex] = existing;
                    layersChanged = true;
                }
            }

            if (layersChanged)
                controller.layers = layers;

            AnimatorStateMachine upperMachine = controller.layers[layerIndex].stateMachine;
            AnimatorState emptyState = EnsureUpperBodyState(upperMachine, UpperBodyEmptyStateName, new Vector3(50f, 200f, 0f));
            if (upperMachine.defaultState == null)
            {
                upperMachine.defaultState = emptyState;
                EditorUtility.SetDirty(upperMachine);
            }
            EnsureUpperBodyState(upperMachine, WorkingUpperStateName, new Vector3(50f, 260f, 0f));
            EnsureUpperBodyState(upperMachine, SittingUpperStateName, new Vector3(50f, 320f, 0f));
            EnsureUpperBodyState(upperMachine, ReadingUpperStateName, new Vector3(50f, 380f, 0f));

            EditorUtility.SetDirty(upperMachine);
            EditorUtility.SetDirty(controller);
            return upperMachine;
        }

        private static AnimatorState EnsureUpperBodyState(AnimatorStateMachine machine, string stateName, Vector3 position)
        {
            AnimatorState existing = FindState(machine, stateName);
            if (existing != null)
                return existing;

            AnimatorState created = machine.AddState(stateName, position);
            created.motion = null;
            EditorUtility.SetDirty(created);
            EditorUtility.SetDirty(machine);
            return created;
        }

        private static string AssignUpperBodyState(AnimatorController controller, AnimationClip clip, MotionAssignTarget target)
        {
            AnimatorStateMachine upperMachine = EnsureUpperBodyLayer(controller);
            string stateName = target switch
            {
                MotionAssignTarget.WorkingUpper => WorkingUpperStateName,
                MotionAssignTarget.SittingUpper => SittingUpperStateName,
                MotionAssignTarget.ReadingUpper => ReadingUpperStateName,
                _ => throw new ArgumentOutOfRangeException(nameof(target), target, "Unsupported Upper Body target.")
            };
            AnimatorState targetState = FindState(upperMachine, stateName);
            if (targetState == null)
                throw new InvalidOperationException($"State '{stateName}' was not found in '{UpperBodyLayerName}' of '{ControllerAssetPath}'.");

            Motion prevMotion = targetState.motion;
            string prevPath = prevMotion != null ? AssetDatabase.GetAssetPath(prevMotion) : "(none)";
            string prevGuid = "(none)";
            long prevLocalId = 0;
            if (prevMotion != null)
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(prevMotion, out prevGuid, out prevLocalId);

            Debug.Log(
                $"[MotionImport] Replacing Upper Body state '{stateName}' motion. " +
                $"PreviousMotion='{(prevMotion != null ? prevMotion.name : "(null)")}', " +
                $"AssetPath='{prevPath}', GUID='{prevGuid}', LocalFileId={prevLocalId}");

            targetState.motion = clip;
            EditorUtility.SetDirty(targetState);
            EditorUtility.SetDirty(upperMachine);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            string summary = $"Replaced '{UpperBodyLayerName}.{stateName}' motion with '{AssetDatabase.GetAssetPath(clip)}' (prev GUID={prevGuid}, localId={prevLocalId}).";
            Debug.Log($"[MotionImport] {summary}");
            return summary;
        }

        private static int FindLayerIndex(AnimatorControllerLayer[] layers, string layerName)
        {
            if (layers == null) return -1;
            for (int i = 0; i < layers.Length; i++)
            {
                if (layers[i] != null && string.Equals(layers[i].name, layerName, StringComparison.Ordinal))
                    return i;
            }
            return -1;
        }

        private static void EnsureAssetFolderExists(string assetFolderPath)
        {
            if (AssetDatabase.IsValidFolder(assetFolderPath))
                return;

            string[] parts = assetFolderPath.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = $"{current}/{parts[i]}";
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
        }

        public static bool HasGestureState(string clipName)
        {
            AnimatorController controller = LoadController();
            if (controller.layers == null || controller.layers.Length == 0)
                return false;
            string stateName = ResolveGestureStateName(clipName);
            return FindState(controller.layers[0].stateMachine, stateName) != null;
        }

        public static string Assign(AnimationClip clip, MotionAssignTarget target, string clipName, bool runValidation)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));

            string resultSummary;
            if (target == MotionAssignTarget.None)
            {
                resultSummary = $"Assignment skipped (target=None) for '{clip.name}'.";
                Debug.Log($"[MotionImport] {resultSummary}");
            }
            else
            {
                AnimatorController controller = LoadController();
                if (controller.layers == null || controller.layers.Length == 0)
                    throw new InvalidOperationException("ShinoAnimator.controller has no layers.");

                AnimatorStateMachine baseMachine = controller.layers[0].stateMachine;
                if (IsUpperBodyTarget(target))
                {
                    resultSummary = AssignUpperBodyState(controller, clip, target);
                }
                else if (TryGetSittingStates(target, out string sittingState, out string mirroredState))
                {
                    resultSummary = AssignSittingState(controller, baseMachine, clip, sittingState, mirroredState);
                }
                else if (target == MotionAssignTarget.Idle || target == MotionAssignTarget.Walking)
                {
                    string stateName = target == MotionAssignTarget.Idle ? "Idle" : "Walking";
                    AnimatorState targetState = FindState(baseMachine, stateName);
                    if (targetState == null)
                        throw new InvalidOperationException($"State '{stateName}' was not found in Base Layer of '{ControllerAssetPath}'.");

                    Motion prevMotion = targetState.motion;
                    string prevPath = prevMotion != null ? AssetDatabase.GetAssetPath(prevMotion) : "(none)";
                    string prevGuid = "(none)";
                    long prevLocalId = 0;
                    if (prevMotion != null)
                        AssetDatabase.TryGetGUIDAndLocalFileIdentifier(prevMotion, out prevGuid, out prevLocalId);

                    Debug.Log(
                        $"[MotionImport] Replacing state '{stateName}' motion. " +
                        $"PreviousMotion='{(prevMotion != null ? prevMotion.name : "(null)")}', " +
                        $"AssetPath='{prevPath}', GUID='{prevGuid}', LocalFileId={prevLocalId}");

                    targetState.motion = clip;
                    EditorUtility.SetDirty(targetState);
                    EditorUtility.SetDirty(controller);
                    AssetDatabase.SaveAssets();

                    resultSummary = $"Replaced '{stateName}' motion with '{AssetDatabase.GetAssetPath(clip)}' (prev GUID={prevGuid}, localId={prevLocalId}).";
                }
                else
                {
                    string stateName = ResolveGestureStateName(clipName);
                    AnimatorState idleState = FindState(baseMachine, "Idle");
                    if (idleState == null)
                        throw new InvalidOperationException($"State 'Idle' was not found in Base Layer of '{ControllerAssetPath}'.");

                    AnimatorState gestureState = FindState(baseMachine, stateName);
                    bool createdNew = false;
                    if (gestureState == null)
                    {
                        int gestureCount = baseMachine.states.Count(s =>
                            s.state != null && s.state.name.StartsWith("Gesture_", StringComparison.Ordinal));
                        Vector3 pos = new Vector3(500f, 240f + gestureCount * 60f, 0f);
                        gestureState = baseMachine.AddState(stateName, pos);
                        createdNew = true;
                    }

                    gestureState.motion = clip;

                    // Keep only the single ExitTime -> Idle transition per spec 10.3.
                    AnimatorStateTransition[] existingTransitions = gestureState.transitions;
                    if (existingTransitions != null)
                    {
                        for (int i = 0; i < existingTransitions.Length; i++)
                            gestureState.RemoveTransition(existingTransitions[i]);
                    }

                    AnimatorStateTransition toIdle = gestureState.AddTransition(idleState);
                    toIdle.hasExitTime = true;
                    toIdle.exitTime = 0.95f;
                    toIdle.hasFixedDuration = true;
                    toIdle.duration = 0.15f;
                    toIdle.offset = 0f;
                    toIdle.interruptionSource = TransitionInterruptionSource.None;

                    EditorUtility.SetDirty(gestureState);
                    EditorUtility.SetDirty(controller);
                    AssetDatabase.SaveAssets();

                    resultSummary = $"{(createdNew ? "Added" : "Updated")} state '{stateName}' -> Idle (exitTime=0.95, duration=0.15s) with clip '{AssetDatabase.GetAssetPath(clip)}'.";
                    Debug.Log($"[MotionImport] {resultSummary}");
                }
            }

            if (runValidation)
            {
                SereneBuild.Validate();
            }

            return resultSummary;
        }

        public static bool RemoveGestureState(string clipNameOrStateName)
        {
            AnimatorController controller = LoadController();
            AnimatorStateMachine baseMachine = controller.layers[0].stateMachine;
            string stateName = ResolveGestureStateName(clipNameOrStateName);
            AnimatorState state = FindState(baseMachine, stateName);
            if (state == null)
                return false;

            AnimatorStateTransition[] transitions = state.transitions;
            if (transitions != null)
            {
                for (int i = 0; i < transitions.Length; i++)
                    state.RemoveTransition(transitions[i]);
            }

            baseMachine.RemoveState(state);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            Debug.Log($"[MotionImport] Removed gesture state '{stateName}' from '{ControllerAssetPath}'.");
            return true;
        }

        public static bool RestoreStateMotionByGuid(string stateName, string assetGuid, string subAssetName = null, long localId = 0)
        {
            if (string.IsNullOrWhiteSpace(assetGuid))
                throw new ArgumentException("Asset GUID is required.", nameof(assetGuid));

            string assetPath = AssetDatabase.GUIDToAssetPath(assetGuid);
            if (string.IsNullOrWhiteSpace(assetPath))
                throw new InvalidOperationException($"Could not resolve asset path for GUID '{assetGuid}'.");

            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            AnimationClip matchedClip = null;
            foreach (UnityEngine.Object obj in assets)
            {
                if (obj is not AnimationClip candidate || candidate.name.StartsWith("__preview__", StringComparison.Ordinal))
                    continue;

                if (localId != 0 && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(candidate, out _, out long candId) && candId == localId)
                {
                    matchedClip = candidate;
                    break;
                }
                if (!string.IsNullOrEmpty(subAssetName) && string.Equals(candidate.name, subAssetName, StringComparison.Ordinal))
                {
                    matchedClip = candidate;
                    if (localId == 0) break;
                }
                if (matchedClip == null)
                    matchedClip = candidate;
            }

            if (matchedClip == null)
                throw new InvalidOperationException($"No AnimationClip found inside '{assetPath}' (GUID={assetGuid}).");

            AnimatorController controller = LoadController();
            AnimatorState state = FindState(controller.layers[0].stateMachine, stateName);
            if (state == null)
                throw new InvalidOperationException($"State '{stateName}' not found in '{ControllerAssetPath}'.");

            state.motion = matchedClip;
            EditorUtility.SetDirty(state);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            Debug.Log($"[MotionImport] Restored state '{stateName}' to '{matchedClip.name}' in '{assetPath}' (GUID={assetGuid}).");
            return true;
        }

        private static AnimatorState FindState(AnimatorStateMachine machine, string stateName)
        {
            if (machine == null) return null;
            foreach (ChildAnimatorState child in machine.states)
            {
                if (child.state != null && string.Equals(child.state.name, stateName, StringComparison.Ordinal))
                    return child.state;
            }
            return null;
        }
    }
}
