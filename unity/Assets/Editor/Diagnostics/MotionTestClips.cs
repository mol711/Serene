using System;
using System.IO;
using System.Linq;
using Serene.Editor.MotionImport;
using UnityEditor;
using UnityEngine;

// Stand-in turn motions for trying the sitting-flow pipeline before the motion maker's clips exist:
// make deliberately "dirty" raw clips, fix them with MotionClipFixer, and assign them to the Animator states.
// They are made from the Idle and Sitting clips with the body yawed over time, so the feet do not step:
// they only test that the motions are picked up and handed over, not how a real turn looks.
//
// Command line (batch mode; changes ShinoAnimator.controller, so back it up first and restore it afterwards):
//   Unity.exe -batchmode -quit -projectPath unity -executeMethod MotionTestClips.MakeFixAndAssign
// Clips go to Assets/Animations/MotionTest/. Log lines start with MOTION_FIX / MOTION_TEST.
public static class MotionTestClips
{
    private const string Folder = "Assets/Animations/MotionTest";

    public static void MakeFixAndAssign()
    {
        AnimationClip idle = MotionClipFixer.StatePose("Idle");
        AnimationClip sitting = MotionClipFixer.StatePose("Sitting");
        Directory.CreateDirectory(Path.GetFullPath(Folder));

        // Raw: starts 12 deg off, turns too little, with jitter. The fixer makes the turn exact and smooth.
        Make(idle, "Test_TurnRight90_raw", 1.0f, 12f, 78f);
        Make(idle, "Test_Turn180_raw", 1.4f, -8f, 170f);
        Make(sitting, "Test_SeatTurnRight90_raw", 1.0f, 10f, 82f);

        FixAndAssign("Test_TurnRight90", 90f, "Idle", MotionAssignTarget.TurnRight90);
        FixAndAssign("Test_Turn180", 180f, "Idle", MotionAssignTarget.Turn180);
        FixAndAssign("Test_SeatTurnRight90", 90f, "Sitting", MotionAssignTarget.SeatTurnRight90);
        Debug.Log("MOTION_TEST_OK");
    }

    private static void FixAndAssign(string name, float turn, string pose, MotionAssignTarget target)
    {
        AnimationClip raw = AssetDatabase.LoadAssetAtPath<AnimationClip>($"{Folder}/{name}_raw.anim");
        AnimationClip reference = MotionClipFixer.StatePose(pose);
        var options = new MotionFixOptions
        {
            TurnDegrees = turn,
            SmoothSeconds = 0.15f,
            StartPose = reference,
            EndPose = reference,
            BlendSeconds = 0.2f,
        };
        Debug.Log(MotionClipFixer.Analyze(raw, reference, reference));
        AnimationClip fixedClip = MotionClipFixer.Fix(raw, options, $"{Folder}/{name}_fixed.anim");
        Debug.Log(MotionClipFixer.Analyze(fixedClip, reference, reference));
        Debug.Log("MOTION_TEST assign: " + AnimatorStateAssigner.Assign(fixedClip, target, fixedClip.name, runValidation: false));
    }

    private static void Make(AnimationClip source, string name, float seconds, float startYaw, float turn)
    {
        var clip = new AnimationClip { name = name, frameRate = MotionClipFixer.Fps };
        int frames = Mathf.RoundToInt(seconds * MotionClipFixer.Fps) + 1;
        EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(source);
        EditorCurveBinding Find(string p) => bindings.First(b => b.type == typeof(Animator) && b.propertyName == p);
        AnimationCurve[] q = new[] { "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" }
            .Select(p => AnimationUtility.GetEditorCurve(source, Find(p))).ToArray();

        var rootQ = new Keyframe[4][];
        for (int c = 0; c < 4; c++) rootQ[c] = new Keyframe[frames];
        foreach (EditorCurveBinding binding in bindings)
        {
            AnimationCurve curve = AnimationUtility.GetEditorCurve(source, binding);
            if (curve == null || binding.propertyName.StartsWith("RootQ.", StringComparison.Ordinal)) continue;
            bool muscle = binding.type == typeof(Animator) && !binding.propertyName.StartsWith("Root", StringComparison.Ordinal);
            var keys = new Keyframe[frames];
            int seed = binding.propertyName.GetHashCode();
            for (int i = 0; i < frames; i++)
            {
                float t = i / MotionClipFixer.Fps;
                float value = curve.Evaluate(source.length > 0f ? t % source.length : 0f);
                if (muscle) value += 0.015f * Mathf.Sin(i * 2.7f + seed);   // jitter
                keys[i] = new Keyframe(t, value);
            }
            AnimationUtility.SetEditorCurve(clip, binding, new AnimationCurve(keys));
        }
        for (int i = 0; i < frames; i++)
        {
            float t = i / MotionClipFixer.Fps;
            float st = source.length > 0f ? t % source.length : 0f;
            var baseQ = new Quaternion(q[0].Evaluate(st), q[1].Evaluate(st), q[2].Evaluate(st), q[3].Evaluate(st)).normalized;
            Quaternion yawed = Quaternion.AngleAxis(startYaw + turn * Mathf.SmoothStep(0f, 1f, t / seconds), Vector3.up) * baseQ;
            rootQ[0][i] = new Keyframe(t, yawed.x);
            rootQ[1][i] = new Keyframe(t, yawed.y);
            rootQ[2][i] = new Keyframe(t, yawed.z);
            rootQ[3][i] = new Keyframe(t, yawed.w);
        }
        string[] qNames = { "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" };
        for (int c = 0; c < 4; c++) AnimationUtility.SetEditorCurve(clip, Find(qNames[c]), new AnimationCurve(rootQ[c]));
        clip.EnsureQuaternionContinuity();

        string path = $"{Folder}/{name}.anim";
        if (AssetDatabase.LoadAssetAtPath<AnimationClip>(path) != null) AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(clip, path);
        AssetDatabase.SaveAssets();
        Debug.Log($"MOTION_TEST made {path}: {seconds:F1} s, starts {startYaw:F0} deg off, turns {turn:F0} deg, with jitter");
    }
}
