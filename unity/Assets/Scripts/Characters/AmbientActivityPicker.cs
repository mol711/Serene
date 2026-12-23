#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Serene.Shared.Contract;

namespace Serene.Characters
{
    // Snapshot of the conditions checked by serene-idle-behavior §4.1 ("is free").
    public readonly struct AmbientAvailability
    {
        public AmbientAvailability(
            bool ambientEnabled,
            string displayMode,
            string controlledBy,
            string action,
            bool isTransitioning,
            bool isDraggingFurniture,
            bool isEditMode,
            bool isLoadingLayout = false)
        {
            AmbientEnabled = ambientEnabled;
            DisplayMode = displayMode;
            ControlledBy = controlledBy;
            Action = action;
            IsTransitioning = isTransitioning;
            IsDraggingFurniture = isDraggingFurniture;
            IsEditMode = isEditMode;
            IsLoadingLayout = isLoadingLayout;
        }

        public bool AmbientEnabled { get; }
        public string DisplayMode { get; }
        public string ControlledBy { get; }
        public string Action { get; }
        public bool IsTransitioning { get; }
        public bool IsDraggingFurniture { get; }
        public bool IsEditMode { get; }
        public bool IsLoadingLayout { get; }
    }

    public readonly struct AmbientPick
    {
        public AmbientPick(string activity, string targetFurnitureId, double durationSeconds)
        {
            Activity = activity;
            TargetFurnitureId = targetFurnitureId;
            DurationSeconds = durationSeconds;
        }

        public string Activity { get; }
        public string TargetFurnitureId { get; }
        public double DurationSeconds { get; }
    }

    // Pure logic for ambient idle scheduling (serene-idle-behavior §4.1, §4.2, §7; ticket I1).
    // No UnityEngine dependency so regression tests can verify every rule deterministically.
    public sealed class AmbientActivityPicker
    {
        public const string EnabledEnvironmentVariable = "SERENE_AMBIENT";
        public const string StartSecondsEnvironmentVariable = "SERENE_AMBIENT_START_SECONDS";
        public const double DefaultStartSeconds = 90.0;
        public const double DozeMinPcIdleSeconds = 180.0;
        public const double FailureBanSeconds = 600.0;

        public const double SitMinSeconds = 120.0;
        public const double SitMaxSeconds = 240.0;
        public const double DozeMinSeconds = 180.0;
        public const double DozeMaxSeconds = 360.0;
        public const double ReadMinSeconds = 180.0;
        public const double ReadMaxSeconds = 360.0;

        private readonly struct Candidate
        {
            public readonly string Activity;
            public readonly string TargetFurnitureId;
            public readonly int Weight;
            public readonly double MinSeconds;
            public readonly double MaxSeconds;

            public Candidate(string activity, string targetFurnitureId, int weight, double minSeconds, double maxSeconds)
            {
                Activity = activity;
                TargetFurnitureId = targetFurnitureId;
                Weight = weight;
                MinSeconds = minSeconds;
                MaxSeconds = maxSeconds;
            }
        }

        private readonly Func<double> monotonicClock;
        private readonly Func<DateTime> localClock;
        private readonly Func<double> nextRandom;
        private readonly Dictionary<string, double> bannedUntil = new Dictionary<string, double>(StringComparer.Ordinal);
        private double pausedUntil = double.NegativeInfinity;
        private string lastActivity;

        public AmbientActivityPicker(
            Func<double> monotonicClock = null,
            Func<DateTime> localClock = null,
            Func<double> nextRandom = null)
        {
            this.monotonicClock = monotonicClock ?? DefaultMonotonicSeconds;
            this.localClock = localClock ?? (() => DateTime.Now);
            if (nextRandom != null)
            {
                this.nextRandom = nextRandom;
            }
            else
            {
                var rng = new Random();
                this.nextRandom = () => rng.NextDouble();
            }
        }

        public string LastActivity => lastActivity;
        public bool IsPaused => monotonicClock() < pausedUntil;

        public static bool IsEnabledFromEnv(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return true;
            string trimmed = value.Trim();
            return !string.Equals(trimmed, "0", StringComparison.Ordinal) &&
                   !string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase);
        }

        public static double StartSecondsFromEnv(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return DefaultStartSeconds;
            if (double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
                !double.IsNaN(parsed) && !double.IsInfinity(parsed) && parsed >= 0.0)
            {
                return parsed;
            }
            return DefaultStartSeconds;
        }

        public static bool IsNight(DateTime localTime) => localTime.Hour >= 22 || localTime.Hour < 6;

        public static bool ShouldWakeFromDoze(double pcIdleSeconds) => pcIdleSeconds < DozeMinPcIdleSeconds;

        public void Pause(int seconds)
        {
            if (seconds <= 0)
            {
                pausedUntil = double.NegativeInfinity;
                return;
            }
            pausedUntil = monotonicClock() + seconds;
        }

        public void RecordStarted(string activity)
        {
            lastActivity = activity;
        }

