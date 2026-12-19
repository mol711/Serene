#nullable disable
using System;

namespace Serene.Characters
{
    public static class CameraFacingRules
    {
        public const float MaxSeatedLookYawDegrees = 65f;
        public const float MaxSeatedWaveLookYawDegrees = 85f;
        public const float MaxSeatedLookPitchDegrees = 25f;
        public const float MaxStandingWaveHeadYawDegrees = 55f;
        public const float MaxHeadCorrectionYawDegrees = 55f;
        public const float MaxHeadCorrectionPitchDegrees = 35f;
        public const float StandingTurnSpeedDegreesPerSecond = 300f;
        public const float StandingWaveTurnSpeedDegreesPerSecond = 360f;
        public const float SeatedLookFadeSeconds = 0.45f;
        public const float SeatedWaveLookFadeInSeconds = 0.22f;

        public readonly struct UpperBodyLookWeights
        {
            public readonly float SpineYaw;
            public readonly float ChestYaw;
            public readonly float UpperChestYaw;
            public readonly float NeckYaw;
            public readonly float HeadYaw;
            public readonly float NeckPitch;
            public readonly float HeadPitch;

            public UpperBodyLookWeights(
                float spineYaw, float chestYaw, float upperChestYaw,
                float neckYaw, float headYaw,
                float neckPitch, float headPitch)
            {
                SpineYaw = spineYaw;
                ChestYaw = chestYaw;
                UpperChestYaw = upperChestYaw;
                NeckYaw = neckYaw;
                HeadYaw = headYaw;
                NeckPitch = neckPitch;
                HeadPitch = headPitch;
            }
        }

        public static bool IsWaveGestureState(string stateName)
        {
            if (string.IsNullOrWhiteSpace(stateName))
                return false;
            string trimmed = stateName.Trim();
            return string.Equals(trimmed, "Gesture_Wave", StringComparison.Ordinal) ||
                string.Equals(trimmed, "Base Layer.Gesture_Wave", StringComparison.Ordinal);
        }

        public static float ComputeMaxSeatedLookYaw(float waveBlend) =>
            Lerp(MaxSeatedLookYawDegrees, MaxSeatedWaveLookYawDegrees, Clamp(waveBlend, 0f, 1f));

        public static UpperBodyLookWeights ComputeUpperBodyLookWeights(float waveBlend, bool hasUpperChest)
        {
            float t = Clamp(waveBlend, 0f, 1f);
            if (hasUpperChest)
            {
                return new UpperBodyLookWeights(
                    spineYaw: Lerp(0f, 0.20f, t),
                    chestYaw: Lerp(0f, 0.25f, t),
                    upperChestYaw: Lerp(0.20f, 0.25f, t),
                    neckYaw: Lerp(0.35f, 0.15f, t),
                    headYaw: Lerp(0.45f, 0.15f, t),
                    neckPitch: 0.40f,
                    headPitch: 0.60f);
            }

            return new UpperBodyLookWeights(
                spineYaw: Lerp(0f, 0.30f, t),
                chestYaw: Lerp(0.20f, 0.40f, t),
                upperChestYaw: 0f,
                neckYaw: Lerp(0.35f, 0.15f, t),
                headYaw: Lerp(0.45f, 0.15f, t),
                neckPitch: 0.40f,
                headPitch: 0.60f);
        }

        // Computes a unit horizontal direction (dirX, dirZ) from character to camera.
        public static bool TryComputeHorizontalDirection(
            float fromX, float fromZ, float toX, float toZ, out float dirX, out float dirZ)
        {
            float dx = toX - fromX;
            float dz = toZ - fromZ;
            float lenSq = dx * dx + dz * dz;
            if (lenSq <= 1e-6f)
            {
                dirX = 0f;
                dirZ = 0f;
                return false;
            }
            float invLen = (float)(1.0 / Math.Sqrt(lenSq));
            dirX = dx * invLen;
            dirZ = dz * invLen;
            return true;
        }

        // Given a direction in the character's local space (+Z = forward, +X = right, +Y = up),
        // returns unclamped yaw (positive = turn right) and pitch (positive = look down, negative = look up).
        public static bool TryComputeRawLookAngles(
            float localX, float localY, float localZ, out float yawDegrees, out float pitchDegrees)
        {
            float horizSq = localX * localX + localZ * localZ;
            float totalSq = horizSq + localY * localY;
            if (totalSq <= 1e-6f)
            {
                yawDegrees = 0f;
                pitchDegrees = 0f;
                return false;
            }

            float horiz = (float)Math.Sqrt(horizSq);
            yawDegrees = (float)(Math.Atan2(localX, localZ) * (180.0 / Math.PI));
            pitchDegrees = (float)(-Math.Atan2(localY, horiz) * (180.0 / Math.PI));
            return true;
        }

        // Given camera direction in the character's local space (+Z = forward, +X = right, +Y = up),
        // returns yaw and pitch clamped to the given symmetric limits (in degrees).
        public static bool TryComputeLookAngles(
            float localX, float localY, float localZ,
            float maxYawDegrees, float maxPitchDegrees,
            out float yawDegrees, out float pitchDegrees)
        {
            if (!TryComputeRawLookAngles(localX, localY, localZ, out float rawYaw, out float rawPitch))
            {
                yawDegrees = 0f;
                pitchDegrees = 0f;
                return false;
            }

            float yawLimit = Math.Abs(maxYawDegrees);
            float pitchLimit = Math.Abs(maxPitchDegrees);
            yawDegrees = Clamp(rawYaw, -yawLimit, yawLimit);
            pitchDegrees = Clamp(rawPitch, -pitchLimit, pitchLimit);
            return true;
        }

        // Given camera direction in the character's local space (+Z = forward, +X = right, +Y = up),
        // returns clamped yaw (positive = turn right) and pitch (positive = look down, negative = look up).
        public static bool TryComputeSeatedLookAngles(
            float localX, float localY, float localZ, out float yawDegrees, out float pitchDegrees) =>
            TryComputeLookAngles(
                localX, localY, localZ,
                MaxSeatedLookYawDegrees, MaxSeatedLookPitchDegrees,
                out yawDegrees, out pitchDegrees);

        // Computes clamped corrective yaw/pitch deltas from current animated face angles to target angles.
        public static void ComputeHeadCorrection(
            float currentYawDegrees, float currentPitchDegrees,
            float targetYawDegrees, float targetPitchDegrees,
            out float deltaYawDegrees, out float deltaPitchDegrees)
        {
            deltaYawDegrees = Clamp(
                DeltaAngle(currentYawDegrees, targetYawDegrees),
                -MaxHeadCorrectionYawDegrees, MaxHeadCorrectionYawDegrees);
            deltaPitchDegrees = Clamp(
                targetPitchDegrees - currentPitchDegrees,
                -MaxHeadCorrectionPitchDegrees, MaxHeadCorrectionPitchDegrees);
        }

        private static float DeltaAngle(float current, float target)
        {
            float delta = (target - current) % 360f;
            if (delta > 180f) delta -= 360f;
            else if (delta <= -180f) delta += 360f;
            return delta;
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * t;

        private static float Clamp(float value, float min, float max) =>
            value < min ? min : (value > max ? max : value);
    }
}
