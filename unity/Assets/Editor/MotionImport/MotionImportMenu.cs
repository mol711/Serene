using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Serene.Editor.MotionImport;
using UniGLTF;
using UniVRM10;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Editor menus, Import Motion (.vrma) window, Export Idle test command, and batchmode entrypoints
/// for Motion Studio -> Unity integration (spec 10.1-10.3).
/// </summary>
public static class MotionImportMenu
{
    private const string DefaultTeamFolder = "Assets/Animations/Team";
    private const string ShinoModelAssetPath = "Assets/3Dmodels/Sendagaya_shino/sendagaya-shino.vrm";

    [MenuItem("Serene/Import Motion (.vrma)...", priority = 20)]
    public static void OpenWindow()
    {
        MotionImportWindow window = EditorWindow.GetWindow<MotionImportWindow>("Import Motion (.vrma)");
        window.minSize = new Vector2(460f, 320f);
        window.Show();
    }

    [MenuItem("Serene/Export Idle to .vrma (test)", priority = 21)]
    public static void ExportIdleToVrmaTest()
    {
        GameObject shinoPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ShinoModelAssetPath);
        if (shinoPrefab == null)
        {
            AssetDatabase.ImportAsset(ShinoModelAssetPath, ImportAssetOptions.ForceSynchronousImport);
            shinoPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ShinoModelAssetPath);
        }
        if (shinoPrefab == null)
            throw new InvalidOperationException($"Shino model not found at '{ShinoModelAssetPath}'.");

        AnimatorController controller = AnimatorStateAssigner.LoadController();
        AnimatorState idleState = controller.layers[0].stateMachine.states
            .Select(s => s.state)
            .FirstOrDefault(s => s != null && string.Equals(s.name, "Idle", StringComparison.Ordinal));
        AnimationClip idleClip = idleState != null ? idleState.motion as AnimationClip : null;
        if (idleClip == null)
            throw new InvalidOperationException("Base Layer.Idle does not have an AnimationClip assigned.");

        Scene previewScene = EditorSceneManager.NewPreviewScene();
        GameObject instance = null;

        try
        {
            instance = UnityEngine.Object.Instantiate(shinoPrefab);
            instance.hideFlags = HideFlags.HideAndDontSave;
            SceneManager.MoveGameObjectToScene(instance, previewScene);
            instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            instance.transform.localScale = Vector3.one;

            // Remove renderers/meshes so the test .vrma exports skeleton animation cleanly without avatar meshes.
            foreach (Renderer r in instance.GetComponentsInChildren<Renderer>(true))
                UnityEngine.Object.DestroyImmediate(r);
            foreach (MeshFilter mf in instance.GetComponentsInChildren<MeshFilter>(true))
                UnityEngine.Object.DestroyImmediate(mf);

            Animator animator = instance.GetComponentInChildren<Animator>(true);
            if (animator == null || animator.avatar == null || !animator.avatar.isHuman)
                throw new InvalidOperationException("Instantiated Shino model does not have a Humanoid Animator.");

            var map = new Dictionary<HumanBodyBones, Transform>();
            var transformSet = new HashSet<Transform>();
            foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (bone == HumanBodyBones.LastBone || bone == HumanBodyBones.LeftEye || bone == HumanBodyBones.RightEye)
                    continue;
                Transform t = animator.GetBoneTransform(bone);
                if (t == null) continue;
                map[bone] = t;
                transformSet.Add(t);
            }

            if (!map.TryGetValue(HumanBodyBones.Hips, out Transform hips))
                throw new InvalidOperationException("Shino Humanoid Animator has no Hips bone.");

            float sampleRate = 30f;
            float duration = Mathf.Max(0f, idleClip.length);
            int frameCount = duration <= 1e-6f ? 1 : Mathf.Max(1, Mathf.FloorToInt(duration * sampleRate + 1e-4f) + 1);
            Quaternion restHipsRot = hips.rotation;
            float removedYawDeg = 0f;
            Quaternion frame0HipsGltf = Quaternion.identity;
            float frame0Hips3DAngleDeg = 0f;
            float frame0HipsYawDeg = 0f;
            float frame0Body3DAngleDeg = 0f;
            float frame0BodyYawDeg = 0f;

            var data = new ExportingGltfData();
            using (var exporter = new VrmAnimationExporter(data, new GltfExportSettings()))
            {
                exporter.Prepare(instance);
                exporter.Export(vrma =>
                {
                    vrma.SetPositionBoneAndParent(hips, instance.transform);
                    foreach (KeyValuePair<HumanBodyBones, Transform> kv in map)
                    {
                        Transform parent = kv.Key == HumanBodyBones.Hips
                            ? instance.transform
                            : FindMappedAncestor(kv.Value, transformSet, instance.transform);
                        vrma.AddRotationBoneAndParent(kv.Key, kv.Value, parent);
                    }

                    HumanPoseHandler poseHandler = new HumanPoseHandler(animator.avatar, instance.transform);
                    try
                    {
                        // Armature|Idle_Loop has keepOriginalOrientation=0/loopBlendOrientation=0, so SampleAnimation
                        // preserves its authored root yaw whereas Play (applyRootMotion=false) faces +Z.
                        // Cancel frame-0 HumanPose.bodyRotation Y-yaw rigidly on hips so frame 0 faces +Z like Play.
                        idleClip.SampleAnimation(instance, 0f);
                        var pose0 = new HumanPose();
                        poseHandler.GetHumanPose(ref pose0);
                        Vector3 fwd0 = pose0.bodyRotation * Vector3.forward;
                        fwd0.y = 0f;
                        removedYawDeg = fwd0.sqrMagnitude > 1e-8f ? Mathf.Atan2(fwd0.x, fwd0.z) * Mathf.Rad2Deg : 0f;
                        Quaternion invYaw0 = Quaternion.Euler(0f, -removedYawDeg, 0f);

                        for (int i = 0; i < frameCount; i++)
                        {
                            double sec = frameCount == 1 ? 0.0 : Math.Min(duration, i / (double)sampleRate);
                            idleClip.SampleAnimation(instance, (float)sec);

                            hips.position = invYaw0 * hips.position;
                            hips.rotation = invYaw0 * hips.rotation;

                            if (i == 0)
                            {
                                Quaternion qUnity = Quaternion.Inverse(instance.transform.rotation) * hips.rotation;
                                frame0HipsGltf = new Quaternion(qUnity.x, -qUnity.y, -qUnity.z, qUnity.w);

                                Vector3 hipsDeltaFwd = (hips.rotation * Quaternion.Inverse(restHipsRot)) * Vector3.forward;
                                frame0Hips3DAngleDeg = Vector3.Angle(hipsDeltaFwd, Vector3.forward);
                                Vector3 hipsDeltaHoriz = new Vector3(hipsDeltaFwd.x, 0f, hipsDeltaFwd.z);
                                frame0HipsYawDeg = hipsDeltaHoriz.sqrMagnitude > 1e-8f
                                    ? Vector3.Angle(hipsDeltaHoriz.normalized, Vector3.forward)
                                    : 0f;

                                var poseAfter = new HumanPose();
                                poseHandler.GetHumanPose(ref poseAfter);
                                Vector3 bodyFwd = poseAfter.bodyRotation * Vector3.forward;
                                frame0Body3DAngleDeg = Vector3.Angle(bodyFwd, Vector3.forward);
                                Vector3 bodyHoriz = new Vector3(bodyFwd.x, 0f, bodyFwd.z);
                                frame0BodyYawDeg = bodyHoriz.sqrMagnitude > 1e-8f
                                    ? Vector3.Angle(bodyHoriz.normalized, Vector3.forward)
                                    : 0f;
                            }

                            vrma.AddFrame(TimeSpan.FromSeconds(sec));
                        }
                    }
                    finally
                    {
                        poseHandler.Dispose();
                    }
                });
            }

            string outDir = Path.Combine(Path.GetTempPath(), "MotionStudioCheck");
            Directory.CreateDirectory(outDir);
            string outPath = Path.Combine(outDir, "Idle_FromUnity.vrma");
            byte[] bytes = data.ToGlbBytes();
            File.WriteAllBytes(outPath, bytes);

            Debug.Log(
                $"[MotionImport] Exported Idle to VRMA: path='{outPath}', bytes={bytes.Length}, frames={frameCount}, duration={duration:F3}s, clip='{idleClip.name}', " +
                $"removedYawY={removedYawDeg:F3}deg, frame0HipsGltf=({frame0HipsGltf.x:F4}, {frame0HipsGltf.y:F4}, {frame0HipsGltf.z:F4}, {frame0HipsGltf.w:F4}), " +
                $"frame0HipsAngleFromPlusZ={frame0Hips3DAngleDeg:F3}deg (XZ yaw={frame0HipsYawDeg:F3}deg), " +
                $"frame0BodyAngleFromPlusZ={frame0Body3DAngleDeg:F3}deg (XZ yaw={frame0BodyYawDeg:F3}deg)");
        }
        finally
        {
            if (instance != null)
                UnityEngine.Object.DestroyImmediate(instance);
            if (previewScene.IsValid())
                EditorSceneManager.ClosePreviewScene(previewScene);
        }
    }

    /// <summary>
    /// Batchmode entrypoint:
    /// -vrma &lt;Assets/...&gt; -target Gesture|Idle|Walking|None|SitDown|StandUp|TurnRight90|Turn180|SeatTurnRight90|WorkingUpper|SittingUpper|ReadingUpper -name &lt;Name&gt; -loop true|false -outDir &lt;Assets/...&gt;
    /// </summary>
    public static void BakeFromCommandLine()
    {
        string[] args = Environment.GetCommandLineArgs();
        string vrmaPath = GetArg(args, "-vrma");
        string targetStr = GetArg(args, "-target") ?? "Gesture";
        string clipName = GetArg(args, "-name");
        string loopStr = GetArg(args, "-loop");
        string outDir = GetArg(args, "-outDir") ?? DefaultTeamFolder;
        bool logMuscles = !string.Equals(GetArg(args, "-logMuscles"), "false", StringComparison.OrdinalIgnoreCase);
        bool runValidation = !string.Equals(GetArg(args, "-validate"), "false", StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(vrmaPath))
            throw new ArgumentException("Missing required -vrma <Assets/...> argument.");

        if (!Enum.TryParse(targetStr, ignoreCase: true, out MotionAssignTarget target))
            throw new ArgumentException($"Invalid -target '{targetStr}'. Expected Gesture, Idle, Walking, None, SitDown, StandUp, TurnRight90, Turn180, SeatTurnRight90, WorkingUpper, SittingUpper or ReadingUpper.");

        if (string.IsNullOrWhiteSpace(clipName))
            clipName = Path.GetFileNameWithoutExtension(vrmaPath);

        bool isUpperBodyTarget = AnimatorStateAssigner.IsUpperBodyTarget(target);
        bool loopTime;
        if (isUpperBodyTarget)
        {
            if (!string.IsNullOrWhiteSpace(loopStr) && !bool.Parse(loopStr))
                Debug.LogWarning($"[MotionImport] Target '{target}' always enables Loop Time (spec 10.5); ignoring -loop false.");
            loopTime = true;
        }
        else
        {
            loopTime = !string.IsNullOrWhiteSpace(loopStr)
                ? bool.Parse(loopStr)
                : (target == MotionAssignTarget.Idle || target == MotionAssignTarget.Walking);
        }

        if (logMuscles)
            HumanoidClipWriter.BuildAndValidateAllMuscleMappings(logToConsole: true);

        BakedHumanoidMotion baked = VrmaHumanoidBaker.BakeFromVrmaAsset(vrmaPath);
        AnimationClip builtClip = HumanoidClipWriter.BuildClip(baked, clipName, loopTime, out ClipInspectionStats stats);
        AnimationClip savedClip = HumanoidClipWriter.SaveClipAsset(builtClip, outDir, clipName, out string savedPath);
        Debug.Log(HumanoidClipWriter.FormatStatsSummary(stats, savedPath));

        string assignSummary = AnimatorStateAssigner.Assign(savedClip, target, clipName, runValidation);
        Debug.Log($"[MotionImport] BakeFromCommandLine completed: target={target}, saved='{savedPath}', assign='{assignSummary}'");
    }

    /// <summary>
    /// Batchmode cleanup helper:
    /// [-removeGesture &lt;Name&gt;] [-restoreIdleGuid &lt;guid&gt; -restoreIdleName &lt;clipName&gt; -restoreIdleLocalId &lt;id&gt;]
    /// </summary>
    public static void CleanupFromCommandLine()
    {
        string[] args = Environment.GetCommandLineArgs();
        string removeGesture = GetArg(args, "-removeGesture");
        string restoreIdleGuid = GetArg(args, "-restoreIdleGuid");
        string restoreIdleName = GetArg(args, "-restoreIdleName") ?? "Idle";
        long restoreIdleLocalId = long.TryParse(GetArg(args, "-restoreIdleLocalId"), out long parsedId) ? parsedId : 0;

        if (!string.IsNullOrWhiteSpace(removeGesture))
            AnimatorStateAssigner.RemoveGestureState(removeGesture);

        if (!string.IsNullOrWhiteSpace(restoreIdleGuid))
            AnimatorStateAssigner.RestoreStateMotionByGuid("Idle", restoreIdleGuid, restoreIdleName, restoreIdleLocalId);

        SereneBuild.Validate();
    }

    /// <summary>
    /// Batchmode entrypoint: ensures the Upper Body layer, mask, and states (including Reading_Upper)
    /// exist on ShinoAnimator.controller without assigning any motion clip.
    /// </summary>
    public static void EnsureUpperBodyLayerFromCommandLine()
    {
        AnimatorController controller = AnimatorStateAssigner.LoadController();
        AnimatorStateAssigner.EnsureUpperBodyLayer(controller);
        AssetDatabase.SaveAssets();
        Debug.Log("SERENE_UPPER_BODY_LAYER_OK");
    }

    private static Transform FindMappedAncestor(Transform node, HashSet<Transform> mapped, Transform root)
    {
        Transform cur = node != null ? node.parent : null;
        while (cur != null && cur != root)
        {
            if (mapped.Contains(cur))
                return cur;
            cur = cur.parent;
        }
        return root;
    }

    private static string GetArg(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private sealed class MotionImportWindow : EditorWindow
    {
        private GameObject vrmaObject;
        private string outputFolder = DefaultTeamFolder;
        private string clipName = "Gesture_NewMotion";
        private MotionAssignTarget target = MotionAssignTarget.Gesture;
        private bool loopTime = false;
        private bool scanAllAssetsForVrma = false;
        private string[] discoveredVrmaPaths = Array.Empty<string>();
        private int selectedVrmaIndex = -1;
        private string statusMessage = string.Empty;

        private void OnEnable()
        {
            RefreshVrmaList();
        }

        private void RefreshVrmaList()
        {
            string[] allPaths = AssetDatabase.GetAllAssetPaths();
            discoveredVrmaPaths = allPaths
                .Where(p => p.EndsWith(".vrma", StringComparison.OrdinalIgnoreCase) &&
                            (scanAllAssetsForVrma
                                ? p.StartsWith("Assets/", StringComparison.Ordinal)
                                : p.StartsWith(DefaultTeamFolder + "/", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (vrmaObject != null)
            {
                string currentPath = AssetDatabase.GetAssetPath(vrmaObject);
                selectedVrmaIndex = Array.IndexOf(discoveredVrmaPaths, currentPath);
            }
            else if (discoveredVrmaPaths.Length > 0)
            {
                selectedVrmaIndex = 0;
                SelectVrmaPath(discoveredVrmaPaths[0]);
            }
            else
            {
                selectedVrmaIndex = -1;
            }
        }

        private void SelectVrmaPath(string path)
        {
            GameObject loaded = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (loaded != null)
            {
                vrmaObject = loaded;
                DeriveDefaultName(path);
            }
        }

        private void DeriveDefaultName(string assetPath)
        {
            string baseName = Path.GetFileNameWithoutExtension(assetPath) ?? "NewMotion";
            clipName = baseName;
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("VRMA -> Humanoid .anim 焼き直し・割り当て", EditorStyles.boldLabel);
            EditorGUILayout.Space(4f);

            using (new EditorGUILayout.HorizontalScope())
            {
                bool nextScanAll = EditorGUILayout.ToggleLeft("Assets 全体から .vrma を探す", scanAllAssetsForVrma, GUILayout.Width(220f));
                if (nextScanAll != scanAllAssetsForVrma)
                {
                    scanAllAssetsForVrma = nextScanAll;
                    RefreshVrmaList();
                }
                if (GUILayout.Button("一覧を更新", GUILayout.Width(90f)))
                    RefreshVrmaList();
            }

            if (discoveredVrmaPaths.Length > 0)
            {
                int nextIdx = EditorGUILayout.Popup("見つかった .vrma", Mathf.Max(0, selectedVrmaIndex), discoveredVrmaPaths);
                if (nextIdx != selectedVrmaIndex && nextIdx >= 0 && nextIdx < discoveredVrmaPaths.Length)
                {
                    selectedVrmaIndex = nextIdx;
                    SelectVrmaPath(discoveredVrmaPaths[nextIdx]);
                }
            }
            else
            {
                EditorGUILayout.HelpBox(
                    scanAllAssetsForVrma
                        ? "Assets/ 内に .vrma アセットが見つかりません。"
                        : "Assets/Animations/Team/ に .vrma がありません。下の欄へドラッグするか上のチェックで全体検索してください。",
                    MessageType.Info);
            }

            EditorGUI.BeginChangeCheck();
            var nextObj = (GameObject)EditorGUILayout.ObjectField("入力 .vrma", vrmaObject, typeof(GameObject), false);
            if (EditorGUI.EndChangeCheck())
            {
                vrmaObject = nextObj;
                if (vrmaObject != null)
                {
                    string path = AssetDatabase.GetAssetPath(vrmaObject);
                    if (!path.EndsWith(".vrma", StringComparison.OrdinalIgnoreCase))
                    {
                        statusMessage = "拡張子が .vrma のアセットを選んでください。";
                        vrmaObject = null;
                    }
                    else
                    {
                        DeriveDefaultName(path);
                        selectedVrmaIndex = Array.IndexOf(discoveredVrmaPaths, path);
                    }
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                outputFolder = EditorGUILayout.TextField("保存先フォルダー", outputFolder);
                if (GUILayout.Button("参照...", GUILayout.Width(70f)))
                {
                    string abs = EditorUtility.OpenFolderPanel("保存先フォルダーを選択 (Assets 内)", Application.dataPath, string.Empty);
                    if (!string.IsNullOrEmpty(abs))
                    {
                        string normAbs = abs.Replace('\\', '/');
                        string normData = Application.dataPath.Replace('\\', '/');
                        if (normAbs.StartsWith(normData, StringComparison.OrdinalIgnoreCase))
                            outputFolder = "Assets" + normAbs.Substring(normData.Length);
                        else
                            EditorUtility.DisplayDialog("保存先エラー", "Assets フォルダーの中を指定してください。", "OK");
                    }
                }
            }

            clipName = EditorGUILayout.TextField("クリップ / ステート名", clipName);
            bool nameValid = HumanoidClipWriter.IsValidClipName(clipName);
            if (!nameValid)
            {
                EditorGUILayout.HelpBox("名前は英字で始まり、英数字と _ のみで 41 文字以内（^[A-Za-z][A-Za-z0-9_]{0,40}$）にしてください。", MessageType.Warning);
            }

            EditorGUI.BeginChangeCheck();
            MotionAssignTarget nextTarget = (MotionAssignTarget)EditorGUILayout.Popup(
                "割り当て先",
                (int)target,
                new[] { "Idle", "Walking", "新しいジェスチャー (Gesture_*)", "割り当てない (.anim のみ)",
                        "座る (SitDown)", "立つ (StandUp)", "その場で右に 90° (TurnRight90。左は反転で作る)",
                        "その場で 180° (Turn180)", "座面の上で右に 90° (SeatTurnRight90。左は反転で作る)",
                        "Working（上半身）", "Sitting（上半身）", "Reading（上半身）" });
            if (EditorGUI.EndChangeCheck())
            {
                target = nextTarget;
                loopTime = target == MotionAssignTarget.Idle || target == MotionAssignTarget.Walking ||
                           AnimatorStateAssigner.IsUpperBodyTarget(target);
            }

            bool forceLoop = AnimatorStateAssigner.IsUpperBodyTarget(target);
            if (forceLoop) loopTime = true;
            using (new EditorGUI.DisabledScope(forceLoop))
            {
                loopTime = EditorGUILayout.Toggle("Loop Time", loopTime);
            }

            EditorGUILayout.Space(8f);
            using (new EditorGUI.DisabledScope(vrmaObject == null || !nameValid))
            {
                if (GUILayout.Button("焼き直して割り当てる", GUILayout.Height(30f)))
                {
                    ExecuteImportFromUi();
                }
            }

            if (GUILayout.Button("筋肉名の対応表を Console に出力 (95個)"))
            {
                HumanoidClipWriter.BuildAndValidateAllMuscleMappings(logToConsole: true);
                statusMessage = "HumanTrait の全 95 筋肉名の対応表を Console に出力しました。";
            }

            if (!string.IsNullOrEmpty(statusMessage))
            {
                EditorGUILayout.Space(6f);
                EditorGUILayout.HelpBox(statusMessage, MessageType.None);
            }
        }

        private void ExecuteImportFromUi()
        {
            string vrmaPath = AssetDatabase.GetAssetPath(vrmaObject);
            if (string.IsNullOrEmpty(vrmaPath) || !vrmaPath.EndsWith(".vrma", StringComparison.OrdinalIgnoreCase))
            {
                EditorUtility.DisplayDialog("エラー", "有効な .vrma アセットを選んでください。", "OK");
                return;
            }

            string normalizedFolder = HumanoidClipWriter.NormalizeAssetFolderPath(outputFolder);
            string animPath = $"{normalizedFolder}/{clipName}.anim";
            bool animExists = AssetDatabase.LoadAssetAtPath<AnimationClip>(animPath) != null;
            bool stateExists = target == MotionAssignTarget.Gesture && AnimatorStateAssigner.HasGestureState(clipName);

            if (animExists || stateExists)
            {
                string detail = string.Empty;
                if (animExists) detail += $"\n・クリップ: {animPath}";
                if (stateExists) detail += $"\n・Animator ステート: {AnimatorStateAssigner.ResolveGestureStateName(clipName)}";
                if (!EditorUtility.DisplayDialog("上書きの確認", "次の既存アセット／ステートを上書きしますか？" + detail, "上書きする", "キャンセル"))
                    return;
            }

            try
            {
                BakedHumanoidMotion baked = VrmaHumanoidBaker.BakeFromVrmaAsset(vrmaPath);
                AnimationClip built = HumanoidClipWriter.BuildClip(baked, clipName, loopTime, out ClipInspectionStats stats);
                AnimationClip saved = HumanoidClipWriter.SaveClipAsset(built, normalizedFolder, clipName, out string savedPath);
                Debug.Log(HumanoidClipWriter.FormatStatsSummary(stats, savedPath));

                string assignSummary = AnimatorStateAssigner.Assign(saved, target, clipName, runValidation: true);
                statusMessage = $"完了: {savedPath}\n{assignSummary}\nSERENE_VALIDATION_OK";
                EditorUtility.DisplayDialog("完了", statusMessage, "OK");
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                statusMessage = "失敗: " + ex.Message;
                EditorUtility.DisplayDialog("取り込みエラー", ex.Message, "OK");
            }
        }
    }
}
