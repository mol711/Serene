using System;
using System.Collections.Generic;
using Serene.Characters;
using Serene.Display;
using Serene.Shared.Contract;
using UnityEngine;

// Drives autonomous ambient idle behavior in room and wallpaper display modes (serene-idle-behavior §4, §5, §7; tickets I1, I2):
// waits 90 seconds while free, picks a weighted activity (sit_bed / doze / sit_chair / read when Reading_Upper has motion),
// walks and sits through CharacterActionController with ControlledBy.None, and yields immediately to any
// AI command, user action, furniture drag, mascot mode, or ambient.pause.
[DisallowMultipleComponent]
public sealed class AmbientBehavior : MonoBehaviour
{
    public const string BedModelId = "room-bed";
    public const string ChairModelId = "room-chair";
    private const double DozeIdlePollInterval = 0.5;

    private CharacterActionController actions;
    private DozeEffect dozeEffect;
    private UpperBodyOverlay upperBodyOverlay;
    private ReadingProp readingProp;
    private FurnitureEditController furniture;
    private AmbientActivityPicker picker;
    private IdleGesturePicker idleGesturePicker;
    private bool ambientEnabled = true;
    private double startSeconds = AmbientActivityPicker.DefaultStartSeconds;
    private double? fixedIdleGestureSeconds;

    private string currentActivity;
    private string pendingActivity;
    private string targetFurnitureId;
    private double activityEndsAt;
    private double freeSince = -1.0;
    private double nextIdleGestureAt = -1.0;
    private bool restAfterGesture;
    private double nextIdleCheckAt;
    private int requestGeneration;
    private bool wasEditMode;
    private MascotStage mascotStage;
    private readonly List<string> playableIdleGestures = new List<string>(4);

    // Synced from UpperBodyOverlay.HasReadingMotion when an overlay is attached; false when Reading_Upper has no motion.
    public bool HasReadMotion { get; set; }

    public string CurrentActivity => currentActivity;
    public bool IsPaused => picker != null && picker.IsPaused;

    public event Action ActivityChanged;

    // Attaches DozeEffect, ReadingProp and AmbientBehavior to a character (CharacterActionController.Awake and model switches).
    public static AmbientBehavior EnsureOn(GameObject target)
    {
        if (target == null) return null;
        DozeEffect.EnsureOn(target);
        ReadingProp.EnsureOn(target);
        AmbientBehavior existing = target.GetComponent<AmbientBehavior>();
        return existing != null ? existing : target.AddComponent<AmbientBehavior>();
    }

    private void Awake()
    {
        ambientEnabled = AmbientActivityPicker.IsEnabledFromEnv(
            Environment.GetEnvironmentVariable(AmbientActivityPicker.EnabledEnvironmentVariable));
        startSeconds = AmbientActivityPicker.StartSecondsFromEnv(
            Environment.GetEnvironmentVariable(AmbientActivityPicker.StartSecondsEnvironmentVariable));
        fixedIdleGestureSeconds = IdleGesturePicker.IntervalSecondsFromEnv(
            Environment.GetEnvironmentVariable(IdleGesturePicker.IntervalSecondsEnvironmentVariable));
        EnsurePicker();
        actions = GetComponent<CharacterActionController>();
        dozeEffect = DozeEffect.EnsureOn(gameObject);
        readingProp = ReadingProp.EnsureOn(gameObject);
        upperBodyOverlay = GetComponentInChildren<UpperBodyOverlay>();
    }

    private void OnEnable()
    {
        EnsurePicker();
        if (actions == null) actions = GetComponent<CharacterActionController>();
        if (dozeEffect == null) dozeEffect = DozeEffect.EnsureOn(gameObject);
        if (readingProp == null) readingProp = ReadingProp.EnsureOn(gameObject);
        if (upperBodyOverlay == null) upperBodyOverlay = GetComponentInChildren<UpperBodyOverlay>();
        if (actions != null) actions.ExternalActionStarted += OnExternalActionStarted;
        DisplayModeController.Changed += OnDisplayModeChanged;
    }

