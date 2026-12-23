using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Serene.Editor.MotionImport
{
    public sealed class BakedHumanoidFrame
    {
        public float Time;
        public Vector3 BodyPosition;
        public Quaternion BodyRotation;
        public float[] Muscles;
    }

    public sealed class BakedHumanoidMotion
    {
        public string SourceAssetPath;
        public float FrameRate;
        public float Duration;
        public int MuscleCount;
        public BakedHumanoidFrame[] Frames;
    }

    /// <summary>
    /// Samples an imported UniVRM .vrma main object (Legacy Animation + Animator/Avatar)
    /// at uniform framerate using HumanPoseHandler on the .vrma's own Avatar (spec 10.2).
    /// </summary>
    public static class VrmaHumanoidBaker
    {
        public static BakedHumanoidMotion BakeFromVrmaAsset(string vrmaAssetPath, float sampleRate = 30f)
        {
            if (string.IsNullOrWhiteSpace(vrmaAssetPath))
                throw new ArgumentException("VRMA asset path is empty.", nameof(vrmaAssetPath));
            if (sampleRate <= 0f)
                throw new ArgumentOutOfRangeException(nameof(sampleRate), "Sample rate must be positive.");

            GameObject vrmaAsset = AssetDatabase.LoadAssetAtPath<GameObject>(vrmaAssetPath);
            if (vrmaAsset == null)
            {
                AssetDatabase.ImportAsset(vrmaAssetPath, ImportAssetOptions.ForceSynchronousImport);
                vrmaAsset = AssetDatabase.LoadAssetAtPath<GameObject>(vrmaAssetPath);
            }
            if (vrmaAsset == null)
                throw new InvalidOperationException($"Could not load imported VRMA GameObject at '{vrmaAssetPath}'.");

            Scene previewScene = EditorSceneManager.NewPreviewScene();
            GameObject instance = null;
            HumanPoseHandler poseHandler = null;
            AnimationClip sourceClip = null;
            WrapMode originalWrapMode = WrapMode.Default;

            try
            {
                instance = UnityEngine.Object.Instantiate(vrmaAsset);
                instance.hideFlags = HideFlags.HideAndDontSave;
                SceneManager.MoveGameObjectToScene(instance, previewScene);
                instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                instance.transform.localScale = Vector3.one;

                Animation legacyAnim = instance.GetComponent<Animation>();
                if (legacyAnim == null || legacyAnim.clip == null)
                    throw new InvalidOperationException($"VRMA object '{vrmaAssetPath}' does not have an Animation component with a clip.");

                Animator animator = instance.GetComponent<Animator>();
                if (animator == null || animator.avatar == null || !animator.avatar.isValid || !animator.avatar.isHuman)
                    throw new InvalidOperationException($"VRMA object '{vrmaAssetPath}' does not have a valid Humanoid Animator/Avatar.");

                sourceClip = legacyAnim.clip;
                originalWrapMode = sourceClip.wrapMode;
                sourceClip.wrapMode = WrapMode.ClampForever;
                float duration = Mathf.Max(0f, sourceClip.length);
                int frameCount = duration <= 1e-6f ? 1 : Mathf.Max(1, Mathf.FloorToInt(duration * sampleRate + 1e-4f) + 1);

                poseHandler = new HumanPoseHandler(animator.avatar, instance.transform);
                var frames = new BakedHumanoidFrame[frameCount];
                int muscleCount = HumanTrait.MuscleCount;

                for (int i = 0; i < frameCount; i++)
                {
                    float t = frameCount == 1 ? 0f : Mathf.Min(duration, i / sampleRate);
                    float sampleTime = (frameCount > 1 && i == frameCount - 1 && duration > 1e-4f)
                        ? Mathf.Max(0f, duration - 1e-4f)
                        : t;
                    sourceClip.SampleAnimation(instance, sampleTime);

                    var pose = new HumanPose();
                    poseHandler.GetHumanPose(ref pose);

                    var musclesCopy = new float[muscleCount];
                    if (pose.muscles != null)
                    {
                        int copyLen = Mathf.Min(muscleCount, pose.muscles.Length);
                        Array.Copy(pose.muscles, musclesCopy, copyLen);
                    }

                    frames[i] = new BakedHumanoidFrame
                    {
                        Time = t,
                        BodyPosition = pose.bodyPosition,
                        BodyRotation = pose.bodyRotation,
                        Muscles = musclesCopy,
                    };
                }

                return new BakedHumanoidMotion
                {
                    SourceAssetPath = vrmaAssetPath,
                    FrameRate = sampleRate,
                    Duration = duration,
                    MuscleCount = muscleCount,
                    Frames = frames,
                };
            }
            finally
            {
                if (sourceClip != null)
                    sourceClip.wrapMode = originalWrapMode;
                poseHandler?.Dispose();
                if (instance != null)
                    UnityEngine.Object.DestroyImmediate(instance);
                if (previewScene.IsValid())
                    EditorSceneManager.ClosePreviewScene(previewScene);
            }
        }
    }
}
