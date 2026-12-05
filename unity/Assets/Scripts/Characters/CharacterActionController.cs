using System.Collections;
using System.Collections.Generic;
using Serene.Shared.Contract;
using UnityEngine;
using UnityEngine.AI;

public sealed class CharacterActionController : MonoBehaviour
{
    private struct PendingChairAction
    {
        public EditableFurniture Chair;
        public Vector3 ChairPosition;
        public Quaternion ChairRotation;
        public Vector3 ChairScale;
        public CharacterAction SeatedAction;
        public IReadOnlyList<EditableFurniture> Furniture;
        public System.Func<bool> IsDraggingFurniture;
        public FurnitureStatusDisplay WorkDisplay;
        public string Controller;

        public bool IsChairUnchanged() =>
            Chair != null && Chair.isActiveAndEnabled &&
            Chair.transform.position == ChairPosition &&
            Chair.transform.rotation == ChairRotation &&
            Chair.transform.lossyScale == ChairScale;
    }

    [SerializeField] private CharacterAnimationSettings animations = new CharacterAnimationSettings();
    [SerializeField] private Transform[] walkableFloors;
    [SerializeField] private string legacyFloorNamePrefix = "floorFull";
    [SerializeField, Min(0.01f)] private float movementSpeed = 1.1f;
    [SerializeField, Min(0.01f)] private float turningSpeed = 540f;
    private CharacterNavigation navigation;
    private int SitDownState => Animator.StringToHash(animations.sitDown);
    private int StandUpState => Animator.StringToHash(animations.standUp);
    [SerializeField] private Transform roomGeometry;
    private Animator animator;
    private Coroutine movement;
    private Vector3 standPosition;
    private bool seated;
    private bool standingUp;
    private FurnitureStatusDisplay activeWorkDisplay;
    private System.Action<string, string> activeOutcome;
    private CharacterAction standUpNextAction = CharacterAction.Idle;
    private string standUpController = ControlledBy.None;
    private PendingChairAction? pendingChair;
    private int nextGesturePreviewIndex;
    public CharacterAnimationSettings AnimationSettings => animations;

    // Reported to System Core as character.action, character.seatFurnitureId and character.controlledBy (message-contract 5.3).
    public CharacterAction CurrentAction { get; private set; } = CharacterAction.Idle;
    public string SeatFurnitureId { get; private set; }
    public string CurrentControlledBy { get; private set; } = ControlledBy.None;
    internal bool IsSeatedIdle => seated && !standingUp && CurrentAction == CharacterAction.Sitting;
    internal bool IsStandingIdle => !seated && !standingUp && movement == null && CurrentAction == CharacterAction.Idle;
    internal Vector3 PathStartPosition => seated || standingUp ? standPosition : transform.position;
    // Raised on the main thread when CurrentAction, SeatFurnitureId, or CurrentControlledBy changes.
    public event System.Action StateChanged;

    private void Awake()
    {
        navigation = new CharacterNavigation(roomGeometry, walkableFloors, legacyFloorNamePrefix);
        animator = GetComponentInChildren<Animator>();
        if (animator != null) animator.applyRootMotion = false;
    }

    internal void CopyConfigurationFrom(CharacterActionController source)
    {
        if (source == null) return;

        CharacterAnimationSettings srcAnim = source.animations ?? new CharacterAnimationSettings();
        animations = new CharacterAnimationSettings
        {
            idle = srcAnim.idle,
            walking = srcAnim.walking,
            sitting = srcAnim.sitting,
            working = srcAnim.working,
            sitDown = srcAnim.sitDown,
            standUp = srcAnim.standUp,
            crossFadeSeconds = srcAnim.crossFadeSeconds
        };
        walkableFloors = source.walkableFloors != null ? (Transform[])source.walkableFloors.Clone() : null;
        legacyFloorNamePrefix = source.legacyFloorNamePrefix;
        movementSpeed = source.movementSpeed;
        turningSpeed = source.turningSpeed;
        roomGeometry = source.roomGeometry;

        navigation = new CharacterNavigation(roomGeometry, walkableFloors, legacyFloorNamePrefix);
        animator = GetComponentInChildren<Animator>();
        if (animator != null) animator.applyRootMotion = false;

        CurrentAction = CharacterAction.Idle;
        SeatFurnitureId = null;
        CurrentControlledBy = ControlledBy.None;
    }

