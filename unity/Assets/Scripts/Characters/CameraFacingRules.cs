#nullable disable
using System;

namespace Serene.Characters
{
    public static class CameraFacingRules
    {
        public const float MaxSeatedLookYawDegrees = 65f;
        public const float MaxSeatedLookPitchDegrees = 25f;
        public const float StandingTurnSpeedDegreesPerSecond = 300f;
        public const float SeatedLookFadeSeconds = 0.45f;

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

        // Given camera direction in the character's local space (+Z = forward, +X = right, +Y = up),
        // returns clamped yaw (positive = turn right) and pitch (positive = look down, negative = look up).
        public static bool TryComputeSeatedLookAngles(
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
            float rawYaw = (float)(Math.Atan2(localX, localZ) * (180.0 / Math.PI));
            float rawPitch = (float)(-Math.Atan2(localY, horiz) * (180.0 / Math.PI));

            yawDegrees = Clamp(rawYaw, -MaxSeatedLookYawDegrees, MaxSeatedLookYawDegrees);
            pitchDegrees = Clamp(rawPitch, -MaxSeatedLookPitchDegrees, MaxSeatedLookPitchDegrees);
            return true;
        }

        private static float Clamp(float value, float min, float max) =>
            value < min ? min : (value > max ? max : value);
    }
}
