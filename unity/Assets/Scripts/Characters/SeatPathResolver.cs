using System;
using System.Collections.Generic;
using Serene.Characters;
using UnityEngine;

// Shared seat candidate building and approach/path computation used by both RuntimePipeClient
// (action.sit_at / action.work_at) and AmbientBehavior (ambient sitting).
internal readonly struct ResolvedSeatPlan
{
    public ResolvedSeatPlan(
        bool succeeded,
        bool alreadySeated,
        string failureReason,
        string furnitureId,
        EditableFurniture chair,
        Vector3 hips,
        Vector3 approach,
        Vector3 forward,
        Vector3[] corners)
    {
        Succeeded = succeeded;
        AlreadySeated = alreadySeated;
        FailureReason = failureReason;
        FurnitureId = furnitureId;
        Chair = chair;
        Hips = hips;
        Approach = approach;
        Forward = forward;
        Corners = corners;
    }

    public bool Succeeded { get; }
    public bool AlreadySeated { get; }
    public string FailureReason { get; }
    public string FurnitureId { get; }
    public EditableFurniture Chair { get; }
    public Vector3 Hips { get; }
    public Vector3 Approach { get; }
    public Vector3 Forward { get; }
    public Vector3[] Corners { get; }

    public static ResolvedSeatPlan Failure(string reason) =>
        new ResolvedSeatPlan(false, false, reason, null, null, default, default, default, null);
}

internal static class SeatPathResolver
{
    private readonly struct SeatPose
    {
        public SeatPose(Vector3 hips, Vector3 approach, Vector3 forward)
        {
            Hips = hips;
            Approach = approach;
            Forward = forward;
        }

        public Vector3 Hips { get; }
        public Vector3 Approach { get; }
        public Vector3 Forward { get; }
    }

    public static ResolvedSeatPlan Resolve(
        CharacterActionController actions,
        IReadOnlyList<EditableFurniture> activeFurniture,
        string requestedFurnitureId,
        bool stayIfAlreadySeated)
    {
        var candidates = new List<SeatCandidate>(activeFurniture.Count);
        var chairById = new Dictionary<string, EditableFurniture>(StringComparer.Ordinal);
        var poseById = new Dictionary<string, SeatPose>(StringComparer.Ordinal);
        var seatById = new Dictionary<string, FurnitureSeat>(StringComparer.Ordinal);
        Vector3 startPosition = actions.PathStartPosition;
        string currentSeatId = actions.SeatFurnitureId;

        foreach (EditableFurniture item in activeFurniture)
        {
            if (item == null || !item.gameObject.activeInHierarchy || !item.isActiveAndEnabled || string.IsNullOrEmpty(item.FurnitureId))
                continue;
            if (chairById.ContainsKey(item.FurnitureId)) continue;

            bool hasSeat = item.TryGetComponent(out FurnitureSeat seat);
            bool hasValidPose = false;
            float distanceSq = float.PositiveInfinity;
            if (hasSeat && seat.TryGetPose(out Vector3 hips, out Vector3 approach, out Vector3 forward))
            {
                hasValidPose = true;
                distanceSq = (approach - startPosition).sqrMagnitude;
                poseById.Add(item.FurnitureId, new SeatPose(hips, approach, forward));
                seatById.Add(item.FurnitureId, seat);
            }
            bool occupied = item.FurnitureId == currentSeatId;

            chairById.Add(item.FurnitureId, item);
            candidates.Add(new SeatCandidate(item.FurnitureId, hasSeat, hasValidPose, occupied, distanceSq));
        }

        Vector3[] matchedCorners = null;
        bool CanReach(string id)
        {
            if (!poseById.TryGetValue(id, out SeatPose pose)) return false;
            // Front first, then the seat's side approaches (only when the front is blocked).
            if (!actions.TryFindSeatApproachFromStart(seatById[id], activeFurniture, out Vector3 approach,
                    out Vector3[] corners)) return false;
            poseById[id] = new SeatPose(pose.Hips, approach, pose.Forward);
            matchedCorners = corners;
            return true;
        }

        SeatSelectionResult selection = SeatCandidateSelector.Select(candidates, requestedFurnitureId, CanReach,
            currentSeatId, stayIfAlreadySeated);
        if (!selection.Succeeded)
            return ResolvedSeatPlan.Failure(selection.FailureReason);

        EditableFurniture chair = chairById[selection.SelectedFurnitureId];
        if (selection.AlreadySeated)
        {
            return new ResolvedSeatPlan(true, true, null, selection.SelectedFurnitureId, chair,
                default, default, default, null);
        }

        SeatPose targetPose = poseById[selection.SelectedFurnitureId];
        return new ResolvedSeatPlan(true, false, null, selection.SelectedFurnitureId, chair,
            targetPose.Hips, targetPose.Approach, targetPose.Forward, matchedCorners);
    }
}