    internal bool CanPlayAction(CharacterAction action) => CanPlayState(animations.StateHash(action));

    internal bool CanStartChairActions(CharacterAction seatedAction) =>
        (seatedAction == CharacterAction.Sitting || seatedAction == CharacterAction.Working) &&
        animator != null && animator.isActiveAndEnabled && animator.isHuman &&
        CanPlayAction(CharacterAction.Walking) && CanPlayAction(seatedAction) && CanPlayState(SitDownState);

    internal bool TryFindPathFromStart(Vector3 destination, IReadOnlyList<EditableFurniture> furniture, out Vector3[] corners) =>
        navigation.TryFindPath(PathStartPosition, destination, furniture, out corners);

    public bool TrySetAction(CharacterAction action) =>
        TrySetActionInternal(action, ControlledBy.User, ResultReasons.UserOverride, null);

    public void CancelWalkAndSit()
    {
        if (movement != null) TrySetAction(CharacterAction.Idle);
    }

    internal bool TryStartIdleCommand(string controller, System.Action<string, string> outcome) =>
        TrySetActionInternal(CharacterAction.Idle, controller, ResultReasons.Superseded, outcome);

    private bool TrySetActionInternal(CharacterAction action, string controller, string interruptReason,
        System.Action<string, string> outcome)
    {
        if (!CanPlayAction(action)) return false;
        string targetController = action == CharacterAction.Idle ? ControlledBy.None : controller;
        if (standingUp)
        {
            FinishActive(ResultStatus.Cancelled, interruptReason);
            pendingChair = null;
            standUpNextAction = action;
            standUpController = targetController;
            activeOutcome = outcome;
            UpdateReportedState(CurrentAction, SeatFurnitureId, controller, updateAction: false, updateSeat: false);
            return true;
        }

        FinishActive(ResultStatus.Cancelled, interruptReason);
        StopMovement();
        FinishWorkDisplay(StatusDisplayState.Ready);
        if (seated)
        {
            pendingChair = null;
            standUpNextAction = action;
            standUpController = targetController;
            activeOutcome = outcome;
            UpdateReportedState(CurrentAction, SeatFurnitureId, controller, updateAction: false, updateSeat: false);
            movement = StartCoroutine(StandUp());
            return true;
        }

        if (!PlayState(animations.StateHash(action))) return false;
        UpdateReportedState(action, SeatFurnitureId, targetController, updateAction: true, updateSeat: false);
        outcome?.Invoke(ResultStatus.Completed, null);
        return true;
    }

    public bool PlayGesture(string stateName) =>
        PlayGestureCore(stateName, ControlledBy.User, ResultReasons.UserOverride, null, allowInterruptGesture: false);

    internal bool CanPlayGesture(string stateName) =>
        IsStandingIdle && TryResolveGestureHash(stateName, out int stateHash) && CanPlayState(stateHash);

    internal bool TryStartGestureCommand(string stateName, string controller, System.Action<string, string> outcome) =>
        PlayGestureCore(stateName, controller, ResultReasons.Superseded, outcome, allowInterruptGesture: false);

