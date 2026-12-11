using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Serene.Editor.MotionImport
{
    // Settings for MotionClipFixer.Fix. Every step is optional; unset values leave the clip as it is.
    public sealed class MotionFixOptions
    {
        public float TrimStart;                 // seconds cut from the start
        public float TrimEnd = -1f;             // keep up to this time (seconds); -1 = to the end
        public float Speed = 1f;                // 2 = twice as fast
        public float? TurnDegrees;              // make the body turn exactly this much (positive = right), from yaw 0
        public float SmoothSeconds;             // moving-average window for muscles and body position (jitter)
        public AnimationClip StartPose;         // blend the first BlendSeconds towards this clip's first frame
        public AnimationClip EndPose;           // blend the last BlendSeconds towards this clip's first frame
        public float BlendSeconds = 0.2f;
    }

    // Measures and fixes Humanoid motion clips for the sitting flow, by rewriting their curves (muscles and the
    // body root RootT / RootQ) at 30 frames per second. The source clip is never changed: Fix writes a new .anim.
    // Foot sliding and the seat height are not fixed here: the character's foot IK and hips matching handle them
    // at run time for every clip.
    //
    // Command line (batch mode):
    //   Unity.exe -batchmode -quit -projectPath unity -executeMethod Serene.Editor.MotionImport.MotionClipFixer.FixFromCommandLine
    //     -clip <Assets/...> [-clipName <clip inside an FBX>] -out <Assets/....anim>
    //     [-trim <start>,<end>] [-speed <x>] [-turn <degrees>] [-smooth <seconds>]
    //     [-startPose <Animator state, e.g. Idle>] [-endPose <state>] [-blend <seconds>] [-assign <MotionAssignTarget>]
    //   ...MotionClipFixer.AnalyzeFromCommandLine -clip <Assets/...> [-clipName <name>] [-startPose <state>] [-endPose <state>]
    // Log lines start with MOTION_FIX.
    public static class MotionClipFixer
    {
        public const float Fps = 30f;

        private sealed class Track
        {
            public EditorCurveBinding Binding;
            public float[] Values;
        }

        // ---- analysis ----

        public static string Analyze(AnimationClip clip, AnimationClip startPose = null, AnimationClip endPose = null)
        {
            List<Track> tracks = Sample(clip, out float[] times);
            var report = new StringBuilder();
            report.AppendLine($"MOTION_FIX analyze '{clip.name}': {clip.length:F2} s, {times.Length} frames at {Fps} fps, " +
                              $"{tracks.Count(t => IsMuscle(t))} muscle curves, humanoid={clip.humanMotion}");
            if (TryRoot(tracks, out Track[] rootT, out Track[] rootQ))
            {
                float yaw0 = Yaw(Q(rootQ, 0)), yaw1 = Yaw(Q(rootQ, times.Length - 1));
                Vector3 p0 = V(rootT, 0), p1 = V(rootT, times.Length - 1);
                float yMin = rootT[1].Values.Min(), yMax = rootT[1].Values.Max();
                report.AppendLine($"MOTION_FIX   body yaw: start {yaw0:F1} deg, end {yaw1:F1} deg, turn {Mathf.DeltaAngle(yaw0, yaw1):F1} deg " +
                                  $"(unwrapped {UnwrappedTurn(rootQ, times.Length):F1} deg)");
                report.AppendLine($"MOTION_FIX   body travel: horizontal {Vector3.ProjectOnPlane(p1 - p0, Vector3.up).magnitude:F3} " +
                                  $"(human scale units, about metres), height {yMin:F3}..{yMax:F3}");
            }
            else
            {
                report.AppendLine("MOTION_FIX   no RootT/RootQ curves (not a Humanoid clip?)");
            }

            // Jitter: mean absolute second difference of the muscle curves (muscle units per frame^2).
            var jitter = tracks.Where(IsMuscle).Select(t => (t.Binding.propertyName, SecondDiff(t.Values)))
                .OrderByDescending(j => j.Item2).ToList();
            if (jitter.Count > 0)
                report.AppendLine($"MOTION_FIX   jitter: mean {jitter.Average(j => j.Item2):F4}, largest {jitter[0].Item2:F4} " +
                                  $"('{jitter[0].propertyName}') (below about 0.002 looks smooth)");

            if (startPose != null) report.AppendLine($"MOTION_FIX   start vs '{startPose.name}': {PoseDistance(tracks, 0, startPose):F3} (muscle RMS; below 0.05 joins without a visible pop)");
            if (endPose != null) report.AppendLine($"MOTION_FIX   end vs '{endPose.name}': {PoseDistance(tracks, times.Length - 1, endPose):F3}");
            return report.ToString().TrimEnd();
        }

        // ---- fixing ----

        public static AnimationClip Fix(AnimationClip source, MotionFixOptions o, string outPath)
        {
            if (!outPath.StartsWith("Assets/", StringComparison.Ordinal) || !outPath.EndsWith(".anim", StringComparison.Ordinal))
                throw new ArgumentException("out must be an Assets/....anim path", nameof(outPath));
            if (AssetDatabase.GetAssetPath(source) == outPath)
                throw new ArgumentException("out must differ from the source clip (the source is never overwritten)");

            List<Track> tracks = Sample(source, out float[] times);
            var log = new StringBuilder($"MOTION_FIX fix '{source.name}' -> {outPath}:");

            // Trim and speed: resample the kept part onto a new 30 fps timeline.
            float end = o.TrimEnd > 0f ? Mathf.Min(o.TrimEnd, source.length) : source.length;
            float start = Mathf.Clamp(o.TrimStart, 0f, end);
            float speed = o.Speed > 0f ? o.Speed : 1f;
            if (start > 0f || end < source.length || !Mathf.Approximately(speed, 1f))
            {
                int frames = Mathf.Max(2, Mathf.RoundToInt((end - start) / speed * Fps) + 1);
                var newTimes = new float[frames];
                for (int i = 0; i < frames; i++) newTimes[i] = i / Fps;
                foreach (Track t in tracks)
                {
                    var values = new float[frames];
                    for (int i = 0; i < frames; i++) values[i] = Lerp(times, t.Values, start + newTimes[i] * speed);
                    t.Values = values;
                }
                times = newTimes;
                log.Append($" trim {start:F2}..{end:F2} s, speed x{speed:F2};");
            }

            if (o.SmoothSeconds > 0f)
            {
                int half = Mathf.Max(1, Mathf.RoundToInt(o.SmoothSeconds * Fps / 2f));
                foreach (Track t in tracks.Where(t => IsMuscle(t) || t.Binding.propertyName.StartsWith("RootT.", StringComparison.Ordinal)))
                    t.Values = MovingAverage(t.Values, half);
                if (TryRoot(tracks, out _, out Track[] smoothQ))
                {
                    var smoothed = new Quaternion[times.Length];
                    for (int i = 0; i < times.Length; i++)
                    {
                        Vector4 sum = Vector4.zero;
                        Quaternion reference = Q(smoothQ, i);
                        for (int k = Mathf.Max(0, i - half); k <= Mathf.Min(times.Length - 1, i + half); k++)
                        {
                            Quaternion q = Q(smoothQ, k);
                            if (Quaternion.Dot(reference, q) < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                            sum += new Vector4(q.x, q.y, q.z, q.w);
                        }
                        sum.Normalize();
                        if (i == 0 || i == times.Length - 1) sum = new Vector4(reference.x, reference.y, reference.z, reference.w);
                        smoothed[i] = new Quaternion(sum.x, sum.y, sum.z, sum.w);
                    }
                    for (int i = 0; i < times.Length; i++) SetQ(smoothQ, i, smoothed[i]);
                }
                log.Append($" smooth {o.SmoothSeconds:F2} s;");
            }

            // The turn is made exact last (after smoothing), so it ends at exactly TurnDegrees.
            if (TryRoot(tracks, out Track[] rootT, out Track[] rootQ))
            {
                if (o.TurnDegrees.HasValue)
                {
                    // Start facing yaw 0, and scale the turn so it ends at exactly TurnDegrees.
                    float yaw0 = Yaw(Q(rootQ, 0));
                    float turn = UnwrappedTurn(rootQ, times.Length);
                    float scale = Mathf.Abs(turn) > 1f ? o.TurnDegrees.Value / turn : 1f;
                    Vector3 p0 = V(rootT, 0);
                    float unwrapped = 0f, previous = yaw0;
                    for (int i = 0; i < times.Length; i++)
                    {
                        float yaw = Yaw(Q(rootQ, i));
                        unwrapped += Mathf.DeltaAngle(previous, yaw);
                        previous = yaw;
                        float target = unwrapped * scale;
                        Quaternion fix = Quaternion.AngleAxis(target - (yaw0 + unwrapped), Vector3.up);
                        SetQ(rootQ, i, fix * Q(rootQ, i));
                        // Body position: remove the starting yaw around the first position.
                        Vector3 p = V(rootT, i);
                        Vector3 flat = Quaternion.AngleAxis(-yaw0, Vector3.up) * new Vector3(p.x - p0.x, 0f, p.z - p0.z);
                        SetV(rootT, i, new Vector3(p0.x + flat.x, p.y, p0.z + flat.z));
                    }
                    log.Append($" turn {turn:F1} -> {o.TurnDegrees.Value:F1} deg (start yaw {yaw0:F1} -> 0);");
                }
            }

            float blend = Mathf.Max(0.01f, o.BlendSeconds);
            if (o.StartPose != null) { BlendTowards(tracks, times, o.StartPose, blend, atStart: true); log.Append($" start -> '{o.StartPose.name}' over {blend:F2} s;"); }
            if (o.EndPose != null) { BlendTowards(tracks, times, o.EndPose, blend, atStart: false); log.Append($" end -> '{o.EndPose.name}' over {blend:F2} s;"); }

            var clip = new AnimationClip { name = Path.GetFileNameWithoutExtension(outPath), frameRate = Fps };
            foreach (Track t in tracks)
            {
                var keys = new Keyframe[times.Length];
                for (int i = 0; i < times.Length; i++) keys[i] = new Keyframe(times[i], t.Values[i]);
                var curve = new AnimationCurve(keys);
                for (int i = 0; i < keys.Length; i++) AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
                for (int i = 0; i < keys.Length; i++) AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
                AnimationUtility.SetEditorCurve(clip, t.Binding, curve);
            }
            clip.EnsureQuaternionContinuity();
            // Same root handling as the importer (HumanoidClipWriter): the body motion stays in the pose.
            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = false;
            settings.loopBlendOrientation = true;
            settings.loopBlendPositionY = true;
            settings.loopBlendPositionXZ = true;
            settings.keepOriginalOrientation = true;
            settings.keepOriginalPositionY = true;
            settings.keepOriginalPositionXZ = true;
            AnimationUtility.SetAnimationClipSettings(clip, settings);

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
            if (AssetDatabase.LoadAssetAtPath<AnimationClip>(outPath) != null) AssetDatabase.DeleteAsset(outPath);
            AssetDatabase.CreateAsset(clip, outPath);
            AssetDatabase.SaveAssets();
            Debug.Log(log.ToString());
            return AssetDatabase.LoadAssetAtPath<AnimationClip>(outPath);
        }

        // ---- command line ----

        public static void AnalyzeFromCommandLine()
        {
            string[] args = Environment.GetCommandLineArgs();
            AnimationClip clip = LoadClip(Arg(args, "-clip"), Arg(args, "-clipName"));
            Debug.Log(Analyze(clip, StatePose(Arg(args, "-startPose")), StatePose(Arg(args, "-endPose"))));
        }

        public static void FixFromCommandLine()
        {
            string[] args = Environment.GetCommandLineArgs();
            AnimationClip clip = LoadClip(Arg(args, "-clip"), Arg(args, "-clipName"));
            string outPath = Arg(args, "-out") ?? throw new ArgumentException("Missing -out <Assets/....anim>");
            var o = new MotionFixOptions
            {
                StartPose = StatePose(Arg(args, "-startPose")),
                EndPose = StatePose(Arg(args, "-endPose")),
            };
            string trim = Arg(args, "-trim");
            if (trim != null)
            {
                string[] parts = trim.Split(',');
                o.TrimStart = float.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
                if (parts.Length > 1) o.TrimEnd = float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            }
            if (Arg(args, "-speed") is string sp) o.Speed = F(sp);
            if (Arg(args, "-turn") is string turn) o.TurnDegrees = F(turn);
            if (Arg(args, "-smooth") is string sm) o.SmoothSeconds = F(sm);
            if (Arg(args, "-blend") is string bl) o.BlendSeconds = F(bl);

            Debug.Log(Analyze(clip, o.StartPose, o.EndPose));
            AnimationClip fixedClip = Fix(clip, o, outPath);
            Debug.Log(Analyze(fixedClip, o.StartPose, o.EndPose));
            if (Arg(args, "-assign") is string assign)
            {
                if (!Enum.TryParse(assign, true, out MotionAssignTarget target))
                    throw new ArgumentException($"Invalid -assign '{assign}'.");
                Debug.Log("MOTION_FIX assign: " + AnimatorStateAssigner.Assign(fixedClip, target, fixedClip.name, runValidation: true));
            }
            Debug.Log("MOTION_FIX_OK");
        }

        // ---- helpers ----

        public static AnimationClip LoadClip(string path, string clipName)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Missing -clip <Assets/...>");
            AnimationClip clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                .Where(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal))
                .FirstOrDefault(c => clipName == null || c.name == clipName);
            return clip != null ? clip : throw new InvalidOperationException($"No clip '{clipName}' in '{path}'.");
        }

        // The clip of a Base Layer state of the character's Animator Controller (e.g. "Idle", "Sitting").
        public static AnimationClip StatePose(string stateName)
        {
            if (string.IsNullOrWhiteSpace(stateName)) return null;
            AnimatorController controller = AnimatorStateAssigner.LoadController();
            AnimatorState state = controller.layers[0].stateMachine.states.Select(s => s.state).FirstOrDefault(s => s.name == stateName);
            return state?.motion as AnimationClip ?? throw new InvalidOperationException($"State '{stateName}' has no clip.");
        }

        private static List<Track> Sample(AnimationClip clip, out float[] times)
        {
            int frames = Mathf.Max(2, Mathf.RoundToInt(clip.length * Fps) + 1);
            times = new float[frames];
            for (int i = 0; i < frames; i++) times[i] = Mathf.Min(clip.length, i / Fps);
            var tracks = new List<Track>();
            foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
            {
                AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (curve == null) continue;
                var values = new float[frames];
                for (int i = 0; i < frames; i++) values[i] = curve.Evaluate(times[i]);
                tracks.Add(new Track { Binding = binding, Values = values });
            }
            return tracks;
        }

        // Muscle curves ("Spine Front-Back", "LeftHand.Index.1 Stretched", ...), not the body root (RootT/RootQ)
        // or the IK goal curves (LeftFootT.x, RightHandQ.w, ...).
        private static bool IsMuscle(Track t)
        {
            if (t.Binding.type != typeof(Animator)) return false;
            string n = t.Binding.propertyName;
            if (n.StartsWith("Root", StringComparison.Ordinal)) return false;
            return !System.Text.RegularExpressions.Regex.IsMatch(n, @"^(Left|Right)(Foot|Hand)[TQ]\.[xyzw]$");
        }

        private static bool TryRoot(List<Track> tracks, out Track[] rootT, out Track[] rootQ)
        {
            Track Find(string name) => tracks.FirstOrDefault(t => t.Binding.type == typeof(Animator) && t.Binding.propertyName == name);
            rootT = new[] { Find("RootT.x"), Find("RootT.y"), Find("RootT.z") };
            rootQ = new[] { Find("RootQ.x"), Find("RootQ.y"), Find("RootQ.z"), Find("RootQ.w") };
            bool ok = rootT.All(t => t != null) && rootQ.All(t => t != null);
            if (!ok) { rootT = null; rootQ = null; }
            return ok;
        }

        private static Vector3 V(Track[] t, int i) => new Vector3(t[0].Values[i], t[1].Values[i], t[2].Values[i]);
        private static void SetV(Track[] t, int i, Vector3 v) { t[0].Values[i] = v.x; t[1].Values[i] = v.y; t[2].Values[i] = v.z; }
        private static Quaternion Q(Track[] t, int i) => new Quaternion(t[0].Values[i], t[1].Values[i], t[2].Values[i], t[3].Values[i]).normalized;
        private static void SetQ(Track[] t, int i, Quaternion q) { t[0].Values[i] = q.x; t[1].Values[i] = q.y; t[2].Values[i] = q.z; t[3].Values[i] = q.w; }

        private static float Yaw(Quaternion q)
        {
            Vector3 f = Vector3.ProjectOnPlane(q * Vector3.forward, Vector3.up);
            return f.sqrMagnitude < 1e-6f ? 0f : Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }

        private static float UnwrappedTurn(Track[] rootQ, int frames)
        {
            float total = 0f, previous = Yaw(Q(rootQ, 0));
            for (int i = 1; i < frames; i++)
            {
                float yaw = Yaw(Q(rootQ, i));
                total += Mathf.DeltaAngle(previous, yaw);
                previous = yaw;
            }
            return total;
        }

        private static float SecondDiff(float[] v)
        {
            if (v.Length < 3) return 0f;
            float sum = 0f;
            for (int i = 1; i < v.Length - 1; i++) sum += Mathf.Abs(v[i + 1] - 2f * v[i] + v[i - 1]);
            return sum / (v.Length - 2);
        }

        private static float[] MovingAverage(float[] v, int half)
        {
            var result = new float[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                float sum = 0f;
                int n = 0;
                for (int k = Mathf.Max(0, i - half); k <= Mathf.Min(v.Length - 1, i + half); k++) { sum += v[k]; n++; }
                result[i] = sum / n;
            }
            // Keep the first and last frames, so the joins to other states do not move.
            result[0] = v[0];
            result[v.Length - 1] = v[v.Length - 1];
            return result;
        }

        private static float PoseDistance(List<Track> tracks, int frame, AnimationClip pose)
        {
            float sum = 0f;
            int n = 0;
            foreach (Track t in tracks.Where(IsMuscle))
            {
                AnimationCurve reference = AnimationUtility.GetEditorCurve(pose, t.Binding);
                if (reference == null) continue;
                float d = t.Values[frame] - reference.Evaluate(0f);
                sum += d * d;
                n++;
            }
            return n == 0 ? float.NaN : Mathf.Sqrt(sum / n);
        }

        private static void BlendTowards(List<Track> tracks, float[] times, AnimationClip pose, float seconds, bool atStart)
        {
            float length = times[times.Length - 1];
            foreach (Track t in tracks.Where(IsMuscle))
            {
                AnimationCurve reference = AnimationUtility.GetEditorCurve(pose, t.Binding);
                if (reference == null) continue;
                float target = reference.Evaluate(0f);
                for (int i = 0; i < times.Length; i++)
                {
                    float d = atStart ? times[i] : length - times[i];
                    if (d >= seconds) continue;
                    float w = 1f - Mathf.SmoothStep(0f, 1f, d / seconds);   // 1 at the very start/end
                    t.Values[i] = Mathf.Lerp(t.Values[i], target, w);
                }
            }
        }

        private static float Lerp(float[] times, float[] values, float time)
        {
            if (time <= times[0]) return values[0];
            if (time >= times[times.Length - 1]) return values[values.Length - 1];
            float f = time * Fps;
            int i = Mathf.Clamp((int)f, 0, times.Length - 2);
            return Mathf.Lerp(values[i], values[i + 1], f - i);
        }

        private static string Arg(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        private static float F(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    }
}
