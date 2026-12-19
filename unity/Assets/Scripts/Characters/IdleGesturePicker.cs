#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Serene.Characters
{
    // Picks standing ambient idle gestures at random intervals without immediate repeats.
    // No UnityEngine dependency so regression tests can verify every rule deterministically.
    public sealed class IdleGesturePicker
    {
        public static readonly string[] DefaultGestureStates =
        {
            "Gesture_Stretch",
            "Gesture_Sleepy",
            "Gesture_Think",
            "Gesture_Surprise"
        };

        public const string IntervalSecondsEnvironmentVariable = "SERENE_IDLE_GESTURE_SECONDS";
        public const double DefaultMinIntervalSeconds = 12.0;
        public const double DefaultMaxIntervalSeconds = 25.0;

        private readonly Func<double> nextRandom;
        private readonly double? fixedIntervalSeconds;

        public IdleGesturePicker(Func<double> nextRandom = null, double? fixedIntervalSeconds = null)
        {
            if (nextRandom != null)
            {
                this.nextRandom = nextRandom;
            }
            else
            {
                var rng = new Random();
                this.nextRandom = () => rng.NextDouble();
            }

            if (fixedIntervalSeconds.HasValue &&
                !double.IsNaN(fixedIntervalSeconds.Value) &&
                !double.IsInfinity(fixedIntervalSeconds.Value) &&
                fixedIntervalSeconds.Value > 0.0)
            {
                this.fixedIntervalSeconds = fixedIntervalSeconds.Value;
            }
        }

        public string LastGesture { get; private set; }

        public static double? IntervalSecondsFromEnv(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            if (double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
                !double.IsNaN(parsed) && !double.IsInfinity(parsed) && parsed > 0.0)
            {
                return parsed;
            }
            return null;
        }

        public void CopyStateFrom(IdleGesturePicker source)
        {
            if (source == null) return;
            LastGesture = source.LastGesture;
        }

        public double NextDelaySeconds(bool inRoom = false)
        {
            if (fixedIntervalSeconds.HasValue) return fixedIntervalSeconds.Value;
            // A room has its own small gaze and posture changes between the larger standing clips.
            if (inRoom) return 28.0 + 23.0 * ClampUnit(nextRandom());
            return DefaultMinIntervalSeconds +
                   ClampUnit(nextRandom()) * (DefaultMaxIntervalSeconds - DefaultMinIntervalSeconds);
        }

        public static bool FitsRoom(string state, bool aboutToRest) =>
            state == "Gesture_Think" || state == "Gesture_Stretch" ||
            (state == "Gesture_Sleepy" && aboutToRest);

        public bool TryPick(IReadOnlyList<string> availableStates, out string stateName)
        {
            stateName = null;
            if (availableStates == null || availableStates.Count == 0)
                return false;

            var distinct = new List<string>(availableStates.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < availableStates.Count; i++)
            {
                string raw = availableStates[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string trimmed = raw.Trim();
                if (seen.Add(trimmed))
                    distinct.Add(trimmed);
            }

            if (distinct.Count == 0)
                return false;

            List<string> pool = distinct;
            if (distinct.Count >= 2 && !string.IsNullOrEmpty(LastGesture))
            {
                var filtered = new List<string>(distinct.Count);
                for (int i = 0; i < distinct.Count; i++)
                {
                    if (!string.Equals(distinct[i], LastGesture, StringComparison.Ordinal))
                        filtered.Add(distinct[i]);
                }
                if (filtered.Count > 0)
                    pool = filtered;
            }

            int index = Math.Min(pool.Count - 1, (int)(ClampUnit(nextRandom()) * pool.Count));
            stateName = pool[index];
            LastGesture = stateName;
            return true;
        }

        private static double ClampUnit(double value)
        {
            if (double.IsNaN(value) || value <= 0.0) return 0.0;
            if (value >= 1.0) return 0.999999999;
            return value;
        }
    }
}