    private void OnDisable()
    {
        if (actions != null) actions.ExternalActionStarted -= OnExternalActionStarted;
        DisplayModeController.Changed -= OnDisplayModeChanged;
        UnbindFurniture();
        StopAmbientState(cancelAmbientWalk: false, notify: false);
    }

    internal void CopyStateFrom(AmbientBehavior source)
    {
        if (source == null) return;
        EnsurePicker();
        ambientEnabled = source.ambientEnabled;
        startSeconds = source.startSeconds;
        fixedIdleGestureSeconds = source.fixedIdleGestureSeconds;
        HasReadMotion = source.HasReadMotion;
        if (source.picker != null) picker.CopyStateFrom(source.picker);
        if (source.idleGesturePicker != null) idleGesturePicker.CopyStateFrom(source.idleGesturePicker);
        nextIdleGestureAt = -1.0;
    }

    // Stops ambient behavior and pauses new starts for `seconds` (0 clears the pause).
    // Leaves the character seated where they are (serene-idle-behavior §4.3, message-contract §5.12).
    public void Pause(int seconds)
    {
        EnsurePicker();
        picker.Pause(seconds);
        StopAmbientState(cancelAmbientWalk: true, notify: true);
        Debug.Log(seconds > 0 ? $"[Ambient] paused for {seconds} s" : "[Ambient] pause cleared", this);
    }

