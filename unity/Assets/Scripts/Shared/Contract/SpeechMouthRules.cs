#nullable disable
using System.Collections.Generic;

namespace Serene.Shared.Contract
{
    // speech.mouth (contract version 1.7): System Core sends the mouth openness of the speech it is about to play;
    // Unity plays the levels from receipt, one per frameMs, and closes the mouth after the last one.
    public static class SpeechMouthRules
    {
        public const int FrameMs = 50;
        public const int MinFrameMs = 10;
        public const int MaxFrameMs = 1000;
        public const int MaxLevels = 1200; // 60 s at 50 ms

        // Returns null when the arguments are acceptable, else the reason (command.result failed / invalid_args).
        public static string Validate(int? frameMs, IReadOnlyList<float> levels)
        {
            if (levels == null) return "mouthLevels is required";
            if (levels.Count > MaxLevels) return "mouthLevels is too long";
            if (levels.Count == 0) return null;
            if (!frameMs.HasValue || frameMs.Value < MinFrameMs || frameMs.Value > MaxFrameMs) return "mouthFrameMs is out of range";
            for (int i = 0; i < levels.Count; i++)
            {
                float value = levels[i];
                if (float.IsNaN(value) || value < 0f || value > 1f) return "mouthLevels must be between 0 and 1";
            }
            return null;
        }

        // Openness at elapsedMs after receipt: straight line between neighbouring frames, 0 after the end.
        public static float LevelAt(IReadOnlyList<float> levels, int frameMs, double elapsedMs)
        {
            if (levels == null || levels.Count == 0 || frameMs <= 0 ||
                double.IsNaN(elapsedMs) || double.IsInfinity(elapsedMs) || elapsedMs < 0) return 0f;
            double position = elapsedMs / frameMs;
            if (position >= levels.Count) return 0f;
            int index = (int)position;
            float from = levels[index];
            float to = index + 1 < levels.Count ? levels[index + 1] : 0f;
            float t = (float)(position - index);
            return from + (to - from) * t;
        }
    }
}