        public void BanFurniture(string furnitureId)
        {
            if (string.IsNullOrEmpty(furnitureId)) return;
            bannedUntil[furnitureId] = monotonicClock() + FailureBanSeconds;
        }

        public bool IsFurnitureBanned(string furnitureId)
        {
            if (string.IsNullOrEmpty(furnitureId)) return false;
            if (!bannedUntil.TryGetValue(furnitureId, out double expiry)) return false;
            if (monotonicClock() < expiry) return true;
            bannedUntil.Remove(furnitureId);
            return false;
        }

        public bool IsFree(AmbientAvailability state)
        {
            if (!state.AmbientEnabled) return false;
            if (!string.Equals(state.DisplayMode, DisplayModes.Room, StringComparison.Ordinal) &&
                !string.Equals(state.DisplayMode, DisplayModes.Wallpaper, StringComparison.Ordinal))
                return false;
            if (!string.Equals(state.ControlledBy, ControlledBy.None, StringComparison.Ordinal))
                return false;
            if (!string.Equals(state.Action, CharacterActions.Idle, StringComparison.Ordinal) &&
                !string.Equals(state.Action, CharacterActions.Sitting, StringComparison.Ordinal))
                return false;
            if (state.IsTransitioning) return false;
            if (state.IsDraggingFurniture || state.IsEditMode || state.IsLoadingLayout) return false;
            if (IsPaused) return false;
            return true;
        }

        public bool TryPick(
            string bedFurnitureId,
            string chairFurnitureId,
            double pcIdleSeconds,
            bool hasReadMotion,
            out AmbientPick pick,
            string currentActivity = null)
        {
            pick = default;
            bool bedAvailable = !string.IsNullOrEmpty(bedFurnitureId) && !IsFurnitureBanned(bedFurnitureId);
            bool chairAvailable = !string.IsNullOrEmpty(chairFurnitureId) && !IsFurnitureBanned(chairFurnitureId);
            string excluded = !string.IsNullOrEmpty(currentActivity) ? currentActivity : lastActivity;
            bool night = IsNight(localClock());

            var candidates = new List<Candidate>(4);
            int totalWeight = 0;

            if (bedAvailable && !string.Equals(excluded, AmbientActivities.SitBed, StringComparison.Ordinal))
            {
                int weight = night ? 2 : 3;
                candidates.Add(new Candidate(AmbientActivities.SitBed, bedFurnitureId, weight, SitMinSeconds, SitMaxSeconds));
                totalWeight += weight;
            }

            if (bedAvailable && pcIdleSeconds >= DozeMinPcIdleSeconds &&
                !string.Equals(excluded, AmbientActivities.Doze, StringComparison.Ordinal))
            {
                int weight = night ? 4 : 1;
                candidates.Add(new Candidate(AmbientActivities.Doze, bedFurnitureId, weight, DozeMinSeconds, DozeMaxSeconds));
                totalWeight += weight;
            }

            if (chairAvailable && !string.Equals(excluded, AmbientActivities.SitChair, StringComparison.Ordinal))
            {
                int weight = night ? 1 : 2;
                candidates.Add(new Candidate(AmbientActivities.SitChair, chairFurnitureId, weight, SitMinSeconds, SitMaxSeconds));
                totalWeight += weight;
            }

            if (hasReadMotion && (bedAvailable || chairAvailable) &&
                !string.Equals(excluded, AmbientActivities.Read, StringComparison.Ordinal))
            {
                int weight = night ? 2 : 4;
                string target = bedAvailable ? bedFurnitureId : chairFurnitureId;
                candidates.Add(new Candidate(AmbientActivities.Read, target, weight, ReadMinSeconds, ReadMaxSeconds));
                totalWeight += weight;
            }

            if (candidates.Count == 0 || totalWeight <= 0)
                return false;

            double roll = ClampUnit(nextRandom()) * totalWeight;
            Candidate chosen = candidates[candidates.Count - 1];
            double cumulative = 0.0;
            for (int i = 0; i < candidates.Count; i++)
            {
                cumulative += candidates[i].Weight;
                if (roll < cumulative)
                {
                    chosen = candidates[i];
                    break;
                }
            }

            double duration = chosen.MinSeconds + ClampUnit(nextRandom()) * (chosen.MaxSeconds - chosen.MinSeconds);
            pick = new AmbientPick(chosen.Activity, chosen.TargetFurnitureId, duration);
            return true;
        }

        public void CopyStateFrom(AmbientActivityPicker source)
        {
            if (source == null) return;
            pausedUntil = source.pausedUntil;
            lastActivity = source.lastActivity;
            bannedUntil.Clear();
            double now = monotonicClock();
            foreach (KeyValuePair<string, double> kv in source.bannedUntil)
            {
                if (now < kv.Value) bannedUntil[kv.Key] = kv.Value;
            }
        }

        private static double ClampUnit(double value)
        {
            if (double.IsNaN(value) || value <= 0.0) return 0.0;
            if (value >= 1.0) return 0.9999999999999999;
            return value;
        }

        private static double DefaultMonotonicSeconds() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    }
}
