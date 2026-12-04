using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

public sealed class CharacterActionController : MonoBehaviour
{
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
    public CharacterAnimationSettings AnimationSettings => animations;

    // Reported to System Core as character.action and character.seatFurnitureId (message-contract 5.3).
    public CharacterAction CurrentAction { get; private set; } = CharacterAction.Idle;
    public string SeatFurnitureId { get; private set; }
    // Raised on the main thread when CurrentAction or SeatFurnitureId changes.
    public event System.Action StateChanged;

    private void Awake()
    {
        navigation = new CharacterNavigation(roomGeometry, walkableFloors, legacyFloorNamePrefix);
        animator = GetComponentInChildren<Animator>();
        if (animator != null) animator.applyRootMotion = false;
    }

    public bool TrySetAction(CharacterAction action)
    {
        if (standingUp) return true;
        StopMovement();
        FinishWorkDisplay(StatusDisplayState.Ready);
        if (seated)
        {
            movement = StartCoroutine(StandUp(action));
            return true;
        }
        return PlayAction(action);
    }

    public void CancelWalkAndSit()
    {
        if (movement != null) TrySetAction(CharacterAction.Idle);
    }

    internal bool TryStartChairAction(EditableFurniture chair, CharacterAction seatedAction,
        IReadOnlyList<EditableFurniture> furniture, System.Func<bool> isDraggingFurniture,
        FurnitureStatusDisplay workDisplay = null)
    {
        if (movement != null) return true;
        if (seatedAction is not (CharacterAction.Sitting or CharacterAction.Working) || chair == null || !chair.isActiveAndEnabled ||
            !chair.TryGetComponent(out FurnitureSeat seat) || animator == null || !animator.isHuman ||
            !seat.TryGetPose(out Vector3 hipsPosition, out Vector3 approach, out Vector3 forward)) return false;

        if (!TryFindPath(approach, furniture, out Vector3[] corners) || !PlayAction(CharacterAction.Walking))
        {
            PlayAction(CharacterAction.Idle);
            return false;
        }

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
            if (!ChairIsUnchanged()) { Cancel(); yield break; }
            if (isDraggingFurniture())
            {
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
                    Cancel();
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

        if (!ChairIsUnchanged() || !PlayAction(CharacterAction.Idle)) { Cancel(); yield break; }
        Quaternion seatRotation = Quaternion.LookRotation(forward);
        while (Quaternion.Angle(transform.rotation, seatRotation) > 0.1f)
        {
            if (!ChairIsUnchanged()) { Cancel(); yield break; }
            transform.rotation = Quaternion.RotateTowards(transform.rotation, seatRotation, turningSpeed * Time.deltaTime);
            yield return null;
        }

        Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        if (!ChairIsUnchanged() || hips == null || !PlayState(SitDownState)) { Cancel(); yield break; }
        standPosition = transform.position;
        seated = true;
        SetSeat(chair.FurnitureId);
        float progress = 0f;
        float elapsed = 0f;
        while (progress < 1f)
        {
            yield return null;
            elapsed += Time.deltaTime;
            if (!ChairIsUnchanged() || hips == null || elapsed > 3f) { Cancel(); yield break; }

            AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(0);
            if (state.fullPathHash != SitDownState) state = animator.GetNextAnimatorStateInfo(0);
            if (state.fullPathHash != SitDownState) continue;
            progress = Mathf.Clamp01(state.normalizedTime);

            Vector3 animatedHips = hips.position - (transform.position - standPosition);
            transform.position = standPosition + (hipsPosition - animatedHips) * Mathf.SmoothStep(0f, 1f, progress);
        }

        if (!PlayAction(seatedAction)) { Cancel(); yield break; }
        for (float blend = 0f; blend < 0.2f; blend += Time.deltaTime)
        {
            yield return null;
            if (!ChairIsUnchanged() || hips == null) { Cancel(); yield break; }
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
            if (ChairIsUnchanged()) FinishWorkDisplay(StatusDisplayState.Done);
        }
        else
        {
            while (ChairIsUnchanged()) yield return null;
        }
        Cancel();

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

        void Cancel()
        {
            movement = null;
            TrySetAction(CharacterAction.Idle);
        }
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

    private IEnumerator StandUp(CharacterAction nextAction)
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
        SetSeat(null);
        standingUp = false;
        movement = null;
        PlayAction(nextAction);
    }

    private void OnDisable()
    {
        StopMovement();
        FinishWorkDisplay(StatusDisplayState.Ready);
        if (seated) transform.position = standPosition;
        seated = false;
        SetSeat(null);
        standingUp = false;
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

    private bool PlayState(int state)
    {
        if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null ||
            state == 0 || !animator.HasState(0, state)) return false;

        animator.CrossFadeInFixedTime(state, animations.crossFadeSeconds, 0);
        return true;
    }
}
