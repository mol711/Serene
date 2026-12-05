using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Serene.Editor.MotionImport
{
    public sealed class ClipInspectionStats
    {
        public int FrameCount;
        public int MuscleCurveCount;
        public bool HasRootT;
        public bool HasRootQ;
        public int TotalKeysBefore;
        public int TotalKeysAfter;
        public float MaxMuscleError;
        public float MaxRootTError;
        public float MaxRootQError;
        public float FirstFrameMuscleMin;
        public float FirstFrameMuscleMax;
        public float MiddleFrameMuscleMin;
        public float MiddleFrameMuscleMax;
        public float LastFrameMuscleMin;
        public float LastFrameMuscleMax;
        public float RootTYMin;
        public float RootTYMax;
    }

    /// <summary>
    /// Converts BakedHumanoidMotion into a Humanoid AnimationClip asset (.anim)
    /// with validated muscle property mappings, quaternion continuity, and clip settings (spec 10.2).
    /// </summary>
    public static class HumanoidClipWriter
    {
        public const float MuscleTolerance = 0.001f;
        public const float RootTTolerance = 0.0005f;
        public const float RootQTolerance = 0.0005f;

        private static readonly Regex ValidClipNameRegex = new Regex("^[A-Za-z][A-Za-z0-9_]{0,40}$", RegexOptions.Compiled);

        private static readonly Dictionary<string, string> FingerMuscleMap = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Left Hand (20)
            { "Left Thumb 1 Stretched",  "LeftHand.Thumb.1 Stretched" },
            { "Left Thumb Spread",       "LeftHand.Thumb.Spread" },
            { "Left Thumb 2 Stretched",  "LeftHand.Thumb.2 Stretched" },
            { "Left Thumb 3 Stretched",  "LeftHand.Thumb.3 Stretched" },
            { "Left Index 1 Stretched",  "LeftHand.Index.1 Stretched" },
            { "Left Index Spread",       "LeftHand.Index.Spread" },
            { "Left Index 2 Stretched",  "LeftHand.Index.2 Stretched" },
            { "Left Index 3 Stretched",  "LeftHand.Index.3 Stretched" },
            { "Left Middle 1 Stretched", "LeftHand.Middle.1 Stretched" },
            { "Left Middle Spread",      "LeftHand.Middle.Spread" },
            { "Left Middle 2 Stretched", "LeftHand.Middle.2 Stretched" },
            { "Left Middle 3 Stretched", "LeftHand.Middle.3 Stretched" },
            { "Left Ring 1 Stretched",   "LeftHand.Ring.1 Stretched" },
            { "Left Ring Spread",        "LeftHand.Ring.Spread" },
            { "Left Ring 2 Stretched",   "LeftHand.Ring.2 Stretched" },
            { "Left Ring 3 Stretched",   "LeftHand.Ring.3 Stretched" },
            { "Left Little 1 Stretched", "LeftHand.Little.1 Stretched" },
            { "Left Little Spread",      "LeftHand.Little.Spread" },
            { "Left Little 2 Stretched", "LeftHand.Little.2 Stretched" },
            { "Left Little 3 Stretched", "LeftHand.Little.3 Stretched" },

            // Right Hand (20)
            { "Right Thumb 1 Stretched",  "RightHand.Thumb.1 Stretched" },
            { "Right Thumb Spread",       "RightHand.Thumb.Spread" },
            { "Right Thumb 2 Stretched",  "RightHand.Thumb.2 Stretched" },
            { "Right Thumb 3 Stretched",  "RightHand.Thumb.3 Stretched" },
            { "Right Index 1 Stretched",  "RightHand.Index.1 Stretched" },
            { "Right Index Spread",       "RightHand.Index.Spread" },
            { "Right Index 2 Stretched",  "RightHand.Index.2 Stretched" },
            { "Right Index 3 Stretched",  "RightHand.Index.3 Stretched" },
            { "Right Middle 1 Stretched", "RightHand.Middle.1 Stretched" },
            { "Right Middle Spread",      "RightHand.Middle.Spread" },
            { "Right Middle 2 Stretched", "RightHand.Middle.2 Stretched" },
            { "Right Middle 3 Stretched", "RightHand.Middle.3 Stretched" },
            { "Right Ring 1 Stretched",   "RightHand.Ring.1 Stretched" },
            { "Right Ring Spread",        "RightHand.Ring.Spread" },
            { "Right Ring 2 Stretched",   "RightHand.Ring.2 Stretched" },
            { "Right Ring 3 Stretched",   "RightHand.Ring.3 Stretched" },
            { "Right Little 1 Stretched", "RightHand.Little.1 Stretched" },
            { "Right Little Spread",      "RightHand.Little.Spread" },
            { "Right Little 2 Stretched", "RightHand.Little.2 Stretched" },
            { "Right Little 3 Stretched", "RightHand.Little.3 Stretched" },
        };

        private static readonly HashSet<string> BodyMuscleNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "Spine Front-Back",
            "Spine Left-Right",
            "Spine Twist Left-Right",
            "Chest Front-Back",
            "Chest Left-Right",
            "Chest Twist Left-Right",
            "UpperChest Front-Back",
            "UpperChest Left-Right",
            "UpperChest Twist Left-Right",
            "Upper Chest Front-Back",
            "Upper Chest Left-Right",
            "Upper Chest Twist Left-Right",
            "Neck Nod Down-Up",
            "Neck Tilt Left-Right",
            "Neck Turn Left-Right",
            "Head Nod Down-Up",
            "Head Tilt Left-Right",
            "Head Turn Left-Right",
            "Left Eye Down-Up",
            "Left Eye In-Out",
            "Right Eye Down-Up",
            "Right Eye In-Out",
            "Jaw Close",
            "Jaw Left-Right",
            "Left Upper Leg Front-Back",
            "Left Upper Leg In-Out",
            "Left Upper Leg Twist In-Out",
            "Left Lower Leg Stretch",
            "Left Lower Leg Twist In-Out",
            "Left Foot Up-Down",
            "Left Foot Twist In-Out",
            "Left Toes Up-Down",
            "Right Upper Leg Front-Back",
            "Right Upper Leg In-Out",
            "Right Upper Leg Twist In-Out",
            "Right Lower Leg Stretch",
            "Right Lower Leg Twist In-Out",
            "Right Foot Up-Down",
            "Right Foot Twist In-Out",
            "Right Toes Up-Down",
            "Left Shoulder Down-Up",
            "Left Shoulder Front-Back",
            "Left Arm Down-Up",
            "Left Arm Front-Back",
            "Left Arm Twist In-Out",
            "Left Forearm Stretch",
            "Left Forearm Twist In-Out",
            "Left Hand Down-Up",
            "Left Hand In-Out",
            "Right Shoulder Down-Up",
            "Right Shoulder Front-Back",
            "Right Arm Down-Up",
            "Right Arm Front-Back",
            "Right Arm Twist In-Out",
            "Right Forearm Stretch",
            "Right Forearm Twist In-Out",
            "Right Hand Down-Up",
            "Right Hand In-Out",
        };

        public static bool IsValidClipName(string name)
        {
            return !string.IsNullOrEmpty(name) && ValidClipNameRegex.IsMatch(name);
        }

        public static string MapMuscleName(string humanTraitMuscleName)
        {
            if (string.IsNullOrEmpty(humanTraitMuscleName))
                throw new InvalidOperationException("Encountered empty HumanTrait muscle name.");

            if (FingerMuscleMap.TryGetValue(humanTraitMuscleName, out string mappedFinger))
                return mappedFinger;

            if (BodyMuscleNames.Contains(humanTraitMuscleName))
                return humanTraitMuscleName;

            throw new InvalidOperationException($"Unmapped HumanTrait muscle name: '{humanTraitMuscleName}'.");
        }

        public static string[] BuildAndValidateAllMuscleMappings(bool logToConsole)
        {
            int count = HumanTrait.MuscleCount;
            var mapped = new string[count];
            var sb = logToConsole ? new StringBuilder() : null;
            if (sb != null)
                sb.AppendLine($"[MotionImport] HumanTrait muscle mapping ({count} muscles):");

            for (int i = 0; i < count; i++)
            {
                string src = HumanTrait.MuscleName[i];
                string dst = MapMuscleName(src);
                mapped[i] = dst;
                if (sb != null)
                    sb.AppendLine($"  [{i:D2}] {src} -> {dst}");
            }

            if (sb != null)
                Debug.Log(sb.ToString());

            return mapped;
        }

        public static AnimationClip BuildClip(
            BakedHumanoidMotion baked,
            string clipName,
            bool loopTime,
            out ClipInspectionStats stats)
        {
            if (baked == null || baked.Frames == null || baked.Frames.Length == 0)
                throw new ArgumentException("Baked motion contains no frames.", nameof(baked));
            if (!IsValidClipName(clipName))
                throw new ArgumentException($"Invalid clip name '{clipName}'. Expected ^[A-Za-z][A-Za-z0-9_]{{0,40}}$.", nameof(clipName));

            string[] mappedMuscles = BuildAndValidateAllMuscleMappings(logToConsole: false);
            int frameCount = baked.Frames.Length;
            int muscleCount = mappedMuscles.Length;

            var clip = new AnimationClip
            {
                name = clipName,
                frameRate = baked.FrameRate > 0f ? baked.FrameRate : 30f,
                legacy = false,
            };

            var times = new double[frameCount];
            var rootTx = new double[frameCount];
            var rootTy = new double[frameCount];
            var rootTz = new double[frameCount];
            var rootQx = new double[frameCount];
            var rootQy = new double[frameCount];
            var rootQz = new double[frameCount];
            var rootQw = new double[frameCount];

            var muscleValues = new double[muscleCount][];
            for (int m = 0; m < muscleCount; m++)
                muscleValues[m] = new double[frameCount];

            Quaternion prevQ = Quaternion.identity;
            float rootTYMin = float.PositiveInfinity;
            float rootTYMax = float.NegativeInfinity;

            for (int i = 0; i < frameCount; i++)
            {
                BakedHumanoidFrame f = baked.Frames[i];
                float t = f.Time;
                times[i] = t;

                Vector3 pos = f.BodyPosition;
                Quaternion q = f.BodyRotation;
                float qMagSq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
                q = qMagSq > 1e-8f ? Quaternion.Normalize(q) : Quaternion.identity;
                if (i > 0 && Quaternion.Dot(prevQ, q) < 0f)
                    q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                prevQ = q;

                if (pos.y < rootTYMin) rootTYMin = pos.y;
                if (pos.y > rootTYMax) rootTYMax = pos.y;

                rootTx[i] = pos.x;
                rootTy[i] = pos.y;
                rootTz[i] = pos.z;
                rootQx[i] = q.x;
                rootQy[i] = q.y;
                rootQz[i] = q.z;
                rootQw[i] = q.w;

                for (int m = 0; m < muscleCount; m++)
                {
                    float v = (f.Muscles != null && m < f.Muscles.Length) ? f.Muscles[m] : 0f;
                    muscleValues[m][i] = v;
                }
            }

            // Use a 0.995 safety margin during greedy linear corridor simplification so float32 AnimationCurve evaluation stays <= tolerance.
            double rootTTol = RootTTolerance * 0.995;
            double rootQTol = RootQTolerance * 0.995;
            double muscleTol = MuscleTolerance * 0.995;

            int[] keptRootTx = SimplifyScalarIndices(times, rootTx, rootTTol);
            int[] keptRootTy = SimplifyScalarIndices(times, rootTy, rootTTol);
            int[] keptRootTz = SimplifyScalarIndices(times, rootTz, rootTTol);

            // Share keyframe times across RootQ.x/y/z/w so EnsureQuaternionContinuity does not encounter mismatched key times.
            int[] keptRootQ = SimplifyMultiChannelIndices(times, new[] { rootQx, rootQy, rootQz, rootQw }, rootQTol);

            SetReducedLinearCurve(clip, "RootT.x", times, rootTx, keptRootTx);
            SetReducedLinearCurve(clip, "RootT.y", times, rootTy, keptRootTy);
            SetReducedLinearCurve(clip, "RootT.z", times, rootTz, keptRootTz);
            SetReducedLinearCurve(clip, "RootQ.x", times, rootQx, keptRootQ);
            SetReducedLinearCurve(clip, "RootQ.y", times, rootQy, keptRootQ);
            SetReducedLinearCurve(clip, "RootQ.z", times, rootQz, keptRootQ);
            SetReducedLinearCurve(clip, "RootQ.w", times, rootQw, keptRootQ);

            for (int m = 0; m < muscleCount; m++)
            {
                int[] keptMuscle = SimplifyScalarIndices(times, muscleValues[m], muscleTol);
                SetReducedLinearCurve(clip, mappedMuscles[m], times, muscleValues[m], keptMuscle);
            }

            clip.EnsureQuaternionContinuity();

            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = loopTime;
            settings.loopBlendOrientation = true;
            settings.loopBlendPositionY = true;
            settings.loopBlendPositionXZ = true;
            settings.keepOriginalOrientation = true;
            settings.keepOriginalPositionY = true;
            settings.keepOriginalPositionXZ = true;
            AnimationUtility.SetAnimationClipSettings(clip, settings);

            int firstIdx = 0;
            int midIdx = frameCount / 2;
            int lastIdx = frameCount - 1;
            GetFrameMuscleRange(baked.Frames[firstIdx], out float firstMin, out float firstMax);
            GetFrameMuscleRange(baked.Frames[midIdx], out float midMin, out float midMax);
            GetFrameMuscleRange(baked.Frames[lastIdx], out float lastMin, out float lastMax);

            stats = InspectSavedClip(
                clip,
                times,
                new[] { rootTx, rootTy, rootTz },
                new[] { rootQx, rootQy, rootQz, rootQw },
                muscleValues,
                mappedMuscles,
                firstMin, firstMax,
                midMin, midMax,
                lastMin, lastMax,
                rootTYMin, rootTYMax,
                frameCount);
            return clip;
        }

        public static AnimationClip SaveClipAsset(
            AnimationClip builtClip,
            string outputFolderAssetPath,
            string clipName,
            out string savedAssetPath)
        {
            if (builtClip == null) throw new ArgumentNullException(nameof(builtClip));
            if (!IsValidClipName(clipName))
                throw new ArgumentException($"Invalid clip name '{clipName}'.", nameof(clipName));

            string normalizedFolder = NormalizeAssetFolderPath(outputFolderAssetPath);
            EnsureAssetFolderExists(normalizedFolder);

            savedAssetPath = $"{normalizedFolder}/{clipName}.anim";
            AnimationClip existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(savedAssetPath);
            AnimationClip result;
            if (existing != null)
            {
                EditorUtility.CopySerialized(builtClip, existing);
                existing.name = clipName;
                EditorUtility.SetDirty(existing);
                UnityEngine.Object.DestroyImmediate(builtClip);
                result = existing;
            }
            else
            {
                AssetDatabase.CreateAsset(builtClip, savedAssetPath);
                result = builtClip;
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            return AssetDatabase.LoadAssetAtPath<AnimationClip>(savedAssetPath) ?? result;
        }

        public static string NormalizeAssetFolderPath(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                return "Assets/Animations/Team";

            string cleaned = folderPath.Replace('\\', '/').Trim().TrimEnd('/');
            if (!cleaned.Equals("Assets", StringComparison.Ordinal) &&
                !cleaned.StartsWith("Assets/", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Output folder must be inside 'Assets/': '{folderPath}'.");
            }
            return cleaned;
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

        private static int[] SimplifyScalarIndices(double[] times, double[] values, double tolerance)
        {
            return SimplifyMultiChannelIndices(times, new[] { values }, tolerance);
        }

        /// <summary>
        /// Greedy O(N) longest-span slope-corridor keyframe reduction.
        /// Always keeps first and last frames; every skipped intermediate point stays within ±tolerance of the linear segment.
        /// </summary>
        private static int[] SimplifyMultiChannelIndices(double[] times, double[][] channels, double tolerance)
        {
            int n = times.Length;
            if (n <= 2)
            {
                var trivial = new int[n];
                for (int i = 0; i < n; i++) trivial[i] = i;
                return trivial;
            }

            int chCount = channels.Length;
            var sMin = new double[chCount];
            var sMax = new double[chCount];
            var kept = new List<int>(Math.Max(2, n / 4)) { 0 };

            int anchor = 0;
            while (anchor < n - 1)
            {
                double t0 = times[anchor];
                for (int c = 0; c < chCount; c++)
                {
                    sMin[c] = double.NegativeInfinity;
                    sMax[c] = double.PositiveInfinity;
                }

                int bestEnd = anchor + 1;
                for (int j = anchor + 1; j < n; j++)
                {
                    double dt = times[j] - t0;
                    if (dt <= 1e-9)
                        continue;

                    bool ok = true;
                    for (int c = 0; c < chCount; c++)
                    {
                        double v0 = channels[c][anchor];
                        double vj = channels[c][j];
                        double slopeActual = (vj - v0) / dt;
                        if (slopeActual < sMin[c] || slopeActual > sMax[c])
                        {
                            ok = false;
                            break;
                        }
                    }
                    if (!ok)
                        break;

                    bestEnd = j;
                    for (int c = 0; c < chCount; c++)
                    {
                        double v0 = channels[c][anchor];
                        double vj = channels[c][j];
                        double low = (vj - tolerance - v0) / dt;
                        double high = (vj + tolerance - v0) / dt;
                        if (low > sMin[c]) sMin[c] = low;
                        if (high < sMax[c]) sMax[c] = high;
                    }
                }

                kept.Add(bestEnd);
                anchor = bestEnd;
            }

            return kept.ToArray();
        }

        private static void SetReducedLinearCurve(
            AnimationClip clip,
            string propertyName,
            double[] times,
            double[] values,
            int[] keptIndices)
        {
            var keys = new Keyframe[keptIndices.Length];
            for (int k = 0; k < keptIndices.Length; k++)
            {
                int idx = keptIndices[k];
                float inTan = 0f;
                float outTan = 0f;
                if (k > 0)
                {
                    int prevIdx = keptIndices[k - 1];
                    double dt = times[idx] - times[prevIdx];
                    inTan = dt > 1e-9 ? (float)((values[idx] - values[prevIdx]) / dt) : 0f;
                }
                if (k + 1 < keptIndices.Length)
                {
                    int nextIdx = keptIndices[k + 1];
                    double dt = times[nextIdx] - times[idx];
                    outTan = dt > 1e-9 ? (float)((values[nextIdx] - values[idx]) / dt) : 0f;
                }

                keys[k] = new Keyframe((float)times[idx], (float)values[idx], inTan, outTan)
                {
                    weightedMode = WeightedMode.None,
                };
            }

            var curve = new AnimationCurve(keys);
            for (int i = 0; i < curve.length; i++)
            {
                AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
                AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
            }
            EditorCurveBinding binding = EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName);
            AnimationUtility.SetEditorCurve(clip, binding, curve);
        }

        private static void GetFrameMuscleRange(BakedHumanoidFrame frame, out float minVal, out float maxVal)
        {
            minVal = float.PositiveInfinity;
            maxVal = float.NegativeInfinity;
            if (frame?.Muscles == null || frame.Muscles.Length == 0)
            {
                minVal = 0f;
                maxVal = 0f;
                return;
            }
            for (int i = 0; i < frame.Muscles.Length; i++)
            {
                float v = frame.Muscles[i];
                if (v < minVal) minVal = v;
                if (v > maxVal) maxVal = v;
            }
        }

        private static float MeasureCurveMaxError(AnimationCurve curve, double[] times, double[] rawValues)
        {
            if (curve == null)
                return float.PositiveInfinity;

            float maxErr = 0f;
            for (int i = 0; i < times.Length; i++)
            {
                float eval = curve.Evaluate((float)times[i]);
                float err = Mathf.Abs(eval - (float)rawValues[i]);
                if (err > maxErr) maxErr = err;
            }
            return maxErr;
        }

        private static ClipInspectionStats InspectSavedClip(
            AnimationClip clip,
            double[] times,
            double[][] rootTValues,
            double[][] rootQValues,
            double[][] muscleValues,
            string[] mappedMuscles,
            float firstMin, float firstMax,
            float midMin, float midMax,
            float lastMin, float lastMax,
            float rootTYMin, float rootTYMax,
            int frameCount)
        {
            EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(clip);
            var curveByProp = new Dictionary<string, AnimationCurve>(bindings.Length, StringComparer.Ordinal);
            bool hasRootT = false;
            bool hasRootQ = false;
            int muscleCurves = 0;
            int totalKeysAfter = 0;

            foreach (EditorCurveBinding b in bindings)
            {
                AnimationCurve c = AnimationUtility.GetEditorCurve(clip, b);
                if (c != null)
                {
                    curveByProp[b.propertyName] = c;
                    totalKeysAfter += c.length;
                }
                if (b.propertyName.StartsWith("RootT.", StringComparison.Ordinal))
                    hasRootT = true;
                else if (b.propertyName.StartsWith("RootQ.", StringComparison.Ordinal))
                    hasRootQ = true;
                else
                    muscleCurves++;
            }

            float maxRootTErr = 0f;
            string[] rootTProps = { "RootT.x", "RootT.y", "RootT.z" };
            for (int c = 0; c < rootTProps.Length; c++)
            {
                curveByProp.TryGetValue(rootTProps[c], out AnimationCurve crv);
                maxRootTErr = Mathf.Max(maxRootTErr, MeasureCurveMaxError(crv, times, rootTValues[c]));
            }

            float maxRootQErr = 0f;
            string[] rootQProps = { "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" };
            for (int c = 0; c < rootQProps.Length; c++)
            {
                curveByProp.TryGetValue(rootQProps[c], out AnimationCurve crv);
                maxRootQErr = Mathf.Max(maxRootQErr, MeasureCurveMaxError(crv, times, rootQValues[c]));
            }

            float maxMuscleErr = 0f;
            for (int m = 0; m < mappedMuscles.Length; m++)
            {
                curveByProp.TryGetValue(mappedMuscles[m], out AnimationCurve crv);
                maxMuscleErr = Mathf.Max(maxMuscleErr, MeasureCurveMaxError(crv, times, muscleValues[m]));
            }

            return new ClipInspectionStats
            {
                FrameCount = frameCount,
                MuscleCurveCount = muscleCurves,
                HasRootT = hasRootT,
                HasRootQ = hasRootQ,
                TotalKeysBefore = frameCount * (7 + mappedMuscles.Length),
                TotalKeysAfter = totalKeysAfter,
                MaxMuscleError = maxMuscleErr,
                MaxRootTError = maxRootTErr,
                MaxRootQError = maxRootQErr,
                FirstFrameMuscleMin = firstMin,
                FirstFrameMuscleMax = firstMax,
                MiddleFrameMuscleMin = midMin,
                MiddleFrameMuscleMax = midMax,
                LastFrameMuscleMin = lastMin,
                LastFrameMuscleMax = lastMax,
                RootTYMin = rootTYMin,
                RootTYMax = rootTYMax,
            };
        }

        public static string FormatStatsSummary(ClipInspectionStats stats, string savedPath)
        {
            long bytes = 0;
            try
            {
                if (!string.IsNullOrEmpty(savedPath) && savedPath.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    string absPath = Path.GetFullPath(Path.Combine(Application.dataPath, savedPath.Substring("Assets/".Length)));
                    if (File.Exists(absPath))
                        bytes = new FileInfo(absPath).Length;
                }
            }
            catch
            {
                bytes = 0;
            }

            float reductionPct = stats.TotalKeysBefore > 0
                ? (1f - (float)stats.TotalKeysAfter / stats.TotalKeysBefore) * 100f
                : 0f;

            return string.Format(
                CultureInfo.InvariantCulture,
                "[MotionImport] Clip stats: saved='{0}', bytes={1}, frames={2}, muscleCurves={3}, hasRootT={4}, hasRootQ={5}, " +
                "keysBefore={6} (yaml={7}), keysAfter={8} (yaml={9}), reduced={10:F2}%, " +
                "maxErrMuscle={11:F6}, maxErrRootT={12:F6}, maxErrRootQ={13:F6}, " +
                "firstMuscle=[{14:F4}, {15:F4}], middleMuscle=[{16:F4}, {17:F4}], lastMuscle=[{18:F4}, {19:F4}], RootT.y=[{20:F4}, {21:F4}]",
                savedPath,
                bytes,
                stats.FrameCount,
                stats.MuscleCurveCount,
                stats.HasRootT,
                stats.HasRootQ,
                stats.TotalKeysBefore,
                stats.TotalKeysBefore * 2,
                stats.TotalKeysAfter,
                stats.TotalKeysAfter * 2,
                reductionPct,
                stats.MaxMuscleError,
                stats.MaxRootTError,
                stats.MaxRootQError,
                stats.FirstFrameMuscleMin,
                stats.FirstFrameMuscleMax,
                stats.MiddleFrameMuscleMin,
                stats.MiddleFrameMuscleMax,
                stats.LastFrameMuscleMin,
                stats.LastFrameMuscleMax,
                stats.RootTYMin,
                stats.RootTYMax);
        }
    }
}
