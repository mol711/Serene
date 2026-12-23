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
        public bool KeepWorkingUntilInterrupted;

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
    // Turning on the seat towards the chair front after sitting down from a side (degrees per second).
    [SerializeField, Min(0.01f)] private float seatedTurningSpeed = 150f;
    // How fast the seated foot IK fades in and out (weight per second).
    [SerializeField, Min(0.01f)] private float footIKFadeSpeed = 4f;
    private SeatedFootIK footIK;
    private bool turningOnSeat;
    private bool pinningFeet;
    private bool clipDrivesFeet;
    private bool settlingOnSeat;
    // Turning on the feet back to the chair's front after standing up at its side: foot IK off, the feet move.
    private bool turningAfterStand;
    // The way the body faces when seated on the current chair, kept for standing up.
    private Vector3 seatForward;
    private Quaternion standFacing;
    private bool stepIntoSeat;
    private static readonly int WalkRate = Animator.StringToHash("WalkRate");
    private bool hasWalkRate;
    private readonly RoomLifeMotion roomMotion = new RoomLifeMotion();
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
    private UpperBodyOverlay upperBodyOverlay;
    private DozeEffect dozeEffect;
    private AmbientBehavior ambientBehavior;
    private FurnitureEditController furnitureController;
    private Coroutine seatedGesture;
    private System.Action<string, string> workWaveOutcome;
    internal bool InSeatedPose => !standingUp && !settlingOnSeat &&
        (CurrentAction == CharacterAction.Sitting || CurrentAction == CharacterAction.Working);
    private Quaternion? desiredFacing;
    private bool lookAtCameraWhileSeated;
    private float cameraLookAtWeight;
    private bool standingWaveActive;
    private float seatedWaveLookBlend;
    private float standingWaveLookWeight;
    private UniVRM10.Vrm10Instance vrmInstance;
    private bool drivingVrmLookAt;
    private MascotStage mascotStage;
    public CharacterAnimationSettings AnimationSettings => animations;

    // Reported to System Core as character.action, character.seatFurnitureId and character.controlledBy (message-contract 5.3).
    public CharacterAction CurrentAction { get; private set; } = CharacterAction.Idle;
    public string SeatFurnitureId { get; private set; }
    public string CurrentControlledBy { get; private set; } = ControlledBy.None;
    internal bool IsSeatedIdle => seated && !standingUp && CurrentAction == CharacterAction.Sitting;
    internal bool CanChangeSeatActivity => seated && !standingUp && !settlingOnSeat &&
        (CurrentAction == CharacterAction.Sitting || CurrentAction == CharacterAction.Working);
    // Seated idle and done arriving: the turn to the front and the feet stepping in have finished.
    internal bool IsSettledOnSeat => IsSeatedIdle && !settlingOnSeat && seatedGesture == null;
    internal bool IsSeatedGesturing => seatedGesture != null;
    internal bool IsStandingIdle => !seated && !standingUp && movement == null && CurrentAction == CharacterAction.Idle;
    internal bool IsAmbientGesturing =>
        !seated && !standingUp && CurrentAction == CharacterAction.Gesturing &&
        string.Equals(CurrentControlledBy, ControlledBy.None, System.StringComparison.Ordinal);
    internal bool IsStandingFree => IsStandingIdle || IsAmbientGesturing;
    internal Vector3 PathStartPosition => seated || standingUp ? standPosition : transform.position;
    // Raised on the main thread when CurrentAction, SeatFurnitureId, or CurrentControlledBy changes.
    public event System.Action StateChanged;
    // Raised when an agent or user action starts (never for ControlledBy.None).
    internal event System.Action ExternalActionStarted;

    private void Awake()
    {
        navigation = new CharacterNavigation(roomGeometry, walkableFloors, legacyFloorNamePrefix);
        animator = GetComponentInChildren<Animator>();
        vrmInstance = GetComponentInChildren<UniVRM10.Vrm10Instance>();
        if (animator != null) animator.applyRootMotion = false;
        EnsureFootIK();
        EnsureUpperBodyOverlay();
        EnsureAmbientBehavior();
        EnsureReadingProp();
    }

    private void EnsureFootIK()
    {
        footIK = null;
        hasWalkRate = false;
        if (animator == null) return;
        if (animator.runtimeAnimatorController != null)
            foreach (var parameter in animator.parameters)
                if (parameter.nameHash == WalkRate && parameter.type == AnimatorControllerParameterType.Float)
                    hasWalkRate = true;
        footIK = animator.GetComponent<SeatedFootIK>();
        if (footIK == null) footIK = animator.gameObject.AddComponent<SeatedFootIK>();
    }

    private void EnsureUpperBodyOverlay()
    {
        if (animator == null)
        {
            upperBodyOverlay = null;
            return;
        }
        UpperBodyOverlay overlay = animator.GetComponent<UpperBodyOverlay>();
        if (overlay == null) overlay = animator.gameObject.AddComponent<UpperBodyOverlay>();
        overlay.Configure(animator, animations);
        upperBodyOverlay = overlay;
    }

    private void EnsureAmbientBehavior()
    {
        ambientBehavior = AmbientBehavior.EnsureOn(gameObject);
        dozeEffect = GetComponent<DozeEffect>();
    }

    private void EnsureReadingProp() => ReadingProp.EnsureOn(gameObject);

    // Turns the standing body toward the room camera, or enables seated upper-body/head look-at toward it.
    public void RequestFaceCamera()
    {
        if (MascotRuntime.IsActive) return;
        roomMotion.Attend();
        if (InSeatedPose)
        {
            lookAtCameraWhileSeated = true;
            return;
        }
        if (seated || standingUp || (CurrentAction != CharacterAction.Idle && CurrentAction != CharacterAction.Gesturing))
            return;

        Camera cam = ResolveRoomCamera();
        if (cam == null) return;
        if (Serene.Characters.CameraFacingRules.TryComputeHorizontalDirection(
            transform.position.x, transform.position.z,
            cam.transform.position.x, cam.transform.position.z,
            out float dx, out float dz))
        {
            desiredFacing = Quaternion.LookRotation(new Vector3(dx, 0f, dz), Vector3.up);
        }
    }

    private Camera ResolveRoomCamera()
    {
        if (furnitureController == null)
            furnitureController = FindFirstObjectByType<FurnitureEditController>();
        return furnitureController != null && furnitureController.RoomViewCamera != null
            ? furnitureController.RoomViewCamera
            : Camera.main;
    }

    // Feet on the floor while seated (including sitting down), released while standing up.
    private void Update()
    {
        if (!MascotRuntime.IsActive && standingWaveActive && !seated && !standingUp &&
            CurrentAction == CharacterAction.Gesturing)
        {
            Camera cam = ResolveRoomCamera();
            if (cam != null && Serene.Characters.CameraFacingRules.TryComputeHorizontalDirection(
                transform.position.x, transform.position.z,
                cam.transform.position.x, cam.transform.position.z,
                out float dx, out float dz))
            {
                desiredFacing = Quaternion.LookRotation(new Vector3(dx, 0f, dz), Vector3.up);
            }
        }

        if (desiredFacing.HasValue)
        {
            if (MascotRuntime.IsActive || seated || standingUp ||
                (CurrentAction != CharacterAction.Idle && CurrentAction != CharacterAction.Gesturing))
            {
                desiredFacing = null;
            }
            else if (footIK == null || !footIK.IsHolding || footIK.Weight <= 0f)
            {
                float turnSpeed = standingWaveActive
                    ? Serene.Characters.CameraFacingRules.StandingWaveTurnSpeedDegreesPerSecond
                    : Serene.Characters.CameraFacingRules.StandingTurnSpeedDegreesPerSecond;
                transform.rotation = Quaternion.RotateTowards(
                    transform.rotation,
                    desiredFacing.Value,
                    turnSpeed * Time.deltaTime);
                if (Quaternion.Angle(transform.rotation, desiredFacing.Value) <= 0.1f)
                {
                    transform.rotation = desiredFacing.Value;
                    desiredFacing = null;
                }
            }
        }

        if (footIK == null) return;
        // With pinned feet (sat down through WalkAndSit) they stay pinned until standing up has finished.
        float target = clipDrivesFeet || turningAfterStand ? 0f
            : footIK.IsHolding
                ? (seated || standingUp || pinningFeet ? 1f : 0f)
                : (seated && (!standingUp || turningOnSeat) ? 1f : 0f);
        footIK.Weight = Mathf.MoveTowards(footIK.Weight, target, footIKFadeSpeed * Time.deltaTime);
        footIK.FloorY = standPosition.y;
        if (target <= 0f && footIK.Weight <= 0f) footIK.ClearPins();
    }

    private void LateUpdate()
    {
        if (dozeEffect == null) dozeEffect = GetComponent<DozeEffect>();
        if (ambientBehavior == null) ambientBehavior = GetComponent<AmbientBehavior>();

        bool isDozing = dozeEffect != null && (dozeEffect.IsDozing || dozeEffect.Amount > 0.05f);
        bool isReading = ambientBehavior != null &&
            string.Equals(ambientBehavior.CurrentActivity, AmbientActivities.Read, System.StringComparison.Ordinal);
        if (!roomMotion.Attending && seatedGesture == null) lookAtCameraWhileSeated = false;
        roomMotion.Apply(this, animator, isDozing || isReading ||
            (upperBodyOverlay != null && upperBodyOverlay.CurrentWeight > 0.01f));

        bool isSeatedWaving = !MascotRuntime.IsActive &&
            seated && InSeatedPose && seatedGesture != null;
        bool shouldLookSeated = isSeatedWaving || (
            !MascotRuntime.IsActive &&
            seated && !standingUp && !settlingOnSeat &&
            CurrentAction == CharacterAction.Sitting &&
            lookAtCameraWhileSeated && !isDozing && !isReading);

        float seatedFadeSeconds = isSeatedWaving && shouldLookSeated
            ? Serene.Characters.CameraFacingRules.SeatedWaveLookFadeInSeconds
            : Serene.Characters.CameraFacingRules.SeatedLookFadeSeconds;
        cameraLookAtWeight = Mathf.MoveTowards(
            cameraLookAtWeight,
            shouldLookSeated ? 1f : 0f,
            Time.deltaTime / seatedFadeSeconds);

        float waveBlendFadeSeconds = isSeatedWaving
            ? Serene.Characters.CameraFacingRules.SeatedWaveLookFadeInSeconds
            : Serene.Characters.CameraFacingRules.SeatedLookFadeSeconds;
        seatedWaveLookBlend = Mathf.MoveTowards(
            seatedWaveLookBlend,
            isSeatedWaving ? 1f : 0f,
            Time.deltaTime / waveBlendFadeSeconds);

        Camera waveCam = ResolveWaveCamera();
        bool isStandingWaving = !seated && !standingUp &&
            standingWaveActive && CurrentAction == CharacterAction.Gesturing &&
            waveCam != null;
        float standingFadeSeconds = isStandingWaving
            ? Serene.Characters.CameraFacingRules.SeatedWaveLookFadeInSeconds
            : Serene.Characters.CameraFacingRules.SeatedLookFadeSeconds;
        standingWaveLookWeight = Mathf.MoveTowards(
            standingWaveLookWeight,
            isStandingWaving ? 1f : 0f,
            Time.deltaTime / standingFadeSeconds);

        if (animator == null || !animator.isHuman)
        {
            ResetVrmLookAtIfNeeded();
            return;
        }

        if (cameraLookAtWeight > 0.001f)
        {
            Camera cam = ResolveRoomCamera();
            if (cam == null)
            {
                ResetVrmLookAtIfNeeded();
                return;
            }

            Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
            Vector3 origin = head != null ? head.position : transform.position + Vector3.up * 1.2f;
            Vector3 localDir = Quaternion.Inverse(transform.rotation) * (cam.transform.position - origin);
            float maxYaw = Serene.Characters.CameraFacingRules.ComputeMaxSeatedLookYaw(seatedWaveLookBlend);
            if (!Serene.Characters.CameraFacingRules.TryComputeLookAngles(
                localDir.x, localDir.y, localDir.z,
                maxYaw, Serene.Characters.CameraFacingRules.MaxSeatedLookPitchDegrees,
                out float yawDeg, out float pitchDeg))
            {
                ResetVrmLookAtIfNeeded();
                return;
            }

            float w = Mathf.SmoothStep(0f, 1f, cameraLookAtWeight);
            float waveT = Mathf.SmoothStep(0f, 1f, seatedWaveLookBlend);
            Transform upperChest = animator.GetBoneTransform(HumanBodyBones.UpperChest);
            Serene.Characters.CameraFacingRules.UpperBodyLookWeights weights =
                Serene.Characters.CameraFacingRules.ComputeUpperBodyLookWeights(waveT, upperChest != null);

            RotateBone(HumanBodyBones.Spine, HumanBodyBones.Spine, yawDeg * weights.SpineYaw * w, 0f, transform.right);
            RotateBone(HumanBodyBones.Chest, HumanBodyBones.Chest, yawDeg * weights.ChestYaw * w, 0f, transform.right);
            if (upperChest != null)
                RotateBone(HumanBodyBones.UpperChest, HumanBodyBones.UpperChest, yawDeg * weights.UpperChestYaw * w, 0f, transform.right);

            Vector3 pitchAxis = Quaternion.AngleAxis(yawDeg * w, Vector3.up) * transform.right;
            float neckYaw = yawDeg * weights.NeckYaw * w;
            float headYaw = yawDeg * weights.HeadYaw * w;
            float neckPitch = pitchDeg * weights.NeckPitch * w;
            float headPitch = pitchDeg * weights.HeadPitch * w;

            if (waveT > 0.001f && TryGetFaceForward(out Vector3 faceForward))
            {
                Vector3 localFace = Quaternion.Inverse(transform.rotation) * faceForward;
                if (Serene.Characters.CameraFacingRules.TryComputeRawLookAngles(
                    localFace.x, localFace.y, localFace.z, out float curYaw, out float curPitch))
                {
                    Serene.Characters.CameraFacingRules.ComputeHeadCorrection(
                        curYaw, curPitch, yawDeg, pitchDeg, out float deltaYaw, out float deltaPitch);
                    neckYaw = Mathf.Lerp(neckYaw, deltaYaw * 0.40f * w, waveT);
                    headYaw = Mathf.Lerp(headYaw, deltaYaw * 0.60f * w, waveT);
                    neckPitch = Mathf.Lerp(neckPitch, deltaPitch * 0.40f * w, waveT);
                    headPitch = Mathf.Lerp(headPitch, deltaPitch * 0.60f * w, waveT);
                }
            }

            RotateBone(HumanBodyBones.Neck, HumanBodyBones.Neck, neckYaw, neckPitch, pitchAxis);
            RotateBone(HumanBodyBones.Head, HumanBodyBones.Head, headYaw, headPitch, pitchAxis);
            ApplyVrmEyeLookAt(cam, w);
        }
        else if (standingWaveLookWeight > 0.001f && waveCam != null)
        {
            Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
            Vector3 origin = head != null ? head.position : transform.position + Vector3.up * 1.2f;
            Vector3 localDir = Quaternion.Inverse(transform.rotation) * (waveCam.transform.position - origin);
            if (!Serene.Characters.CameraFacingRules.TryComputeLookAngles(
                localDir.x, localDir.y, localDir.z,
                Serene.Characters.CameraFacingRules.MaxStandingWaveHeadYawDegrees,
                Serene.Characters.CameraFacingRules.MaxSeatedLookPitchDegrees,
                out float yawDeg, out float pitchDeg))
            {
                ResetVrmLookAtIfNeeded();
                return;
            }

            float w = Mathf.SmoothStep(0f, 1f, standingWaveLookWeight);
            Vector3 pitchAxis = Quaternion.AngleAxis(yawDeg * w, Vector3.up) * transform.right;
            float neckYaw = yawDeg * 0.40f * w;
            float headYaw = yawDeg * 0.60f * w;
            float neckPitch = pitchDeg * 0.40f * w;
            float headPitch = pitchDeg * 0.60f * w;

            if (TryGetFaceForward(out Vector3 faceForward))
            {
                Vector3 localFace = Quaternion.Inverse(transform.rotation) * faceForward;
                if (Serene.Characters.CameraFacingRules.TryComputeRawLookAngles(
                    localFace.x, localFace.y, localFace.z, out float curYaw, out float curPitch))
                {
                    Serene.Characters.CameraFacingRules.ComputeHeadCorrection(
                        curYaw, curPitch, yawDeg, pitchDeg, out float deltaYaw, out float deltaPitch);
                    neckYaw = deltaYaw * 0.40f * w;
                    headYaw = deltaYaw * 0.60f * w;
                    neckPitch = deltaPitch * 0.40f * w;
                    headPitch = deltaPitch * 0.60f * w;
                }
            }

            RotateBone(HumanBodyBones.Neck, HumanBodyBones.Neck, neckYaw, neckPitch, pitchAxis);
            RotateBone(HumanBodyBones.Head, HumanBodyBones.Head, headYaw, headPitch, pitchAxis);
            ApplyVrmEyeLookAt(waveCam, w);
        }
        else
        {
            ResetVrmLookAtIfNeeded();
        }

        void RotateBone(HumanBodyBones bone, HumanBodyBones fallback, float yaw, float pitch, Vector3 pitchAxis)
        {
            Transform t = animator.GetBoneTransform(bone);
            if (t == null && fallback != bone) t = animator.GetBoneTransform(fallback);
            if (t != null)
                t.rotation = Quaternion.AngleAxis(yaw, Vector3.up) * Quaternion.AngleAxis(pitch, pitchAxis) * t.rotation;
        }
    }

    private Camera ResolveWaveCamera()
    {
        if (!MascotRuntime.IsActive) return ResolveRoomCamera();
        if (mascotStage == null) mascotStage = FindFirstObjectByType<MascotStage>();
        if (mascotStage == null || mascotStage.Camera == null || mascotStage.IsGaming || mascotStage.IsSleeping)
            return null;
        return mascotStage.Camera;
    }

    private bool TryGetFaceForward(out Vector3 forward)
    {
        if (vrmInstance == null) vrmInstance = GetComponentInChildren<UniVRM10.Vrm10Instance>();
        if (vrmInstance != null && vrmInstance.isActiveAndEnabled && vrmInstance.Vrm != null &&
            vrmInstance.Runtime?.LookAt?.LookAtOriginTransform != null)
        {
            forward = vrmInstance.Runtime.LookAt.LookAtOriginTransform.forward;
            return true;
        }
        forward = default;
        return false;
    }

    private void ApplyVrmEyeLookAt(Camera cam, float weight)
    {
        if (vrmInstance == null) vrmInstance = GetComponentInChildren<UniVRM10.Vrm10Instance>();
        if (vrmInstance == null || !vrmInstance.isActiveAndEnabled || vrmInstance.Vrm == null || cam == null)
            return;
        if (vrmInstance.LookAtTargetType == UniVRM10.VRM10ObjectLookAt.LookAtTargetTypes.SpecifiedTransform &&
            vrmInstance.LookAtTarget != null)
            return;

        UniVRM10.Vrm10RuntimeLookAt lookAt = vrmInstance.Runtime?.LookAt;
        if (lookAt == null || lookAt.LookAtOriginTransform == null)
            return;

        var (yaw, pitch) = lookAt.CalculateYawPitchFromLookAtPosition(cam.transform.position);
        if (!float.IsFinite(yaw) || !float.IsFinite(pitch))
            return;

        lookAt.SetYawPitchManually(yaw * weight, pitch * weight);
        drivingVrmLookAt = true;
    }

    private void ResetVrmLookAtIfNeeded()
    {
        if (!drivingVrmLookAt) return;
        drivingVrmLookAt = false;
        if (vrmInstance == null || !vrmInstance.isActiveAndEnabled || vrmInstance.Vrm == null)
            return;
        if (vrmInstance.LookAtTargetType == UniVRM10.VRM10ObjectLookAt.LookAtTargetTypes.SpecifiedTransform &&
            vrmInstance.LookAtTarget != null)
            return;
        vrmInstance.Runtime?.LookAt?.SetYawPitchManually(0f, 0f);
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
            turnRight90 = srcAnim.turnRight90,
            turnLeft90 = srcAnim.turnLeft90,
            turn180 = srcAnim.turn180,
            seatTurnRight90 = srcAnim.seatTurnRight90,
            seatTurnLeft90 = srcAnim.seatTurnLeft90,
            crossFadeSeconds = srcAnim.crossFadeSeconds
        };
        walkableFloors = source.walkableFloors != null ? (Transform[])source.walkableFloors.Clone() : null;
        legacyFloorNamePrefix = source.legacyFloorNamePrefix;
        movementSpeed = source.movementSpeed;
        turningSpeed = source.turningSpeed;
        seatedTurningSpeed = source.seatedTurningSpeed;
        footIKFadeSpeed = source.footIKFadeSpeed;
        roomGeometry = source.roomGeometry;

        navigation = new CharacterNavigation(roomGeometry, walkableFloors, legacyFloorNamePrefix);
        ResetVrmLookAtIfNeeded();
        animator = GetComponentInChildren<Animator>();
        vrmInstance = GetComponentInChildren<UniVRM10.Vrm10Instance>();
        if (animator != null) animator.applyRootMotion = false;
        EnsureFootIK();
        EnsureUpperBodyOverlay();
        EnsureAmbientBehavior();
        EnsureReadingProp();
        AmbientBehavior oldAmbient = source.GetComponent<AmbientBehavior>();
        AmbientBehavior newAmbient = GetComponent<AmbientBehavior>();
        if (oldAmbient != null && newAmbient != null) newAmbient.CopyStateFrom(oldAmbient);
        ReadingProp oldReadingProp = source.GetComponent<ReadingProp>();
        ReadingProp newReadingProp = GetComponent<ReadingProp>();
        if (oldReadingProp != null && newReadingProp != null) newReadingProp.CopyConfigurationFrom(oldReadingProp);

        CurrentAction = CharacterAction.Idle;
        SeatFurnitureId = null;
        CurrentControlledBy = ControlledBy.None;
        roomMotion.Reset();
        desiredFacing = null;
        lookAtCameraWhileSeated = false;
        cameraLookAtWeight = 0f;
        standingWaveActive = false;
        seatedWaveLookBlend = 0f;
        standingWaveLookWeight = 0f;
    }

    internal bool CanPlayAction(CharacterAction action) => CanPlayState(animations.StateHash(action));

    internal bool CanStartChairActions(CharacterAction seatedAction) =>
        (seatedAction == CharacterAction.Sitting || seatedAction == CharacterAction.Working) &&
        animator != null && animator.isActiveAndEnabled && animator.isHuman &&
        CanPlayAction(CharacterAction.Walking) && CanPlayAction(seatedAction) && CanPlayState(SitDownState);

    internal bool TryFindPathFromStart(Vector3 destination, IReadOnlyList<EditableFurniture> furniture, out Vector3[] corners) =>
        navigation.TryFindPath(PathStartPosition, destination, furniture, out corners);

    // Index of the approach the last seat path used: 0 = the seat's front, 1.. = its side approaches.
    internal int LastSeatApproachIndex { get; private set; } = -1;

    // Prefer the front when clear, otherwise take the shorter accessible side route.
    internal bool TryFindSeatApproachFromStart(FurnitureSeat seat, IReadOnlyList<EditableFurniture> furniture,
        out Vector3 approach, out Vector3[] corners) =>
        TryFindSeatApproach(PathStartPosition, seat, furniture, out approach, out corners);

    private bool TryFindSeatApproach(Vector3 start, FurnitureSeat seat, IReadOnlyList<EditableFurniture> furniture,
        out Vector3 approach, out Vector3[] corners)
    {
        bool found = navigation.TryFindSeatPath(start, seat, furniture, out corners, out approach, out int index);
        LastSeatApproachIndex = index;
        return found;
    }

    public bool TrySetAction(CharacterAction action) =>
        TrySetActionInternal(action, ControlledBy.User, ResultReasons.UserOverride, null);

    public void CancelWalkAndSit()
    {
        if (movement != null) TrySetAction(CharacterAction.Idle);
    }

    // Idle at once, with no stand-up motion: from a seat the character is put at the stand spot, still facing the
    // way it sat. Mascot mode uses this: the stand-up motion turns the body to the side of the chair after the mascot
    // camera has framed the front, so the character would stand side-on in the mascot window.
    public void StandImmediately()
    {
        if (!seated && !standingUp)
        {
            if (CurrentAction != CharacterAction.Idle) TrySetAction(CharacterAction.Idle);
            return;
        }

        FinishActive(ResultStatus.Cancelled, ResultReasons.UserOverride);
        pendingChair = null;
        StopMovement();
        FinishWorkDisplay(StatusDisplayState.Ready);
        transform.position = standPosition;
        seated = false;
        standingUp = false;
        if (footIK != null)
        {
            footIK.Weight = 0f;
            footIK.ClearPins();
        }
        PlayState(animations.StateHash(CharacterAction.Idle));
        UpdateReportedState(CharacterAction.Idle, null, ControlledBy.None, updateAction: true, updateSeat: true);
        RequestFaceCamera();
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
            NotifyExternalAction(controller);
            FinishActive(ResultStatus.Cancelled, interruptReason);
            pendingChair = null;
            standUpNextAction = action;
            standUpController = targetController;
            activeOutcome = outcome;
            UpdateReportedState(CurrentAction, SeatFurnitureId, controller, updateAction: false, updateSeat: false);
            return true;
        }

        if (seated)
        {
            NotifyExternalAction(controller);
            FinishActive(ResultStatus.Cancelled, interruptReason);
            StopMovement();
            FinishWorkDisplay(StatusDisplayState.Ready);
            pendingChair = null;
            standUpNextAction = action;
            standUpController = targetController;
            activeOutcome = outcome;
            UpdateReportedState(CurrentAction, SeatFurnitureId, controller, updateAction: false, updateSeat: false);
            movement = StartCoroutine(StandUp());
            return true;
        }

        FinishActive(ResultStatus.Cancelled, interruptReason);
        StopMovement();
        FinishWorkDisplay(StatusDisplayState.Ready);
        if (!PlayState(animations.StateHash(action))) return false;
        NotifyExternalAction(controller);
        UpdateReportedState(action, SeatFurnitureId, targetController, updateAction: true, updateSeat: false);
        outcome?.Invoke(ResultStatus.Completed, null);
        if (action == CharacterAction.Idle) RequestFaceCamera();
        return true;
    }

    public bool PlayGesture(string stateName) =>
        PlayGestureCore(stateName, ControlledBy.User, ResultReasons.UserOverride, null, allowInterruptGesture: false);

    internal bool CanPlayGesture(string stateName) =>
        (IsStandingFree && TryResolveGestureHash(stateName, out int stateHash) && CanPlayState(stateHash)) ||
        CanPlaySeatedGesture(stateName);

    internal bool TryStartGestureCommand(string stateName, string controller, System.Action<string, string> outcome) =>
        PlayGestureCore(stateName, controller, ResultReasons.Superseded, outcome, allowInterruptGesture: false);

    internal bool CanPlayAmbientGesture(string stateName) =>
        IsStandingIdle && TryResolveGestureHash(stateName, out int stateHash) && CanPlayState(stateHash);

    internal bool TryStartAmbientGesture(string stateName) =>
        PlayGestureCore(stateName, ControlledBy.None, ResultReasons.Superseded, null, allowInterruptGesture: false);

    internal void CancelAmbientGesture()
    {
        if (!IsAmbientGesturing) return;
        StopMovement();
        PlayState(animations.StateHash(CharacterAction.Idle));
        UpdateReportedState(CharacterAction.Idle, SeatFurnitureId, ControlledBy.None, updateAction: true, updateSeat: false);
    }

    public bool TryPlayNextGesture()
    {
        if (InSeatedPose)
            return PlayGestureCore("Gesture_Wave", ControlledBy.User, ResultReasons.UserOverride, null, allowInterruptGesture: true);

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
        if (movement != null && !CanChangeSeatActivity &&
            CurrentAction != CharacterAction.Gesturing && CurrentControlledBy == ControlledBy.User) return true;
        if (!CanStartChairActions(seatedAction) || chair == null || !chair.isActiveAndEnabled ||
            !chair.TryGetComponent(out FurnitureSeat seat) ||
            !seat.TryGetPose(out Vector3 hipsPosition, out Vector3 approach, out Vector3 forward)) return false;

        Vector3[] corners = null;
        if (!CanStayOn(chair) && !TryFindSeatApproachFromStart(seat, furniture, out approach, out corners)) return false;

        return StartChairActionCore(chair, seatedAction, corners, hipsPosition, approach, forward,
            furniture, isDraggingFurniture, workDisplay, ControlledBy.User, ResultReasons.UserOverride, null);
    }

    internal bool TryStartChairCommand(EditableFurniture chair, CharacterAction seatedAction, Vector3[] precomputedCorners,
        Vector3 hipsPosition, Vector3 approach, Vector3 forward, IReadOnlyList<EditableFurniture> furniture,
        System.Func<bool> isDraggingFurniture, FurnitureStatusDisplay workDisplay, string controller,
        System.Action<string, string> outcome, bool keepWorkingUntilInterrupted = false)
    {
        if (!CanStartChairActions(seatedAction) || chair == null || !chair.isActiveAndEnabled ||
            (!CanStayOn(chair) && (precomputedCorners == null || precomputedCorners.Length == 0))) return false;

        return StartChairActionCore(chair, seatedAction, precomputedCorners, hipsPosition, approach, forward,
            furniture, isDraggingFurniture, workDisplay, controller, ResultReasons.Superseded, outcome,
            keepWorkingUntilInterrupted);
    }

    internal void AdoptSeatedCommand(string controller)
    {
        NotifyExternalAction(controller);
        UpdateReportedState(CurrentAction, SeatFurnitureId, controller, updateAction: false, updateSeat: false);
    }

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
        RequestFaceCamera();
    }

    private bool CanStayOn(EditableFurniture chair) =>
        CanChangeSeatActivity && !string.IsNullOrEmpty(SeatFurnitureId) && chair.FurnitureId == SeatFurnitureId;

    private bool StartChairActionCore(EditableFurniture chair, CharacterAction seatedAction, Vector3[] corners,
        Vector3 hipsPosition, Vector3 approach, Vector3 forward, IReadOnlyList<EditableFurniture> furniture,
        System.Func<bool> isDraggingFurniture, FurnitureStatusDisplay workDisplay, string controller,
        string interruptReason, System.Action<string, string> outcome, bool keepWorkingUntilInterrupted = false)
    {
        // A change of purpose at the same seat needs no path, stand-up or second sit-down.
        // Keep the original stand spot and foot pins for the eventual departure.
        if (CanStayOn(chair))
        {
            Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            if (hips == null) return false;
            NotifyExternalAction(controller);
            FinishActive(ResultStatus.Cancelled, interruptReason);
            StopMovement();
            FinishWorkDisplay(StatusDisplayState.Ready);
            if (CurrentAction != seatedAction) PlayState(animations.StateHash(seatedAction));
            activeOutcome = outcome;
            UpdateReportedState(seatedAction, chair.FurnitureId, controller, updateAction: true, updateSeat: true);
            roomMotion.BindSeat(chair, furniture, hipsPosition, forward);
            movement = StartCoroutine(HoldSeat(chair, hips, hipsPosition, workDisplay, keepWorkingUntilInterrupted));
            return true;
        }

        if (standingUp || seated)
        {
            NotifyExternalAction(controller);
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
                Controller = controller,
                KeepWorkingUntilInterrupted = keepWorkingUntilInterrupted
            };
            roomMotion.Preview(hipsPosition + Vector3.up * 0.15f);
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
        if (!CanPlayAction(CharacterAction.Walking))
        {
            PlayState(animations.StateHash(CharacterAction.Idle));
            UpdateReportedState(CharacterAction.Idle, SeatFurnitureId, ControlledBy.None, updateAction: true, updateSeat: false);
            return false;
        }

        activeOutcome = outcome;
        NotifyExternalAction(controller);
        UpdateReportedState(CharacterAction.Walking, SeatFurnitureId, controller, updateAction: true, updateSeat: false);
        workDisplay?.TrySetState(StatusDisplayInput.CharacterScenario, StatusDisplayState.Ready);
        movement = StartCoroutine(WalkAndSit(chair, seatedAction, corners, hipsPosition, forward, approach,
            furniture, isDraggingFurniture, workDisplay, keepWorkingUntilInterrupted));
        return true;
    }

    private bool TryFindPath(Vector3 destination, IReadOnlyList<EditableFurniture> furniture, out Vector3[] corners) =>
        navigation.TryFindPath(transform.position, destination, furniture, out corners);

    private IEnumerator WalkAndSit(EditableFurniture chair, CharacterAction seatedAction, Vector3[] corners, Vector3 hipsPosition, Vector3 forward,
        Vector3 approach, IReadOnlyList<EditableFurniture> furniture, System.Func<bool> isDraggingFurniture,
        FurnitureStatusDisplay workDisplay, bool keepWorkingUntilInterrupted = false)
    {
        Vector3 chairPosition = chair.transform.position;
        Quaternion chairRotation = chair.transform.rotation;
        Vector3 chairScale = chair.transform.lossyScale;
        var obstacles = new List<(EditableFurniture Item, Matrix4x4 Pose, bool Active)>(furniture.Count);
        CaptureObstacles();
        int waypoint = 0;
        bool waitingForDrag = false;
        // Look first. Starting the stride here (rather than at command acceptance) avoids walking in place.
        roomMotion.Preview(hipsPosition + Vector3.up * 0.15f);
        for (float lead = 0f; lead < 0.27f; lead += Time.deltaTime)
        {
            if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
            yield return null;
        }
        if (!PlayState(animations.StateHash(CharacterAction.Walking)))
        {
            Cancel(ResultStatus.Failed, ResultReasons.NotPossible);
            yield break;
        }
        float speed = 0f;
        const float acceleration = 3.6f;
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
                speed = 0f;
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
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(direction),
                    Mathf.Min(turningSpeed, 340f) * Time.deltaTime);

            float distance = Vector3.Distance(transform.position, corners[corners.Length - 1]);
            float brakeSpeed = Mathf.Sqrt(2f * acceleration * distance);
            float alignment = Mathf.Clamp01(Vector3.Dot(transform.forward, direction.normalized) * 1.35f);
            speed = Mathf.MoveTowards(speed, Mathf.Min(movementSpeed, brakeSpeed) * (direction.sqrMagnitude < 0.0001f ? 1f : alignment),
                acceleration * Time.deltaTime);
            if (hasWalkRate) animator.SetFloat(WalkRate, Mathf.Lerp(0.34f, 1f, speed / movementSpeed));
            transform.position = Vector3.MoveTowards(transform.position, corner, speed * Time.deltaTime);
            yield return null;
        }

        if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
        if (!PlayAction(CharacterAction.Idle)) { Cancel(ResultStatus.Failed, ResultReasons.NotPossible); yield break; }
        // Keep authored turns intact. Without one, start diagonally and turn into the desk during the descent.
        roomMotion.Preview(hipsPosition);
        Vector3 awayFromSeat = approach - hipsPosition;
        awayFromSeat.y = 0f;
        bool fromSide = awayFromSeat.sqrMagnitude > 0.0001f && Vector3.Angle(awayFromSeat, forward) > 30f;
        Quaternion frontRotation = Quaternion.LookRotation(forward);
        Quaternion seatRotation = fromSide ? Quaternion.LookRotation(awayFromSeat) : frontRotation;
        int seatTurn = fromSide ? PickTurnState(Vector3.SignedAngle(awayFromSeat, forward, Vector3.up), seated: true) : 0;
        stepIntoSeat = fromSide && seatTurn == 0;
        if (stepIntoSeat) seatRotation = Quaternion.Slerp(seatRotation, frontRotation, 0.30f);
        int standTurn = PickTurnState(Vector3.SignedAngle(transform.forward, seatRotation * Vector3.forward, Vector3.up), seated: false);
        if (standTurn != 0)
        {
            bool turnedOk = true;
            yield return PlayTurnClip(standTurn, animations.StateHash(CharacterAction.Idle), () => turnedOk = ChairIsUnchanged());
            if (!turnedOk) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
        }
        Quaternion arrival = transform.rotation;
        float turnSeconds = Quaternion.Angle(arrival, seatRotation) / Mathf.Min(turningSpeed, 265f);
        for (float t = 0f; t < turnSeconds; t += Time.deltaTime)
        {
            if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
            transform.rotation = Quaternion.Slerp(arrival, seatRotation, Mathf.SmoothStep(0f, 1f, t / turnSeconds));
            yield return null;
        }
        transform.rotation = seatRotation;

        if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
        Transform hips = animator != null ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        // Feet stay where they stand while the root moves to the seat: only the hips travel (no skating).
        // Pinned one frame before the sit-down clip starts, so the pins are the standing feet.
        if (footIK != null && hips != null)
        {
            footIK.CapturePins();
            footIK.Weight = 1f;
            footIK.FloorY = transform.position.y;
            footIK.SeatForward = forward;
            pinningFeet = true;
            yield return null;
            pinningFeet = false;
            if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
        }
        if (hips == null || !PlayState(SitDownState)) { Cancel(ResultStatus.Failed, ResultReasons.NotPossible); yield break; }
        standPosition = transform.position;
        standFacing = transform.rotation;
        seatForward = forward;
        settlingOnSeat = true;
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
            float previous = progress;
            progress = Mathf.Clamp01(state.normalizedTime);
            if (stepIntoSeat)
            {
                float pivot = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.44f, 1f, progress));
                transform.rotation = Quaternion.Slerp(standFacing, frontRotation, pivot);
                if (previous < 0.66f && progress >= 0.66f && footIK != null)
                    footIK.BeginStepToClip();
            }

            Vector3 animatedHips = hips.position - (transform.position - standPosition);
            transform.position = standPosition + (hipsPosition - animatedHips) * Mathf.SmoothStep(0f, 1f, progress);
        }

        if (!PlayAction(seatedAction)) { Cancel(ResultStatus.Failed, ResultReasons.NotPossible); yield break; }
        // With a seat-turn motion: settle on the seat, step the feet in, then let the motion turn to the front.
        if (seatTurn != 0)
        {
            for (float settle = 0f; settle < 0.2f; settle += Time.deltaTime)
            {
                yield return null;
                if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
                if (hips == null) { Cancel(ResultStatus.Failed, ResultReasons.NotPossible); yield break; }
                AlignHipsToSeat(hips, hipsPosition, 4f);
            }
            if (footIK != null && footIK.IsHolding)
            {
                footIK.BeginStepToClip();
                float stepElapsed = 0f;
                while (footIK != null && footIK.IsStepping)
                {
                    if (!ChairIsUnchanged())
                    {
                        footIK.ClearPins();
                        Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged);
                        yield break;
                    }
                    stepElapsed += Time.deltaTime;
                    if (stepElapsed >= 1.5f)
                    {
                        footIK.ClearPins();
                        break;
                    }
                    yield return null;
                }
            }
            bool turnedOk = true;
            yield return PlayTurnClip(seatTurn, animations.StateHash(seatedAction), () => turnedOk = ChairIsUnchanged());
            if (!turnedOk) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
        }
        for (float blend = 0f; blend < 0.2f || Quaternion.Angle(transform.rotation, frontRotation) > 0.1f; blend += Time.deltaTime)
        {
            yield return null;
            if (!ChairIsUnchanged()) { Cancel(ResultStatus.Cancelled, ResultReasons.LayoutChanged); yield break; }
            if (hips == null) { Cancel(ResultStatus.Failed, ResultReasons.NotPossible); yield break; }
            // Turn on the seat around the hips, so the hips stay where they sit.
            Quaternion turned = Quaternion.RotateTowards(transform.rotation, frontRotation, seatedTurningSpeed * Time.deltaTime);
            Vector3 pivot = hips.position;
            if (footIK != null) footIK.RotatePins(pivot, turned * Quaternion.Inverse(transform.rotation));
            transform.position = pivot + turned * Quaternion.Inverse(transform.rotation) * (transform.position - pivot);
            transform.rotation = turned;
            AlignHipsToSeat(hips, hipsPosition, 4f);
        }

        // Front-approach sitting keeps feet planted in place (Mode.Pinned) so the legs stay neatly closed.

        settlingOnSeat = false;
        roomMotion.BindSeat(chair, furniture, hipsPosition, forward);
        yield return HoldSeat(chair, hips, hipsPosition, workDisplay, keepWorkingUntilInterrupted);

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

    private IEnumerator HoldSeat(EditableFurniture chair, Transform hips, Vector3 hipsPosition,
        FurnitureStatusDisplay workDisplay, bool keepWorkingUntilInterrupted)
    {
        var seat = new PendingChairAction
        {
            Chair = chair, ChairPosition = chair.transform.position,
            ChairRotation = chair.transform.rotation, ChairScale = chair.transform.lossyScale
        };
        bool working = CurrentAction == CharacterAction.Working;
        if (!working)
            FinishActive(ResultStatus.Completed);
        else if (workDisplay != null && workDisplay.TrySetState(StatusDisplayInput.CharacterScenario, StatusDisplayState.Working))
            activeWorkDisplay = workDisplay;

        // A short work preview exits after five seconds. Task-backed work waits for the real stop command.
        float remaining = working && !keepWorkingUntilInterrupted ? 5f : float.PositiveInfinity;
        while (seat.IsChairUnchanged() && hips != null)
        {
            if (remaining <= 0f)
            {
                FinishWorkDisplay(StatusDisplayState.Done);
                FinishActive(ResultStatus.Completed);
                break;
            }
            AlignHipsToSeat(hips, hipsPosition, 4f);
            yield return null;
            if (seatedGesture == null) remaining -= Time.deltaTime;
        }
        if (remaining > 0f) FinishActive(ResultStatus.Cancelled, ResultReasons.LayoutChanged);
        movement = null;
        ReturnToIdlePreservingController();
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

    // The turn motion for `angle` degrees (positive = to the right), or 0 when the controller has none for it
    // (then the code turns as before). Standing: 90 (45..135) or 180 (135 and more); seated: 90 only.
    private int PickTurnState(float angle, bool seated)
    {
        float size = Mathf.Abs(angle);
        string name = null;
        if (seated)
        {
            if (size >= 45f && size <= 135f) name = angle > 0f ? animations.seatTurnRight90 : animations.seatTurnLeft90;
        }
        else if (size >= 135f) name = animations.turn180;
        else if (size >= 45f) name = angle > 0f ? animations.turnRight90 : animations.turnLeft90;
        int hash = string.IsNullOrWhiteSpace(name) ? 0 : Animator.StringToHash(name);
        return CanPlayState(hash) ? hash : 0;
    }

    // Plays a turn motion whose body rotation is baked into the pose, then hands the turn over to the
    // GameObject: it is rotated by what the body turned, and placed so the body stays where the clip left it,
    // and `nextState` starts at once (no cross-fade) from the same pose. The caller's code turn then corrects
    // any small remainder. The feet follow the clip (foot IK off) while it plays.
    private IEnumerator PlayTurnClip(int state, int nextState, System.Func<bool> stillValid)
    {
        clipDrivesFeet = true;
        animator.CrossFadeInFixedTime(state, animations.crossFadeSeconds, 0);
        yield return null;   // let the animator start the state
        Vector3 startForward = Vector3.ProjectOnPlane(animator.bodyRotation * Vector3.forward, Vector3.up);
        float startYaw = Vector3.SignedAngle(transform.forward, startForward, Vector3.up);
        Vector3 startOffset = Quaternion.Inverse(transform.rotation) * Vector3.ProjectOnPlane(animator.bodyPosition - transform.position, Vector3.up);
        float limit = 5f;
        for (float elapsed = 0f; elapsed < limit; elapsed += Time.deltaTime)
        {
            if (!stillValid()) { clipDrivesFeet = false; yield break; }
            AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(0);
            if (info.fullPathHash == state)
            {
                limit = Mathf.Min(limit, info.length + 1f);
                if (info.normalizedTime >= 1f) break;
            }
            yield return null;
        }

        Vector3 endForward = Vector3.ProjectOnPlane(animator.bodyRotation * Vector3.forward, Vector3.up);
        float turned = Vector3.SignedAngle(transform.forward, endForward, Vector3.up) - startYaw;
        Vector3 body = animator.bodyPosition;
        transform.rotation = Quaternion.AngleAxis(turned, Vector3.up) * transform.rotation;
        Vector3 placed = body - transform.rotation * startOffset;
        transform.position = new Vector3(placed.x, transform.position.y, placed.z);
        // Switch and re-evaluate the pose now, so no frame shows the clip's turned pose on the turned GameObject.
        animator.Play(nextState, 0, 0f);
        animator.Update(0f);
        clipDrivesFeet = false;
        Debug.Log($"モーションで {turned:F0}° 回りました（{(state == Animator.StringToHash(animations.turn180) ? "振り向き 180°" : "回転")}）。", this);
    }

    private void StopMovement()
    {
        if (hasWalkRate && animator != null && animator.isActiveAndEnabled) animator.SetFloat(WalkRate, 1f);
        roomMotion.CancelPreview();
        if (movement != null) StopCoroutine(movement);
        movement = null;
        StopSeatedGesture();
        standingWaveActive = false;
        desiredFacing = null;
        lookAtCameraWhileSeated = false;
        turningOnSeat = false;
        pinningFeet = false;
        clipDrivesFeet = false;
        turningAfterStand = false;
        settlingOnSeat = false;
    }

    private void FinishWorkWave(string status, string reason)
    {
        var outcome = workWaveOutcome;
        workWaveOutcome = null;
        outcome?.Invoke(status, reason);
    }

    private void StopSeatedGesture()
    {
        FinishWorkWave(ResultStatus.Cancelled, ResultReasons.Superseded);
        if (seatedGesture != null) StopCoroutine(seatedGesture);
        seatedGesture = null;
        upperBodyOverlay?.EndUpperGesture();
    }

    private void FinishWorkDisplay(StatusDisplayState state)
    {
        if (activeWorkDisplay != null) activeWorkDisplay.TrySetState(StatusDisplayInput.CharacterScenario, state);
        activeWorkDisplay = null;
    }

    // After standing up at a chair's side: turn on the feet to the way the chair faces (a turn motion if there is
    // one, then the code turn for the remainder). Foot IK is off, so the feet turn with the body.
    private IEnumerator TurnToSeatFront()
    {
        Vector3 front = Vector3.ProjectOnPlane(seatForward, Vector3.up);
        if (front.sqrMagnitude <= 0.0001f) yield break;
        Quaternion frontRotation = Quaternion.LookRotation(front);
        turningAfterStand = true;
        int turn = PickTurnState(Vector3.SignedAngle(transform.forward, front, Vector3.up), seated: false);
        if (turn != 0) yield return PlayTurnClip(turn, animations.StateHash(CharacterAction.Idle), () => true);
        while (Quaternion.Angle(transform.rotation, frontRotation) > 0.1f)
        {
            transform.rotation = Quaternion.RotateTowards(transform.rotation, frontRotation, turningSpeed * Time.deltaTime);
            yield return null;
        }
        turningAfterStand = false;
    }

    private IEnumerator StandUp()
    {
        standingUp = true;
        settlingOnSeat = false;
        lookAtCameraWhileSeated = false;
        StopSeatedGesture();

        // Withdraw from the desktop, then shift the weight forward before leaving the seat.
        for (float t = 0f; t < 0.34f; t += Time.deltaTime) yield return null;

        // Mirror of sitting down from a side: when the stand point is beside the chair (more than 30 degrees off
        // the way the body faces), first turn on the seat around the hips until the back is to the seat, then
        // stand up towards the stand point.
        Transform hips = animator != null ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        Vector3 towardStand = hips != null ? standPosition - hips.position : Vector3.zero;
        towardStand.y = 0f;
        bool standsAtSide = towardStand.sqrMagnitude > 0.0001f && Vector3.Angle(transform.forward, towardStand) > 30f;
        if (standsAtSide)
        {
            int seatTurn = stepIntoSeat ? 0 : PickTurnState(Vector3.SignedAngle(transform.forward, towardStand, Vector3.up), seated: true);
            if (seatTurn != 0)
            {
                AnimatorStateInfo current = animator.GetCurrentAnimatorStateInfo(0);
                yield return PlayTurnClip(seatTurn, current.fullPathHash, () => true);
            }
            turningOnSeat = true;
            Quaternion sideRotation = stepIntoSeat ? standFacing : Quaternion.LookRotation(towardStand);
            Quaternion startRotation = transform.rotation;
            float duration = Quaternion.Angle(startRotation, sideRotation) / seatedTurningSpeed;
            if (stepIntoSeat)
            {
                footIK?.BeginStepToStand();
                duration = Mathf.Max(duration, 0.64f);
            }
            for (float t = 0f; hips != null && t < duration; )
            {
                t += Time.deltaTime;
                Quaternion turned = Quaternion.Slerp(startRotation, sideRotation, Mathf.SmoothStep(0f, 1f, t / duration));
                Vector3 pivot = hips.position;
                if (footIK != null && !stepIntoSeat) footIK.RotatePins(pivot, turned * Quaternion.Inverse(transform.rotation));
                transform.position = pivot + turned * Quaternion.Inverse(transform.rotation) * (transform.position - pivot);
                transform.rotation = turned;
                yield return null;
            }
            turningOnSeat = false;
        }

        // The feet step back out to the stand spots, then stay there while the body stands up over them.
        if (footIK != null && footIK.IsHolding)
        {
            turningOnSeat = true;   // keeps the foot IK weight up while still on the seat
            footIK.BeginStepToStand();
            float stepElapsed = 0f;
            while (footIK != null && footIK.IsStepping)
            {
                stepElapsed += Time.deltaTime;
                if (stepElapsed >= 1.5f)
                {
                    footIK.ClearPins();
                    break;
                }
                yield return null;
            }
            turningOnSeat = false;
        }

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

        if (footIK != null)
        {
            footIK.Weight = 0f;
            footIK.ClearPins();
        }

        // Standing at the chair's side, the body faces away from the chair's side. Turn back to the chair's front,
        // as after standing up from the front. Walking on to another chair turns on its own path, so not then.
        if (standsAtSide && !pendingChair.HasValue) yield return TurnToSeatFront();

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

            if (!TryFindSeatApproach(transform.position, seat, next.Furniture, out approach, out Vector3[] corners))
            {
                movement = null;
                PlayState(animations.StateHash(CharacterAction.Idle));
                UpdateReportedState(CharacterAction.Idle, null, ControlledBy.None, updateAction: true, updateSeat: true);
                FinishActive(ResultStatus.Failed, ResultReasons.NoPath);
                yield break;
            }

            if (!PlayState(animations.StateHash(CharacterAction.Idle)))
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
                next.Furniture, next.IsDraggingFurniture, next.WorkDisplay, next.KeepWorkingUntilInterrupted));
            yield break;
        }

        movement = null;
        CharacterAction nextAction = standUpNextAction;
        string nextController = nextAction == CharacterAction.Idle ? ControlledBy.None : standUpController;
        PlayState(animations.StateHash(nextAction));
        UpdateReportedState(nextAction, null, nextController, updateAction: true, updateSeat: true);
        FinishActive(ResultStatus.Completed);
        if (nextAction == CharacterAction.Idle) RequestFaceCamera();
    }

    private void OnDisable()
    {
        roomMotion.Reset();
        FinishActive(ResultStatus.Failed, ResultReasons.NotPossible);
        pendingChair = null;
        StopMovement();
        standingWaveActive = false;
        seatedWaveLookBlend = 0f;
        standingWaveLookWeight = 0f;
        ResetVrmLookAtIfNeeded();
        FinishWorkDisplay(StatusDisplayState.Ready);
        if (seated) transform.position = standPosition;
        seated = false;
        standingUp = false;
        if (footIK != null)
        {
            footIK.Weight = 0f;
            footIK.ClearPins();
        }
        UpdateReportedState(CurrentAction, null, ControlledBy.None, updateAction: false, updateSeat: true);
    }

    private void NotifyExternalAction(string controller)
    {
        if (controller == ControlledBy.Agent || controller == ControlledBy.User)
            ExternalActionStarted?.Invoke();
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

    private static bool TryResolveSeatedUpperGesture(string stateName, out string upperStateName)
    {
        upperStateName = null;
        if (Serene.Characters.CameraFacingRules.IsWaveGestureState(stateName))
        {
            upperStateName = UpperBodyOverlay.WaveUpperStateName;
            return true;
        }
        return false;
    }

    private bool CanPlaySeatedGesture(string stateName, bool allowInterrupt = false) =>
        InSeatedPose &&
        (allowInterrupt || seatedGesture == null) &&
        TryResolveSeatedUpperGesture(stateName, out string upperStateName) &&
        upperBodyOverlay != null && upperBodyOverlay.CanPlayUpperGesture(upperStateName);

    private bool PlayGestureCore(string stateName, string controller, string interruptReason,
        System.Action<string, string> outcome, bool allowInterruptGesture)
    {
        if (InSeatedPose && TryResolveSeatedUpperGesture(stateName, out string upperStateName))
        {
            if (!CanPlaySeatedGesture(stateName, allowInterruptGesture))
                return false;
            if (seatedGesture != null)
            {
                if (CurrentAction != CharacterAction.Working) FinishActive(ResultStatus.Cancelled, interruptReason);
                StopSeatedGesture();
            }
            if (!upperBodyOverlay.TryBeginUpperGesture(upperStateName))
                return false;

            // The wave owns the upper body only. Keep the current task, its owner and its completion callback.
            if (CurrentAction == CharacterAction.Working)
                workWaveOutcome = outcome;
            else
            {
                activeOutcome = outcome;
                NotifyExternalAction(controller);
                UpdateReportedState(CharacterAction.Sitting, SeatFurnitureId, controller, updateAction: false, updateSeat: false);
            }
            RequestFaceCamera();
            seatedGesture = StartCoroutine(WatchSeatedGesture(upperStateName));
            return true;
        }

        bool canInterruptAmbient = !string.Equals(controller, ControlledBy.None, System.StringComparison.Ordinal) &&
                                   IsAmbientGesturing;
        bool canInterruptCurrent = allowInterruptGesture || canInterruptAmbient;

        if (seated || standingUp) return false;
        if (CurrentAction != CharacterAction.Idle)
        {
            if (!(canInterruptCurrent && CurrentAction == CharacterAction.Gesturing))
                return false;
        }
        else if (movement != null)
        {
            return false;
        }

        if (!TryResolveGestureHash(stateName, out int stateHash) || !CanPlayState(stateHash))
            return false;

        if (canInterruptCurrent && CurrentAction == CharacterAction.Gesturing)
        {
            FinishActive(ResultStatus.Cancelled, interruptReason);
            StopMovement();
        }

        bool isWave = Serene.Characters.CameraFacingRules.IsWaveGestureState(stateName);
        if (!PlayState(stateHash)) return false;

        standingWaveActive = isWave;
        activeOutcome = outcome;
        NotifyExternalAction(controller);
        if (isWave || !string.Equals(controller, ControlledBy.None, System.StringComparison.Ordinal))
            RequestFaceCamera();
        UpdateReportedState(CharacterAction.Gesturing, SeatFurnitureId, controller, updateAction: true, updateSeat: false);
        movement = StartCoroutine(WatchGesture(stateHash));
        return true;
    }

    private IEnumerator WatchSeatedGesture(string upperStateName)
    {
        bool working = CurrentAction == CharacterAction.Working;
        void FinishWave(string status, string reason = null)
        {
            if (working) FinishWorkWave(status, reason);
            else FinishActive(status, reason);
        }
        bool entered = false;
        float entryElapsed = 0f;
        const float entryTimeout = 1.5f;
        float playElapsed = 0f;
        const float maxPlayDuration = 15f;

        while (true)
        {
            yield return null;
            if (animator == null || !animator.isActiveAndEnabled || upperBodyOverlay == null ||
                !InSeatedPose)
            {
                upperBodyOverlay?.EndUpperGesture();
                seatedGesture = null;
                if (!working && InSeatedPose)
                    UpdateReportedState(CharacterAction.Sitting, SeatFurnitureId, ControlledBy.None, updateAction: false, updateSeat: false);
                FinishWave(ResultStatus.Failed, ResultReasons.NotPossible);
                yield break;
            }

            if (!entered)
            {
                if (upperBodyOverlay.IsUpperGesturePlaying(upperStateName))
                {
                    entered = true;
                    continue;
                }
                entryElapsed += Time.deltaTime;
                if (entryElapsed > entryTimeout)
                {
                    upperBodyOverlay.EndUpperGesture();
                    seatedGesture = null;
                    if (!working) UpdateReportedState(CharacterAction.Sitting, SeatFurnitureId, ControlledBy.None, updateAction: false, updateSeat: false);
                    FinishWave(ResultStatus.Failed, ResultReasons.NotPossible);
                    yield break;
                }
                continue;
            }

            playElapsed += Time.deltaTime;
            if (upperBodyOverlay.IsUpperGestureFinished(upperStateName) ||
                !upperBodyOverlay.IsUpperGesturePlaying(upperStateName) ||
                playElapsed >= maxPlayDuration)
            {
                break;
            }
        }

        upperBodyOverlay?.EndUpperGesture();
        seatedGesture = null;
        if (!working) UpdateReportedState(CharacterAction.Sitting, SeatFurnitureId, ControlledBy.None, updateAction: false, updateSeat: false);
        FinishWave(ResultStatus.Completed);
        RequestFaceCamera();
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
                standingWaveActive = false;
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
                        standingWaveActive = false;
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

        standingWaveActive = false;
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

    private void AlignHipsToSeat(Transform hips, Vector3 hipsPosition, float maxSpeed = 4f)
    {
        if (hips == null) return;
        transform.position = Vector3.MoveTowards(transform.position,
            transform.position + hipsPosition - hips.position, maxSpeed * Time.deltaTime);
    }

    private bool PlayState(int state)
    {
        if (!CanPlayState(state)) return false;
        if (hasWalkRate && state != animations.StateHash(CharacterAction.Walking)) animator.SetFloat(WalkRate, 1f);

        animator.CrossFadeInFixedTime(state, animations.crossFadeSeconds, 0);
        return true;
    }
}
