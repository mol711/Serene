#nullable disable
using System.Collections.Generic;

namespace Serene.Display
{
    // Engine-free rules of a click on the wallpaper (room.touched, contract version 1.11), so the regression tests can
    // run them without Unity. WallpaperTouch reads the mouse and the room; these decide what counts.
    public static class WallpaperTouchRules
    {
        // Same limits as a click on the mascot (MascotWindowLayout.ClickMaxSeconds): longer or farther is a drag.
        public const float ClickMaxSeconds = 0.5f;
        public const int ClickMaxMovePixels = 6;
        // A target counts when the first thing the ray hits is at most this far in front of it (metres): the papers lie
        // on the desk, so the desk's own collider is hit at almost the same distance.
        public const float OcclusionTolerance = 0.08f;
        // Two clicks on the same target within this time open it once (a double click is not two timers).
        public const float RepeatGuardSeconds = 1.0f;

        public static bool IsClick(float heldSeconds, int movedX, int movedY) =>
            heldSeconds >= 0f && heldSeconds <= ClickMaxSeconds &&
            movedX * movedX + movedY * movedY <= ClickMaxMovePixels * ClickMaxMovePixels;

        public struct Candidate
        {
            public string Target;
            public float Distance;

            public Candidate(string target, float distance)
            {
                Target = target;
                Distance = distance;
            }
        }

        // The nearest target the ray reaches, unless something else is clearly in front of it.
        // firstHitDistance: the distance of the first collider the ray hits, or null when it hits none.
        // firstHitTarget: the target that collider belongs to, or null.
        public static string Pick(IReadOnlyList<Candidate> candidates, float? firstHitDistance, string firstHitTarget)
        {
            string best = null;
            float bestDistance = float.MaxValue;
            if (candidates != null)
                foreach (Candidate candidate in candidates)
                {
                    if (string.IsNullOrEmpty(candidate.Target) || candidate.Distance < 0f) continue;
                    if (candidate.Distance < bestDistance)
                    {
                        best = candidate.Target;
                        bestDistance = candidate.Distance;
                    }
                }
            if (best == null) return null;
            if (firstHitDistance is float hit && firstHitTarget != best && hit + OcclusionTolerance < bestDistance) return null;
            return best;
        }
    }
}