    public bool TryPlayNextGesture()
    {
        if (seated || standingUp || (CurrentAction != CharacterAction.Idle && CurrentAction != CharacterAction.Gesturing))
            return false;

        List<string> gestureStates = CollectGestureStateNames();
        if (gestureStates.Count == 0) return false;

        int startIndex = nextGesturePreviewIndex % gestureStates.Count;
        for (int i = 0; i < gestureStates.Count; i++)
        {
            int index = (startIndex + i) % gestureStates.Count;
            if (PlayGestureCore(gestureStates[index], ControlledBy.User, ResultReasons.UserOverride, null, allowInterruptGesture: true))
            {
                nextGesturePreviewIndex = (index + 1) % gestureStates.Count;
                return true;
            }
        }
        return false;
    }

    internal bool TryStartChairAction(EditableFurniture chair, CharacterAction seatedAction,
        IReadOnlyList<EditableFurniture> furniture, System.Func<bool> isDraggingFurniture,
        FurnitureStatusDisplay workDisplay = null)
    {
        if (movement != null && CurrentAction != CharacterAction.Gesturing && CurrentControlledBy != ControlledBy.Agent) return true;
        if (!CanStartChairActions(seatedAction) || chair == null || !chair.isActiveAndEnabled ||
            !chair.TryGetComponent(out FurnitureSeat seat) ||
            !seat.TryGetPose(out Vector3 hipsPosition, out Vector3 approach, out Vector3 forward)) return false;

        if (!TryFindPathFromStart(approach, furniture, out Vector3[] corners)) return false;

        return StartChairActionCore(chair, seatedAction, corners, hipsPosition, approach, forward,
            furniture, isDraggingFurniture, workDisplay, ControlledBy.User, ResultReasons.UserOverride, null);
    }

    internal bool TryStartChairCommand(EditableFurniture chair, CharacterAction seatedAction, Vector3[] precomputedCorners,
        Vector3 hipsPosition, Vector3 approach, Vector3 forward, IReadOnlyList<EditableFurniture> furniture,
        System.Func<bool> isDraggingFurniture, FurnitureStatusDisplay workDisplay, string controller,
        System.Action<string, string> outcome)
    {
        if (!CanStartChairActions(seatedAction) || chair == null || !chair.isActiveAndEnabled ||
            precomputedCorners == null || precomputedCorners.Length == 0) return false;

        return StartChairActionCore(chair, seatedAction, precomputedCorners, hipsPosition, approach, forward,
            furniture, isDraggingFurniture, workDisplay, controller, ResultReasons.Superseded, outcome);
    }

    internal void AdoptSeatedCommand(string controller) =>
        UpdateReportedState(CurrentAction, SeatFurnitureId, controller, updateAction: false, updateSeat: false);

    internal void StopAgentAction()
    {
        if (CurrentControlledBy != ControlledBy.Agent) return;
        FinishActive(ResultStatus.Cancelled, ResultReasons.Superseded);
        pendingChair = null;
        if (standingUp)
        {
            standUpNextAction = CharacterAction.Idle;
            standUpController = ControlledBy.None;
            return;
        }

        StopMovement();
        FinishWorkDisplay(StatusDisplayState.Ready);
        if (seated)
        {
            standUpNextAction = CharacterAction.Idle;
            standUpController = ControlledBy.None;
            movement = StartCoroutine(StandUp());
            return;
        }

        PlayState(animations.StateHash(CharacterAction.Idle));
        UpdateReportedState(CharacterAction.Idle, null, ControlledBy.None, updateAction: true, updateSeat: true);
    }

