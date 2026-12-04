using Serene.Characters;
using Serene.Shared.Contract;

// Tests the Unity-free body command lifecycle and seat selection logic added in A6.
static class ActionCommandTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("action tracker emits accepted then one terminal result", Sync(TrackerSingleTerminal)),
        ("action tracker supersedes active command and ignores stale tokens", Sync(TrackerSupersedes)),
        ("action tracker FailImmediate does not cancel active command", Sync(TrackerFailImmediate)),
        ("action tracker CancelActive and CancelActiveIfAgent respect ownership", Sync(TrackerCancelOwnership)),
        ("action tracker Reset suppresses pending terminal emission", Sync(TrackerReset)),
        ("seat selector auto-picks nearest reachable free seat", Sync(SeatAutoSelection)),
        ("seat selector reports no_free_seat, not_possible and no_path", Sync(SeatAutoFailures)),
        ("seat selector validates requested furnitureId", Sync(SeatRequestedId)),
        ("seat selector stays seated on current seat for sit_at", Sync(SeatStayOnCurrentSeatForSit)),
        ("seat selector treats current seat as free for work_at", Sync(SeatReuseCurrentSeatForWork)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void TrackerSingleTerminal()
    {
        var emitted = new List<BodyCommandResult>();
        var tracker = new BodyCommandTracker(emitted.Add);

        int token = tracker.Begin("cmd-1", "corr-1", isAgent: true, furnitureId: "chair-01");
        Check(tracker.HasActive && tracker.ActiveIsAgent && tracker.ActiveCommandId == "cmd-1");
        Check(tracker.Complete(token));
        Check(!tracker.HasActive && !tracker.ActiveIsAgent);

        // Duplicate completions, cancels or fails must never emit a second terminal result.
        Check(!tracker.Complete(token));
        Check(!tracker.Cancel(token, ResultReasons.UserOverride));
        Check(!tracker.Fail(token, ResultReasons.NotPossible));
        Check(!tracker.CancelActive(ResultReasons.LayoutChanged));

        Check(emitted.Count == 2);
        Check(emitted[0].Status == ResultStatus.Accepted && emitted[0].FurnitureId == "chair-01" && emitted[0].CorrelationId == "corr-1");
        Check(emitted[1].Status == ResultStatus.Completed && emitted[1].FurnitureId == "chair-01" && emitted[1].Reason == null);
    }

    static void TrackerSupersedes()
    {
        var emitted = new List<BodyCommandResult>();
        var tracker = new BodyCommandTracker(emitted.Add);

        int first = tracker.Begin("cmd-1", "corr-1", isAgent: true, furnitureId: "chair-01");
        int second = tracker.Begin("cmd-2", "corr-2", isAgent: false, furnitureId: null);

        // Old token cannot affect the new command.
        Check(!tracker.Complete(first));
        Check(!tracker.Cancel(first, ResultReasons.UserOverride));
        Check(tracker.HasActive && !tracker.ActiveIsAgent && tracker.ActiveCommandId == "cmd-2");

        Check(tracker.Complete(second));
        Check(emitted.Count == 4);
        Check(emitted[0].CommandId == "cmd-1" && emitted[0].Status == ResultStatus.Accepted && emitted[0].FurnitureId == "chair-01");
        Check(emitted[1].CommandId == "cmd-1" && emitted[1].Status == ResultStatus.Cancelled && emitted[1].Reason == ResultReasons.Superseded && emitted[1].FurnitureId == "chair-01");
        Check(emitted[2].CommandId == "cmd-2" && emitted[2].Status == ResultStatus.Accepted && emitted[2].FurnitureId == null);
        Check(emitted[3].CommandId == "cmd-2" && emitted[3].Status == ResultStatus.Completed);
    }

    static void TrackerFailImmediate()
    {
        var emitted = new List<BodyCommandResult>();
        var tracker = new BodyCommandTracker(emitted.Add);

        int active = tracker.Begin("cmd-1", "corr-1", isAgent: true, furnitureId: "chair-01");
        tracker.FailImmediate("cmd-bad", "corr-bad", ResultReasons.NoFreeSeat);

        Check(tracker.HasActive && tracker.ActiveCommandId == "cmd-1");
        Check(tracker.CancelActive(ResultReasons.LayoutChanged));

        Check(emitted.Count == 3);
        Check(emitted[1].CommandId == "cmd-bad" && emitted[1].Status == ResultStatus.Failed && emitted[1].Reason == ResultReasons.NoFreeSeat && emitted[1].FurnitureId == null);
        Check(emitted[2].CommandId == "cmd-1" && emitted[2].Status == ResultStatus.Cancelled && emitted[2].Reason == ResultReasons.LayoutChanged);
    }

    static void TrackerCancelOwnership()
    {
        var emitted = new List<BodyCommandResult>();
        var tracker = new BodyCommandTracker(emitted.Add);

        tracker.Begin("user-cmd", null, isAgent: false, furnitureId: "chair-01");
        Check(!tracker.CancelActiveIfAgent(ResultReasons.Superseded), "agent.stopped must not cancel user action");
        Check(tracker.HasActive);
        Check(tracker.CancelActive(ResultReasons.UserOverride));
        Check(!tracker.HasActive);

        tracker.Begin("agent-cmd", "c-2", isAgent: true, furnitureId: "chair-02");
        Check(tracker.CancelActiveIfAgent(ResultReasons.Superseded));
        Check(!tracker.HasActive);
        Check(!tracker.CancelActiveIfAgent(ResultReasons.Superseded));

        Check(emitted.Count == 4);
        Check(emitted[1].CommandId == "user-cmd" && emitted[1].Status == ResultStatus.Cancelled && emitted[1].Reason == ResultReasons.UserOverride);
        Check(emitted[3].CommandId == "agent-cmd" && emitted[3].Status == ResultStatus.Cancelled && emitted[3].Reason == ResultReasons.Superseded);
    }

    static void TrackerReset()
    {
        var emitted = new List<BodyCommandResult>();
        var tracker = new BodyCommandTracker(emitted.Add);

        int token = tracker.Begin("cmd-1", null, isAgent: true);
        tracker.Reset();
        Check(!tracker.HasActive && !tracker.Complete(token) && emitted.Count == 1);
    }

    static void SeatAutoSelection()
    {
        var candidates = new List<SeatCandidate>
        {
            new("desk-01", hasSeat: false, hasValidPose: false, occupied: false, distanceSquared: 0.5f),
            new("chair-occupied", hasSeat: true, hasValidPose: true, occupied: true, distanceSquared: 0.2f),
            new("chair-blocked", hasSeat: true, hasValidPose: true, occupied: false, distanceSquared: 1.0f),
            new("chair-far", hasSeat: true, hasValidPose: true, occupied: false, distanceSquared: 9.0f),
            new("chair-mid-b", hasSeat: true, hasValidPose: true, occupied: false, distanceSquared: 4.0f),
            new("chair-mid-a", hasSeat: true, hasValidPose: true, occupied: false, distanceSquared: 4.0f),
        };

        var probed = new List<string>();
        SeatSelectionResult result = SeatCandidateSelector.Select(candidates, null, id =>
        {
            probed.Add(id);
            return id != "chair-blocked";
        });

        Check(result.Succeeded && result.SelectedFurnitureId == "chair-mid-a", "Got " + result.SelectedFurnitureId);
        // Stops as soon as a reachable candidate is found, using ordinal tie-break on equal distances.
        Check(probed.SequenceEqual(new[] { "chair-blocked", "chair-mid-a" }));
    }

    static void SeatAutoFailures()
    {
        SeatSelectionResult empty = SeatCandidateSelector.Select(Array.Empty<SeatCandidate>(), null, _ => true);
        Check(!empty.Succeeded && empty.FailureReason == ResultReasons.NoFreeSeat);

        SeatSelectionResult allOccupied = SeatCandidateSelector.Select(new[]
        {
            new SeatCandidate("desk-01", false, false, false, 1f),
            new SeatCandidate("chair-01", true, true, true, 1f),
        }, null, _ => true);
        Check(!allOccupied.Succeeded && allOccupied.FailureReason == ResultReasons.NoFreeSeat);

        SeatSelectionResult invalidPose = SeatCandidateSelector.Select(new[]
        {
            new SeatCandidate("chair-01", true, false, false, float.PositiveInfinity),
        }, null, _ => true);
        Check(!invalidPose.Succeeded && invalidPose.FailureReason == ResultReasons.NotPossible);

        SeatSelectionResult noPath = SeatCandidateSelector.Select(new[]
        {
            new SeatCandidate("chair-01", true, true, false, 1f),
            new SeatCandidate("chair-02", true, true, false, 2f),
        }, null, _ => false);
        Check(!noPath.Succeeded && noPath.FailureReason == ResultReasons.NoPath);
    }

    static void SeatRequestedId()
    {
        var candidates = new[]
        {
            new SeatCandidate("desk-01", hasSeat: false, hasValidPose: false, occupied: false, distanceSquared: 1f),
            new SeatCandidate("chair-bad-pose", hasSeat: true, hasValidPose: false, occupied: false, distanceSquared: 1f),
            new SeatCandidate("chair-busy", hasSeat: true, hasValidPose: true, occupied: true, distanceSquared: 1f),
            new SeatCandidate("chair-blocked", hasSeat: true, hasValidPose: true, occupied: false, distanceSquared: 2f),
            new SeatCandidate("chair-ok", hasSeat: true, hasValidPose: true, occupied: false, distanceSquared: 5f),
        };

        bool Reachable(string id) => id != "chair-blocked";

        Check(SeatCandidateSelector.Select(candidates, "missing", Reachable).FailureReason == ResultReasons.NotPossible);
        Check(SeatCandidateSelector.Select(candidates, "desk-01", Reachable).FailureReason == ResultReasons.NotPossible);
        Check(SeatCandidateSelector.Select(candidates, "chair-bad-pose", Reachable).FailureReason == ResultReasons.NotPossible);
        Check(SeatCandidateSelector.Select(candidates, "chair-busy", Reachable).FailureReason == ResultReasons.NoFreeSeat);
        Check(SeatCandidateSelector.Select(candidates, "chair-blocked", Reachable).FailureReason == ResultReasons.NoPath);

        SeatSelectionResult ok = SeatCandidateSelector.Select(candidates, "chair-ok", Reachable);
        Check(ok.Succeeded && ok.SelectedFurnitureId == "chair-ok");
    }

    static void SeatStayOnCurrentSeatForSit()
    {
        var candidates = new[]
        {
            new SeatCandidate("chair-01", hasSeat: true, hasValidPose: true, occupied: true, distanceSquared: 9f),
            new SeatCandidate("chair-02", hasSeat: true, hasValidPose: true, occupied: false, distanceSquared: 1f),
            new SeatCandidate("chair-other-busy", hasSeat: true, hasValidPose: true, occupied: true, distanceSquared: 0.5f),
        };

        int reachCalls = 0;
        bool Reachable(string id)
        {
            reachCalls++;
            return true;
        }

        SeatSelectionResult autoStay = SeatCandidateSelector.Select(candidates, null, Reachable,
            currentSeatFurnitureId: "chair-01", stayIfAlreadySeated: true);
        Check(autoStay.Succeeded && autoStay.SelectedFurnitureId == "chair-01" && autoStay.AlreadySeated);
        Check(reachCalls == 0, "Staying seated must not run pathfinding");

        SeatSelectionResult explicitStay = SeatCandidateSelector.Select(candidates, "chair-01", Reachable,
            currentSeatFurnitureId: "chair-01", stayIfAlreadySeated: true);
        Check(explicitStay.Succeeded && explicitStay.SelectedFurnitureId == "chair-01" && explicitStay.AlreadySeated);
        Check(reachCalls == 0, "Staying on requested current seat must not run pathfinding");

        SeatSelectionResult moveOther = SeatCandidateSelector.Select(candidates, "chair-02", Reachable,
            currentSeatFurnitureId: "chair-01", stayIfAlreadySeated: true);
        Check(moveOther.Succeeded && moveOther.SelectedFurnitureId == "chair-02" && !moveOther.AlreadySeated);
        Check(reachCalls == 1);

        SeatSelectionResult otherBusy = SeatCandidateSelector.Select(candidates, "chair-other-busy", Reachable,
            currentSeatFurnitureId: "chair-01", stayIfAlreadySeated: true);
        Check(!otherBusy.Succeeded && otherBusy.FailureReason == ResultReasons.NoFreeSeat);
    }

    static void SeatReuseCurrentSeatForWork()
    {
        var singleChair = new[]
        {
            new SeatCandidate("chair-01", hasSeat: true, hasValidPose: true, occupied: true, distanceSquared: 2f),
        };

        var probed = new List<string>();
        SeatSelectionResult autoWork = SeatCandidateSelector.Select(singleChair, null, id =>
        {
            probed.Add(id);
            return true;
        }, currentSeatFurnitureId: "chair-01", stayIfAlreadySeated: false);
        Check(autoWork.Succeeded && autoWork.SelectedFurnitureId == "chair-01" && !autoWork.AlreadySeated);
        Check(probed.SequenceEqual(new[] { "chair-01" }));

        SeatSelectionResult explicitWork = SeatCandidateSelector.Select(singleChair, "chair-01", _ => true,
            currentSeatFurnitureId: "chair-01", stayIfAlreadySeated: false);
        Check(explicitWork.Succeeded && explicitWork.SelectedFurnitureId == "chair-01" && !explicitWork.AlreadySeated);

        SeatSelectionResult blockedWork = SeatCandidateSelector.Select(singleChair, null, _ => false,
            currentSeatFurnitureId: "chair-01", stayIfAlreadySeated: false);
        Check(!blockedWork.Succeeded && blockedWork.FailureReason == ResultReasons.NoPath);
    }
}
