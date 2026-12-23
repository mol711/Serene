#nullable disable
using System;
using System.Collections.Generic;
using Serene.Shared.Contract;

namespace Serene.Characters
{
    public readonly struct SeatCandidate
    {
        public SeatCandidate(string furnitureId, bool hasSeat, bool hasValidPose, bool occupied, float distanceSquared)
        {
            FurnitureId = furnitureId;
            HasSeat = hasSeat;
            HasValidPose = hasValidPose;
            Occupied = occupied;
            DistanceSquared = distanceSquared;
        }

        public string FurnitureId { get; }
        public bool HasSeat { get; }
        public bool HasValidPose { get; }
        public bool Occupied { get; }
        public float DistanceSquared { get; }
    }

    public readonly struct SeatSelectionResult
    {
        private SeatSelectionResult(string selectedFurnitureId, string failureReason, bool alreadySeated)
        {
            SelectedFurnitureId = selectedFurnitureId;
            FailureReason = failureReason;
            AlreadySeated = alreadySeated;
        }

        public string SelectedFurnitureId { get; }
        public string FailureReason { get; }
        public bool AlreadySeated { get; }
        public bool Succeeded => SelectedFurnitureId != null;

        public static SeatSelectionResult Success(string furnitureId, bool alreadySeated = false) =>
            new SeatSelectionResult(furnitureId, null, alreadySeated);
        public static SeatSelectionResult Failure(string reason) =>
            new SeatSelectionResult(null, reason, false);
    }

    // Selects a seat candidate for action.sit_at / action.work_at without depending on UnityEngine types.
    public static class SeatCandidateSelector
    {
        public static SeatSelectionResult Select(IReadOnlyList<SeatCandidate> candidates, string requestedFurnitureId,
            Func<string, bool> canReach, string currentSeatFurnitureId = null, bool stayIfAlreadySeated = false)
        {
            if (canReach == null) throw new ArgumentNullException(nameof(canReach));

            if (!string.IsNullOrEmpty(requestedFurnitureId))
            {
                if (candidates != null)
                {
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        SeatCandidate candidate = candidates[i];
                        if (!string.Equals(candidate.FurnitureId, requestedFurnitureId, StringComparison.Ordinal)) continue;
                        if (!candidate.HasSeat || !candidate.HasValidPose)
                            return SeatSelectionResult.Failure(ResultReasons.NotPossible);
                        if (IsOccupiedByOther(candidate, currentSeatFurnitureId))
                            return SeatSelectionResult.Failure(ResultReasons.NoFreeSeat);
                        if (stayIfAlreadySeated && string.Equals(candidate.FurnitureId, currentSeatFurnitureId, StringComparison.Ordinal))
                            return SeatSelectionResult.Success(candidate.FurnitureId, alreadySeated: true);
                        return canReach(candidate.FurnitureId)
                            ? SeatSelectionResult.Success(candidate.FurnitureId)
                            : SeatSelectionResult.Failure(ResultReasons.NoPath);
                    }
                }
                return SeatSelectionResult.Failure(ResultReasons.NotPossible);
            }

            if (candidates == null || candidates.Count == 0)
                return SeatSelectionResult.Failure(ResultReasons.NoFreeSeat);

            if (stayIfAlreadySeated && !string.IsNullOrEmpty(currentSeatFurnitureId))
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    SeatCandidate candidate = candidates[i];
                    if (string.Equals(candidate.FurnitureId, currentSeatFurnitureId, StringComparison.Ordinal) &&
                        candidate.HasSeat && candidate.HasValidPose)
                    {
                        return SeatSelectionResult.Success(candidate.FurnitureId, alreadySeated: true);
                    }
                }
            }

            bool anyFreeSeat = false;
            var validFreeSeats = new List<SeatCandidate>();
            for (int i = 0; i < candidates.Count; i++)
            {
                SeatCandidate candidate = candidates[i];
                if (string.IsNullOrEmpty(candidate.FurnitureId)) continue;
                if (!candidate.HasSeat || IsOccupiedByOther(candidate, currentSeatFurnitureId)) continue;
                anyFreeSeat = true;
                if (!candidate.HasValidPose || float.IsNaN(candidate.DistanceSquared) || float.IsInfinity(candidate.DistanceSquared)) continue;
                validFreeSeats.Add(candidate);
            }

            if (!anyFreeSeat) return SeatSelectionResult.Failure(ResultReasons.NoFreeSeat);
            if (validFreeSeats.Count == 0) return SeatSelectionResult.Failure(ResultReasons.NotPossible);

            validFreeSeats.Sort((a, b) =>
            {
                int cmp = a.DistanceSquared.CompareTo(b.DistanceSquared);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.FurnitureId, b.FurnitureId);
            });

            for (int i = 0; i < validFreeSeats.Count; i++)
            {
                string furnitureId = validFreeSeats[i].FurnitureId;
                if (canReach(furnitureId)) return SeatSelectionResult.Success(furnitureId);
            }

            return SeatSelectionResult.Failure(ResultReasons.NoPath);
        }

        private static bool IsOccupiedByOther(SeatCandidate candidate, string currentSeatFurnitureId) =>
            candidate.Occupied && !string.Equals(candidate.FurnitureId, currentSeatFurnitureId, StringComparison.Ordinal);
    }
}