    private bool StartChairActionCore(EditableFurniture chair, CharacterAction seatedAction, Vector3[] corners,
        Vector3 hipsPosition, Vector3 approach, Vector3 forward, IReadOnlyList<EditableFurniture> furniture,
        System.Func<bool> isDraggingFurniture, FurnitureStatusDisplay workDisplay, string controller,
        string interruptReason, System.Action<string, string> outcome)
    {
        if (standingUp || seated)
        {
            FinishActive(ResultStatus.Cancelled, interruptReason);
            if (!standingUp)
            {
                StopMovement();
                FinishWorkDisplay(StatusDisplayState.Ready);
            }
            pendingChair = new PendingChairAction
            {
                Chair = chair,
                ChairPosition = chair.transform.position,
                ChairRotation = chair.transform.rotation,
                ChairScale = chair.transform.lossyScale,
                SeatedAction = seatedAction,
                Furniture = furniture,
                IsDraggingFurniture = isDraggingFurniture,
                WorkDisplay = workDisplay,
                Controller = controller
            };
            standUpNextAction = CharacterAction.Idle;
            standUpController = ControlledBy.None;
            activeOutcome = outcome;
            UpdateReportedState(CurrentAction, SeatFurnitureId, controller, updateAction: false, updateSeat: false);
            if (!standingUp) movement = StartCoroutine(StandUp());
            return true;
        }

        FinishActive(ResultStatus.Cancelled, interruptReason);
        StopMovement();
        FinishWorkDisplay(StatusDisplayState.Ready);
        if (!PlayState(animations.StateHash(CharacterAction.Walking)))
        {
            PlayState(animations.StateHash(CharacterAction.Idle));
            UpdateReportedState(CharacterAction.Idle, SeatFurnitureId, ControlledBy.None, updateAction: true, updateSeat: false);
            return false;
        }

        activeOutcome = outcome;
        UpdateReportedState(CharacterAction.Walking, SeatFurnitureId, controller, updateAction: true, updateSeat: false);
        workDisplay?.TrySetState(StatusDisplayInput.CharacterScenario, StatusDisplayState.Ready);
        movement = StartCoroutine(WalkAndSit(chair, seatedAction, corners, hipsPosition, forward, approach,
            furniture, isDraggingFurniture, workDisplay));
        return true;
    }

    private bool TryFindPath(Vector3 destination, IReadOnlyList<EditableFurniture> furniture, out Vector3[] corners) =>
        navigation.TryFindPath(transform.position, destination, furniture, out corners);

    private IEnumerator WalkAndSit(EditableFurniture chair, CharacterAction seatedAction, Vector3[] corners, Vector3 hipsPosition, Vector3 forward,
        Vector3 approach, IReadOnlyList<EditableFurniture> furniture, System.Func<bool> isDraggingFurniture,
        FurnitureStatusDisplay workDisplay)
    {
        Vector3 chairPosition = chair.transform.position;
        Quaternion chairRotation = chair.transform.rotation;
        Vector3 chairScale = chair.transform.lossyScale;
        var obstacles = new List<(EditableFurniture Item, Matrix4x4 Pose, bool Active)>(furniture.Count);
        CaptureObstacles();
        int waypoint = 0;
        bool waitingForDrag = false;
        yield return null;
        while (waypoint < corners.Length)
        {
            if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
            if (isDraggingFurniture != null && isDraggingFurniture())
            {
                if (CurrentControlledBy == ControlledBy.Agent)
                {
                    Cancel(ResultStatus.Cancelled, ResultReasons.UserOverride);
                    yield break;
                }
                if (!waitingForDrag) PlayAction(CharacterAction.Idle);
                waitingForDrag = true;
                yield return null;
                continue;
            }

            if (LayoutChanged())
            {
                if (!TryFindPath(approach, furniture, out corners))
                {
                    Debug.LogWarning("椅子への経路が家具で塞がれたため、移動を中断しました。", this);
                    Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged);
                    yield break;
                }
                CaptureObstacles();
                waypoint = 0;
            }
            if (waitingForDrag) PlayAction(CharacterAction.Walking);
            waitingForDrag = false;

            Vector3 corner = corners[waypoint];
            Vector3 direction = corner - transform.position;
            if (direction.sqrMagnitude <= 0.0001f)
            {
                waypoint++;
                continue;
            }

            direction.y = 0f;
            if (direction.sqrMagnitude > 0.0001f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(direction), turningSpeed * Time.deltaTime);
            transform.position = Vector3.MoveTowards(transform.position, corner, movementSpeed * Time.deltaTime);
            yield return null;
        }