    // Dev key 8 (serene-idle-behavior §7): starts the next ambient activity immediately without waiting.
    public bool TriggerNextNow()
    {
        EnsurePicker();
        EnsureFurnitureBound();
        if (MascotRuntime.IsActive || actions == null || furniture == null ||
            furniture.IsLoadingLayout || furniture.IsDraggingFurniture)
            return false;
        if (!actions.CanStartChairActions(CharacterAction.Sitting))
            return false;

        picker.Pause(0);
        freeSince = -1.0;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (TryStartNextActivity()) return true;
        }
        return false;
    }

    // Used by SereneRegressionChecks (Editor assembly), so public.
    public void ActivateForTest(string activity)
    {
        EnsurePicker();
        if (dozeEffect == null) dozeEffect = DozeEffect.EnsureOn(gameObject);
        pendingActivity = null;
        if (dozeEffect != null && !dozeEffect.ExternalDrive)
            dozeEffect.SetDozing(string.Equals(activity, AmbientActivities.Doze, StringComparison.Ordinal));
        if (!string.Equals(activity, AmbientActivities.Read, StringComparison.Ordinal))
            HideReadingBookImmediate();
        SetCurrentActivity(activity);
    }

    private void Update()
    {
        if (actions == null) return;
        SyncReadMotionFromOverlay();
        EnsureFurnitureBound();

        if (MascotRuntime.IsActive)
        {
            if (currentActivity != null || pendingActivity != null)
                StopAmbientState(cancelAmbientWalk: false, notify: true);
            freeSince = -1.0;
            UpdateMascotIdleGesture(Time.unscaledTimeAsDouble);
            return;
        }

        bool editMode = furniture != null && furniture.IsEditMode;
        if (editMode && !wasEditMode)
        {
            StopAmbientState(cancelAmbientWalk: true, notify: true);
        }
        wasEditMode = editMode;

        double now = Time.unscaledTimeAsDouble;

        if (pendingActivity != null)
        {
            if (actions.CurrentControlledBy != ControlledBy.None)
                StopAmbientState(cancelAmbientWalk: false, notify: true);
            return;
        }

        if (currentActivity != null)
        {
            UpdateActiveActivity(now);
            return;
        }

        AmbientAvailability availability = CaptureAvailability();
        if (!picker.IsFree(availability))
        {
            freeSince = -1.0;
            nextIdleGestureAt = -1.0;
            restAfterGesture = false;
            return;
        }

        if (freeSince < 0.0)
            freeSince = now;

        double untilActivity = startSeconds - (now - freeSince);
        if (untilActivity <= 0.0)
        {
            if (actions.IsAmbientGesturing) return;
            freeSince = -1.0;
            nextIdleGestureAt = -1.0;
            TryStartNextActivity();
            restAfterGesture = false;
            return;
        }

        if (actions.IsStandingIdle && !restAfterGesture && untilActivity > 7.0)
            TryStepIdleGesture(now, untilActivity);
        else
            nextIdleGestureAt = -1.0;
    }

    private void UpdateActiveActivity(double now)
    {
        if (!actions.IsSeatedIdle ||
            !string.Equals(actions.CurrentControlledBy, ControlledBy.None, StringComparison.Ordinal) ||
            !string.Equals(actions.SeatFurnitureId, targetFurnitureId, StringComparison.Ordinal))
        {
            StopAmbientState(cancelAmbientWalk: false, notify: true);
            return;
        }

        if (string.Equals(currentActivity, AmbientActivities.Doze, StringComparison.Ordinal) && now >= nextIdleCheckAt)
        {
            nextIdleCheckAt = now + DozeIdlePollInterval;
            double pcIdle = MascotWindowNative.IdleSeconds();
            if (AmbientActivityPicker.ShouldWakeFromDoze(pcIdle))
            {
                if (dozeEffect != null && !dozeEffect.ExternalDrive) dozeEffect.SetDozing(false);
                picker.RecordStarted(AmbientActivities.SitBed);
                SetCurrentActivity(AmbientActivities.SitBed);
                Debug.Log("[Ambient] woke up from doze -> sit_bed", this);
            }
        }

        if (now < activityEndsAt) return;

        AmbientAvailability availability = CaptureAvailability();
        if (!picker.IsFree(availability) || !TryStartNextActivity())
            StopAmbientState(cancelAmbientWalk: false, notify: true);
    }

    private bool TryStartNextActivity()
    {
        if (actions == null || furniture == null || furniture.IsLoadingLayout ||
            !actions.CanStartChairActions(CharacterAction.Sitting))
            return false;

        SyncReadMotionFromOverlay();

        string bedId = FindSeatFurnitureIdByModel(BedModelId);
        string chairId = FindSeatFurnitureIdByModel(ChairModelId);
        double pcIdle = MascotWindowNative.IdleSeconds();

        // A sleepy gesture leads into a rest on the bed. Resolve the furniture again in case the
        // layout changed in the meantime. Dozing still requires an idle PC.
        bool rest = restAfterGesture && bedId != null;
        if (!picker.TryPick(bedId, rest ? null : chairId, pcIdle, !rest && HasReadMotion, out AmbientPick pick, currentActivity))
            return false;

        ResolvedSeatPlan plan = SeatPathResolver.Resolve(
            actions,
            furniture.ActiveFurniture,
            pick.TargetFurnitureId,
            stayIfAlreadySeated: actions.IsSeatedIdle);

        if (!plan.Succeeded)
        {
            picker.BanFurniture(pick.TargetFurnitureId);
            Debug.Log($"[Ambient] could not reach '{pick.TargetFurnitureId}' ({plan.FailureReason}); banned for 10 min.", this);

            // Spec D6: `read` prefers the bed, falling back to the desk chair if the bed cannot be used.
            if (string.Equals(pick.Activity, AmbientActivities.Read, StringComparison.Ordinal) &&
                !string.IsNullOrEmpty(chairId) &&
                !string.Equals(pick.TargetFurnitureId, chairId, StringComparison.Ordinal))
            {
                plan = SeatPathResolver.Resolve(
                    actions,
                    furniture.ActiveFurniture,
                    chairId,
                    stayIfAlreadySeated: actions.IsSeatedIdle);
                if (plan.Succeeded)
                {
                    pick = new AmbientPick(pick.Activity, chairId, pick.DurationSeconds);
                }
                else
                {
                    picker.BanFurniture(chairId);
                    Debug.Log($"[Ambient] could not reach fallback chair '{chairId}' ({plan.FailureReason}); banned for 10 min.", this);
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        if (plan.AlreadySeated)
        {
            picker.RecordStarted(pick.Activity);
            ActivateActivity(pick.Activity, pick.TargetFurnitureId, pick.DurationSeconds);
            return true;
        }

        if (dozeEffect != null && !dozeEffect.ExternalDrive) dozeEffect.SetDozing(false);
        HideReadingBookImmediate();
        SetCurrentActivity(null);
        pendingActivity = pick.Activity;
        targetFurnitureId = pick.TargetFurnitureId;
        int generation = ++requestGeneration;

        bool started = actions.TryStartChairCommand(
            plan.Chair,
            CharacterAction.Sitting,
            plan.Corners,
            plan.Hips,
            plan.Approach,
            plan.Forward,
            furniture.ActiveFurniture,
            () => furniture != null && furniture.IsDraggingFurniture,
            workDisplay: null,
            controller: ControlledBy.None,
            outcome: (status, reason) => OnSeatOutcome(generation, pick, status, reason));

        if (!started)
        {
            pendingActivity = null;
            targetFurnitureId = null;
            picker.BanFurniture(pick.TargetFurnitureId);
            return false;
        }

        Debug.Log($"[Ambient] moving to '{pick.TargetFurnitureId}' for {pick.Activity}", this);
        return true;
    }

    private void OnSeatOutcome(int generation, AmbientPick pick, string status, string reason)
    {
        if (generation != requestGeneration || pendingActivity == null) return;
        pendingActivity = null;

        if (!string.Equals(status, ResultStatus.Completed, StringComparison.Ordinal))
        {
            targetFurnitureId = null;
            freeSince = -1.0;
            if (string.Equals(reason, ResultReasons.NoPath, StringComparison.Ordinal) ||
                string.Equals(reason, ResultReasons.LayoutChanged, StringComparison.Ordinal) ||
                string.Equals(reason, ResultReasons.NotPossible, StringComparison.Ordinal))
            {
                picker.BanFurniture(pick.TargetFurnitureId);
            }
            return;
        }

        if (MascotRuntime.IsActive || picker.IsPaused || actions == null ||
            !string.Equals(actions.CurrentControlledBy, ControlledBy.None, StringComparison.Ordinal) ||
            !actions.IsSeatedIdle ||
            !string.Equals(actions.SeatFurnitureId, pick.TargetFurnitureId, StringComparison.Ordinal))
        {
            targetFurnitureId = null;
            freeSince = -1.0;
            return;
        }

        string resolvedActivity = pick.Activity;
        if (string.Equals(resolvedActivity, AmbientActivities.Doze, StringComparison.Ordinal) &&
            AmbientActivityPicker.ShouldWakeFromDoze(MascotWindowNative.IdleSeconds()))
        {
            resolvedActivity = AmbientActivities.SitBed;
        }

        picker.RecordStarted(resolvedActivity);
        ActivateActivity(resolvedActivity, pick.TargetFurnitureId, pick.DurationSeconds);
    }

    private void ActivateActivity(string activity, string furnitureId, double durationSeconds)
    {
        double now = Time.unscaledTimeAsDouble;
        pendingActivity = null;
        targetFurnitureId = furnitureId;
        activityEndsAt = now + durationSeconds;
        nextIdleCheckAt = now + DozeIdlePollInterval;
        if (dozeEffect != null && !dozeEffect.ExternalDrive)
            dozeEffect.SetDozing(string.Equals(activity, AmbientActivities.Doze, StringComparison.Ordinal));
        if (!string.Equals(activity, AmbientActivities.Read, StringComparison.Ordinal))
            HideReadingBookImmediate();
        SetCurrentActivity(activity);
        Debug.Log($"[Ambient] started {activity} on '{furnitureId}' for {durationSeconds:0} s", this);
    }

    private void OnExternalActionStarted()
    {
        StopAmbientState(cancelAmbientWalk: false, notify: true);
    }

    private void OnDisplayModeChanged()
    {
        if (MascotRuntime.IsActive)
            StopAmbientState(cancelAmbientWalk: false, notify: true);
    }

    private void OnFurnitureDraggingChanged(bool dragging)
    {
        if (dragging)
            StopAmbientState(cancelAmbientWalk: true, notify: true);
    }

    private void StopAmbientState(bool cancelAmbientWalk, bool notify)
    {
        requestGeneration++;
        bool shouldCancelWalk = cancelAmbientWalk &&
            pendingActivity != null &&
            actions != null &&
            !actions.IsSeatedIdle &&
            actions.CurrentAction == CharacterAction.Walking &&
            string.Equals(actions.CurrentControlledBy, ControlledBy.None, StringComparison.Ordinal);

        pendingActivity = null;
        targetFurnitureId = null;
        freeSince = -1.0;
        nextIdleGestureAt = -1.0;
        restAfterGesture = false;
        if (cancelAmbientWalk)
            actions?.CancelAmbientGesture();
        if (dozeEffect != null && !dozeEffect.ExternalDrive)
            dozeEffect.SetDozing(false);
        HideReadingBookImmediate();

        if (notify)
            SetCurrentActivity(null);
        else
            currentActivity = null;

        if (shouldCancelWalk)
            actions.TryStartIdleCommand(ControlledBy.None, null);
    }

    private void SetCurrentActivity(string activity)
    {
        if (string.Equals(currentActivity, activity, StringComparison.Ordinal)) return;
        currentActivity = activity;
        ActivityChanged?.Invoke();
    }

    private void UpdateMascotIdleGesture(double now)
    {
        if (!ambientEnabled || picker.IsPaused || !actions.IsStandingIdle)
        {
            nextIdleGestureAt = -1.0;
            return;
        }

        if (mascotStage == null)
            mascotStage = FindFirstObjectByType<MascotStage>();
        if (mascotStage != null && (mascotStage.IsSleeping || mascotStage.IsGaming))
        {
            nextIdleGestureAt = -1.0;
            return;
        }

        TryStepIdleGesture(now);
    }

    private void TryStepIdleGesture(double now, double? untilActivity = null)
    {
        bool inRoom = untilActivity.HasValue;
        if (nextIdleGestureAt < 0.0)
        {
            nextIdleGestureAt = now + idleGesturePicker.NextDelaySeconds(inRoom);
            return;
        }

        if (now < nextIdleGestureAt)
            return;

        nextIdleGestureAt = -1.0;
        playableIdleGestures.Clear();
        bool aboutToRest = inRoom && untilActivity <= 26.0 &&
            picker.LastActivity != AmbientActivities.SitBed &&
            (AmbientActivityPicker.IsNight(DateTime.Now) ||
             !AmbientActivityPicker.ShouldWakeFromDoze(MascotWindowNative.IdleSeconds())) &&
            FindSeatFurnitureIdByModel(BedModelId) != null;
        string[] defaults = IdleGesturePicker.DefaultGestureStates;
        for (int i = 0; i < defaults.Length; i++)
        {
            if (inRoom && !IdleGesturePicker.FitsRoom(defaults[i], aboutToRest)) continue;
            if (actions.CanPlayAmbientGesture(defaults[i]))
                playableIdleGestures.Add(defaults[i]);
        }

        if (idleGesturePicker.TryPick(playableIdleGestures, out string chosen) &&
            actions.TryStartAmbientGesture(chosen))
        {
            restAfterGesture = inRoom && chosen == "Gesture_Sleepy";
            Debug.Log($"[Ambient] started idle gesture '{chosen}'", this);
        }
    }

    private AmbientAvailability CaptureAvailability()
    {
        bool ambientGesturing = actions.IsAmbientGesturing;
        bool settled = actions.IsStandingFree || actions.IsSettledOnSeat;
        string actionName = ambientGesturing ? CharacterActions.Idle : ToContractAction(actions.CurrentAction);
        return new AmbientAvailability(
            ambientEnabled: ambientEnabled,
            displayMode: DisplayLaunchOptions.Name(DisplayModeController.ShownMode),
            controlledBy: actions.CurrentControlledBy,
            action: actionName,
            isTransitioning: !settled,
            isDraggingFurniture: furniture != null && furniture.IsDraggingFurniture,
            isEditMode: furniture != null && furniture.IsEditMode,
            isLoadingLayout: furniture == null || furniture.IsLoadingLayout);
    }

    private string FindSeatFurnitureIdByModel(string targetModelId)
    {
        if (furniture == null) return null;
        IReadOnlyList<EditableFurniture> active = furniture.ActiveFurniture;
        if (active == null || active.Count == 0) return null;

        string currentSeatId = actions != null ? actions.SeatFurnitureId : null;
        Vector3 startPos = actions != null ? actions.PathStartPosition : transform.position;
        string bestId = null;
        float bestDistanceSq = float.PositiveInfinity;

        for (int i = 0; i < active.Count; i++)
        {
            EditableFurniture item = active[i];
            if (item == null || !item.gameObject.activeInHierarchy || !item.isActiveAndEnabled) continue;
            if (string.IsNullOrEmpty(item.FurnitureId)) continue;
            if (!string.Equals(item.ModelId, targetModelId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!item.TryGetComponent<FurnitureSeat>(out _)) continue;
            if (picker.IsFurnitureBanned(item.FurnitureId)) continue;

            if (string.Equals(item.FurnitureId, currentSeatId, StringComparison.Ordinal))
                return item.FurnitureId;

            float distSq = (item.transform.position - startPos).sqrMagnitude;
            if (distSq < bestDistanceSq)
            {
                bestDistanceSq = distSq;
                bestId = item.FurnitureId;
            }
        }
        return bestId;
    }

    private void EnsureFurnitureBound()
    {
        if (furniture != null) return;
        FurnitureEditController found = FindFirstObjectByType<FurnitureEditController>();
        if (found == null) return;
        furniture = found;
        furniture.FurnitureDraggingChanged += OnFurnitureDraggingChanged;
        wasEditMode = furniture.IsEditMode;
    }

    private void UnbindFurniture()
    {
        if (furniture == null) return;
        furniture.FurnitureDraggingChanged -= OnFurnitureDraggingChanged;
        furniture = null;
    }

    private void SyncReadMotionFromOverlay()
    {
        if (upperBodyOverlay == null)
            upperBodyOverlay = GetComponentInChildren<UpperBodyOverlay>();
        if (upperBodyOverlay != null)
            HasReadMotion = upperBodyOverlay.HasReadingMotion;
    }

    private void HideReadingBookImmediate()
    {
        if (readingProp == null) readingProp = GetComponent<ReadingProp>();
        readingProp?.HideImmediate();
    }

    private void EnsurePicker()
    {
        if (picker == null)
        {
            picker = new AmbientActivityPicker(
                monotonicClock: () => Time.unscaledTimeAsDouble,
                localClock: () => DateTime.Now,
                nextRandom: () => UnityEngine.Random.value);
        }
        if (idleGesturePicker == null)
        {
            idleGesturePicker = new IdleGesturePicker(
                nextRandom: () => UnityEngine.Random.value,
                fixedIntervalSeconds: fixedIdleGestureSeconds);
        }
    }

    private static string ToContractAction(CharacterAction action) => action switch
    {
        CharacterAction.Walking => CharacterActions.Walking,
        CharacterAction.Sitting => CharacterActions.Sitting,
        CharacterAction.Working => CharacterActions.Working,
        CharacterAction.Gesturing => CharacterActions.Gesturing,
        _ => CharacterActions.Idle
    };
}