        if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
        if (!PlayAction(CharacterAction.Idle)) { Cancel(ResultStatus.Failed, ResultReasons.NotPossible); yield break; }
        Quaternion seatRotation = Quaternion.LookRotation(forward);
        while (Quaternion.Angle(transform.rotation, seatRotation) > 0.1f)
        {
            if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
            transform.rotation = Quaternion.RotateTowards(transform.rotation, seatRotation, turningSpeed * Time.deltaTime);
            yield return null;
        }

        if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
        Transform hips = animator != null ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        if (hips == null || !PlayState(SitDownState)) { Cancel(ResultStatus.Failed, ResultReasons.NotPossible); yield break; }
        standPosition = transform.position;
        seated = true;
        SetSeat(chair.FurnitureId);
        float progress = 0f;
        float elapsed = 0f;
        while (progress < 1f)
        {
            yield return null;
            elapsed += Time.deltaTime;
            if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
            if (hips == null || elapsed > 3f) { Cancel(ResultStatus.Failed, ResultReasons.NotPossible); yield break; }

            AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(0);
            if (state.fullPathHash != SitDownState) state = animator.GetNextAnimatorStateInfo(0);
            if (state.fullPathHash != SitDownState) continue;
            progress = Mathf.Clamp01(state.normalizedTime);

            Vector3 animatedHips = hips.position - (transform.position - standPosition);
            transform.position = standPosition + (hipsPosition - animatedHips) * Mathf.SmoothStep(0f, 1f, progress);
        }

        if (!PlayAction(seatedAction)) { Cancel(ResultStatus.Failed, ResultReasons.NotPossible); yield break; }
        for (float blend = 0f; blend < 0.2f; blend += Time.deltaTime)
        {
            yield return null;
            if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
            if (hips == null) { Cancel(ResultStatus.Failed, ResultReasons.NotPossible); yield break; }
            transform.position = Vector3.MoveTowards(transform.position,
                transform.position + hipsPosition - hips.position, movementSpeed * Time.deltaTime);
        }

        if (seatedAction == CharacterAction.Working)
        {
            if (workDisplay != null && workDisplay.TrySetState(StatusDisplayInput.CharacterScenario, StatusDisplayState.Working))
                activeWorkDisplay = workDisplay;
            float remaining = 5f;
            while (remaining > 0f && ChairIsUnchanged())
            {
                yield return null;
                remaining -= Time.deltaTime;
            }
            if (ChairIsUnchanged())
            {
                FinishWorkDisplay(StatusDisplayState.Done);
                FinishActive(ResultStatus.Completed);
            }
            else
            {
                Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged);
                yield break;
            }
        }
        else
        {
            FinishActive(ResultStatus.Completed);
            while (ChairIsUnchanged()) yield return null;
        }
        Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged);

        bool ChairIsUnchanged() => chair != null && chair.isActiveAndEnabled && chair.transform.position == chairPosition &&
            chair.transform.rotation == chairRotation && chair.transform.lossyScale == chairScale;

        void CaptureObstacles()
        {
            obstacles.Clear();
            foreach (EditableFurniture item in furniture)
            {
                bool active = item != null && item.gameObject.activeInHierarchy;
                obstacles.Add((item, active ? item.transform.localToWorldMatrix : default, active));
            }
        }

        bool LayoutChanged()
        {
            if (obstacles.Count != furniture.Count) return true;
            for (int i = 0; i < obstacles.Count; i++)
            {
                EditableFurniture item = furniture[i];
                if (!ReferenceEquals(item, obstacles[i].Item)) return true;
                bool active = item != null && item.gameObject.activeInHierarchy;
                if (active != obstacles[i].Active || (active && item.transform.localToWorldMatrix != obstacles[i].Pose))
                    return true;
            }
            return false;
        }

        void Cancel(string status, string reason)
        {
            FinishActive(status, reason);
            movement = null;
            ReturnToIdlePreservingController();
        }
    }

    private void ReturnToIdlePreservingController()
    {
        FinishWorkDisplay(StatusDisplayState.Ready);
        if (seated)
        {
            pendingChair = null;
            standUpNextAction = CharacterAction.Idle;
            standUpController = ControlledBy.None;
            movement = StartCoroutine(StandUp());
            return;
        }

        PlayState(animations.StateHash(CharacterAction.Idle));
        UpdateReportedState(CharacterAction.Idle, SeatFurnitureId, ControlledBy.None, updateAction: true, updateSeat: false);
    }

    private void StopMovement()
    {
        if (movement != null) StopCoroutine(movement);
        movement = null;
    }

    private void FinishWorkDisplay(StatusDisplayState state)
    {
        if (activeWorkDisplay != null) activeWorkDisplay.TrySetState(StatusDisplayInput.CharacterScenario, state);
        activeWorkDisplay = null;
    }

    private IEnumerator StandUp()
    {
        standingUp = true;
        Vector3 start = transform.position;
        bool hasClip = PlayState(StandUpState);
        if (!hasClip) PlayAction(CharacterAction.Idle);

        float elapsed = 0f;
        float progress = 0f;
        while (progress < 1f)
        {
            yield return null;
            elapsed += Time.deltaTime;
            progress = Mathf.Max(progress, Mathf.Clamp01(elapsed / (hasClip ? 3f : 0.4f)));
            if (hasClip && animator != null && animator.isActiveAndEnabled)
            {
                AnimatorStateInfo clip = animator.GetCurrentAnimatorStateInfo(0);
                if (clip.fullPathHash != StandUpState) clip = animator.GetNextAnimatorStateInfo(0);
                if (clip.fullPathHash == StandUpState) progress = Mathf.Max(progress, Mathf.Clamp01(clip.normalizedTime));
            }
            transform.position = Vector3.Lerp(start, standPosition, Mathf.SmoothStep(0f, 1f, progress));
        }

        seated = false;
        standingUp = false;

        if (pendingChair.HasValue)
        {
            PendingChairAction next = pendingChair.Value;
            pendingChair = null;

            if (next.Controller == ControlledBy.Agent && next.IsDraggingFurniture != null && next.IsDraggingFurniture())
            {
                movement = null;
                PlayState(animations.StateHash(CharacterAction.Idle));
                UpdateReportedState(CharacterAction.Idle, null, ControlledBy.None, updateAction: true, updateSeat: true);
                FinishActive(ResultStatus.Cancelled, ResultReasons.UserOverride);
                yield break;
            }

            if (!next.IsChairUnchanged() ||
                !next.Chair.TryGetComponent(out FurnitureSeat seat) ||
                !seat.TryGetPose(out Vector3 hipsPosition, out Vector3 approach, out Vector3 forward))
            {
                movement = null;
                PlayState(animations.StateHash(CharacterAction.Idle));
                UpdateReportedState(CharacterAction.Idle, null, ControlledBy.None, updateAction: true, updateSeat: true);
                FinishActive(ResultStatus.Cancelled, ResultReasons.LayoutChanged);
                yield break;
            }

            if (!TryFindPath(approach, next.Furniture, out Vector3[] corners))
            {
                movement = null;
                PlayState(animations.StateHash(CharacterAction.Idle));
                UpdateReportedState(CharacterAction.Idle, null, ControlledBy.None, updateAction: true, updateSeat: true);
                FinishActive(ResultStatus.Failed, ResultReasons.NoPath);
                yield break;
            }

            if (!PlayState(animations.StateHash(CharacterAction.Walking)))
            {
                movement = null;
                PlayState(animations.StateHash(CharacterAction.Idle));
                UpdateReportedState(CharacterAction.Idle, null, ControlledBy.None, updateAction: true, updateSeat: true);
                FinishActive(ResultStatus.Failed, ResultReasons.NotPossible);
                yield break;
            }

            UpdateReportedState(CharacterAction.Walking, null, next.Controller, updateAction: true, updateSeat: true);
            next.WorkDisplay?.TrySetState(StatusDisplayInput.CharacterScenario, StatusDisplayState.Ready);
            movement = StartCoroutine(WalkAndSit(next.Chair, next.SeatedAction, corners, hipsPosition, forward, approach,
                next.Furniture, next.IsDraggingFurniture, next.WorkDisplay));
            yield break;
        }

        movement = null;
        CharacterAction nextAction = standUpNextAction;
        string nextController = nextAction == CharacterAction.Idle ? ControlledBy.None : standUpController;
        PlayState(animations.StateHash(nextAction));
        UpdateReportedState(nextAction, null, nextController, updateAction: true, updateSeat: true);
        FinishActive(ResultStatus.Completed);
    }

    private void OnDisable()
    {
        FinishActive(ResultStatus.Failed, ResultReasons.NotPossible);
        pendingChair = null;
        StopMovement();
        FinishWorkDisplay(StatusDisplayState.Ready);
        if (seated) transform.position = standPosition;
        seated = false;
        standingUp = false;
        UpdateReportedState(CurrentAction, null, ControlledBy.None, updateAction: false, updateSeat: true);
    }

    private void FinishActive(string status, string reason = null)
    {
        System.Action<string, string> callback = activeOutcome;
        activeOutcome = null;
        callback?.Invoke(status, reason);
    }

    private void UpdateReportedState(CharacterAction action, string seatId, string controlledBy, bool updateAction, bool updateSeat)
    {
        bool changed = false;
        if (updateAction && CurrentAction != action)
        {
            CurrentAction = action;
            changed = true;
        }
        if (updateSeat && SeatFurnitureId != seatId)
        {
            SeatFurnitureId = seatId;
            changed = true;
        }
        if (CurrentControlledBy != controlledBy)
        {
            CurrentControlledBy = controlledBy;
            changed = true;
        }
        if (changed) StateChanged?.Invoke();
    }

    private bool PlayAction(CharacterAction action)
    {
        int state = animations.StateHash(action);
        if (!PlayState(state)) return false;
        if (CurrentAction != action)
        {
            CurrentAction = action;
            StateChanged?.Invoke();
        }
        return true;
    }

    private void SetSeat(string furnitureId)
    {
        if (SeatFurnitureId == furnitureId) return;
        SeatFurnitureId = furnitureId;
        StateChanged?.Invoke();
    }

    private bool PlayGestureCore(string stateName, string controller, string interruptReason,
        System.Action<string, string> outcome, bool allowInterruptGesture)
    {
        if (seated || standingUp) return false;
        if (CurrentAction != CharacterAction.Idle)
        {
            if (!(allowInterruptGesture && CurrentAction == CharacterAction.Gesturing))
                return false;
        }
        else if (movement != null)
        {
            return false;
        }

        if (!TryResolveGestureHash(stateName, out int stateHash) || !CanPlayState(stateHash))
            return false;

        if (allowInterruptGesture && CurrentAction == CharacterAction.Gesturing)
        {
            FinishActive(ResultStatus.Cancelled, interruptReason);
            StopMovement();
        }

        if (!PlayState(stateHash)) return false;

        activeOutcome = outcome;
        UpdateReportedState(CharacterAction.Gesturing, SeatFurnitureId, controller, updateAction: true, updateSeat: false);
        movement = StartCoroutine(WatchGesture(stateHash));
        return true;
    }

    private IEnumerator WatchGesture(int gestureStateHash)
    {
        int idleStateHash = animations.StateHash(CharacterAction.Idle);
        bool entered = false;
        bool sawInTransition = false;
        float entryElapsed = 0f;
        float entryTimeout = Mathf.Max(0.5f, animations.crossFadeSeconds + 1f);

        while (true)
        {
            yield return null;
            if (animator == null || !animator.isActiveAndEnabled)
            {
                movement = null;
                UpdateReportedState(CharacterAction.Idle, SeatFurnitureId, ControlledBy.None, updateAction: true, updateSeat: false);
                FinishActive(ResultStatus.Failed, ResultReasons.NotPossible);
                yield break;
            }

            AnimatorStateInfo current = animator.GetCurrentAnimatorStateInfo(0);
            bool inTransition = animator.IsInTransition(0);
            AnimatorStateInfo next = inTransition ? animator.GetNextAnimatorStateInfo(0) : default;

            if (!entered)
            {
                if (current.fullPathHash == gestureStateHash)
                {
                    entered = true;
                }
                else if (inTransition && next.fullPathHash == gestureStateHash)
                {
                    sawInTransition = true;
                }
                else if (sawInTransition && !inTransition && current.fullPathHash == idleStateHash)
                {
                    break;
                }
                else
                {
                    entryElapsed += Time.deltaTime;
                    if (entryElapsed > entryTimeout)
                    {
                        movement = null;
                        PlayState(idleStateHash);
                        UpdateReportedState(CharacterAction.Idle, SeatFurnitureId, ControlledBy.None, updateAction: true, updateSeat: false);
                        FinishActive(ResultStatus.Failed, ResultReasons.NotPossible);
                        yield break;
                    }
                }
                continue;
            }

            if (current.fullPathHash != gestureStateHash && (!inTransition || current.fullPathHash == idleStateHash))
                break;
        }

        movement = null;
        UpdateReportedState(CharacterAction.Idle, SeatFurnitureId, ControlledBy.None, updateAction: true, updateSeat: false);
        FinishActive(ResultStatus.Completed);
    }

    private List<string> CollectGestureStateNames()
    {
        var names = new List<string>();
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
#if UNITY_EDITOR
        RuntimeAnimatorController runtime = animator != null ? animator.runtimeAnimatorController : null;
        while (runtime is AnimatorOverrideController overrides) runtime = overrides.runtimeAnimatorController;
        if (runtime is UnityEditor.Animations.AnimatorController controller && controller.layers != null && controller.layers.Length > 0)
        {
            foreach (UnityEditor.Animations.ChildAnimatorState child in controller.layers[0].stateMachine.states)
            {
                if (child.state == null || string.IsNullOrEmpty(child.state.name)) continue;
                string stateName = child.state.name;
                if (stateName.StartsWith(GestureTable.StatePrefix, System.StringComparison.Ordinal) && seen.Add(stateName))
                    names.Add(stateName);
            }
        }
#endif
        if (names.Count == 0)
        {
            GestureTable table = GestureTable.LoadDefault();
            if (table != null)
            {
                foreach (string stateName in table.CollectPrefixedStateNames())
                {
                    if (seen.Add(stateName) && TryResolveGestureHash(stateName, out int hash) && CanPlayState(hash))
                        names.Add(stateName);
                }
            }
        }
        return names;
    }

    private static bool TryResolveGestureHash(string stateName, out int stateHash)
    {
        stateHash = 0;
        if (string.IsNullOrWhiteSpace(stateName)) return false;
        string trimmed = stateName.Trim();
        string fullPath = trimmed.IndexOf('.') >= 0 ? trimmed : "Base Layer." + trimmed;
        stateHash = Animator.StringToHash(fullPath);
        return stateHash != 0;
    }

    private bool CanPlayState(int state) =>
        animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null &&
        state != 0 && animator.HasState(0, state);

    private bool PlayState(int state)
    {
        if (!CanPlayState(state)) return false;

        animator.CrossFadeInFixedTime(state, animations.crossFadeSeconds, 0);
        return true;
    }
}
