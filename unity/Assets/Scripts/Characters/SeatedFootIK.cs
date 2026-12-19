using UnityEngine;

// Keeps both feet on the floor around sitting. The sitting clips lower the hips in place, so the character's
// root has to move to the seat while the clip plays; without IK the feet move with it and skate over the floor.
//
// Mecanim foot IK (the knees bend to match), in one of these modes:
// - Pinned: the feet stay at fixed floor spots. CapturePins() pins them where they stand (the "stand spots")
//   before sitting down; while the root moves to the seat only the hips travel, as when a person sits.
// - Floor: each foot keeps its horizontal position from the clip, moved to the floor height (seated).
// - Stepping: one foot at a time lifts and steps to a new spot. BeginStepToClip() after sitting down (from the
//   stand spots to where the seated clip puts the feet, then Floor); BeginStepToStand() before standing up
//   (back to the stand spots, then Pinned for the stand-up). A lifted foot moving is a step, not a slide.
// RotatePins() swivels the spots with the body when it turns on the seat.
//
// CharacterActionController adds this to the Animator's object and drives Weight. Needs the IK Pass on the
// base layer of the Animator Controller.
[DisallowMultipleComponent]
public sealed class SeatedFootIK : MonoBehaviour
{
    private enum Mode { None, Pinned, Floor, Stepping }

    private const float StepSeconds = 0.3f;
    private const float StepHeight = 0.04f;

    [SerializeField, Min(0f)] private float seatedFootForwardOffset = 0.08f;

    private Animator animator;
    private Mode mode;
    private bool capturePending;
    private bool hasStandSpots;
    private bool stepToStand;
    private int stepFoot;          // 0 = left, 1 = right
    private bool floorStartPending;
    private float standHalfWidth = 0.085f;
    private float stepTime;
    private readonly Vector3[] pin = new Vector3[2];
    private readonly Quaternion[] pinRotation = { Quaternion.identity, Quaternion.identity };
    private readonly Vector3[] stepFrom = new Vector3[2];
    private readonly Quaternion[] stepFromRotation = { Quaternion.identity, Quaternion.identity };
    private readonly Vector3[] standSpot = new Vector3[2];
    private readonly Quaternion[] standRotation = { Quaternion.identity, Quaternion.identity };

    // 0 = the clip's feet, 1 = feet held by this component.
    public float Weight { get; set; }
    // World height of the floor the character sits above.
    public float FloorY { get; set; }
    // Forward direction of the chair/seat used to place seated feet slightly forward.
    public Vector3 SeatForward { get; set; }
    public bool IsHolding => mode != Mode.None || capturePending;
    public bool IsStepping => mode == Mode.Stepping;

    private void Awake() => animator = GetComponent<Animator>();

    // Pins the feet where the clip puts them on the next animation update, and remembers them as stand spots.
    public void CapturePins()
    {
        capturePending = true;
        mode = Mode.None;
    }

    public void ClearPins()
    {
        capturePending = false;
        hasStandSpots = false;
        mode = Mode.None;
        SeatForward = Vector3.zero;
    }

    public void BeginStepToClip() => BeginStep(toStand: false);

    public void BeginStepToStand()
    {
        if (!hasStandSpots) return;
        if (mode == Mode.Pinned &&
            Vector3.ProjectOnPlane(pin[0] - standSpot[0], Vector3.up).sqrMagnitude < 0.0004f &&
            Vector3.ProjectOnPlane(pin[1] - standSpot[1], Vector3.up).sqrMagnitude < 0.0004f)
            return;
        BeginStep(toStand: true);
    }

    // Turns the spots around `pivot` with the body (turning on the seat).
    public void RotatePins(Vector3 pivot, Quaternion delta)
    {
        for (int i = 0; i < 2; i++)
        {
            pin[i] = pivot + delta * (pin[i] - pivot);
            pinRotation[i] = delta * pinRotation[i];
            stepFrom[i] = pivot + delta * (stepFrom[i] - pivot);
            stepFromRotation[i] = delta * stepFromRotation[i];
            standSpot[i] = pivot + delta * (standSpot[i] - pivot);
            standRotation[i] = delta * standRotation[i];
        }
    }

    private void BeginStep(bool toStand)
    {
        if (mode == Mode.None) return;
        // From Floor mode the step starts at the clip's feet, read on the next IK update.
        if (mode == Mode.Floor) floorStartPending = true;
        stepToStand = toStand;
        stepFoot = 0;
        stepTime = 0f;
        stepFrom[0] = pin[0];
        stepFrom[1] = pin[1];
        stepFromRotation[0] = pinRotation[0];
        stepFromRotation[1] = pinRotation[1];
        mode = Mode.Stepping;
    }

    private void OnAnimatorIK(int layerIndex)
    {
        if (layerIndex != 0 || animator == null || !animator.isHuman) return;
        AvatarIKGoal[] goals = { AvatarIKGoal.LeftFoot, AvatarIKGoal.RightFoot };
        float[] ankle = { animator.leftFeetBottomHeight, animator.rightFeetBottomHeight };
        Vector3 bodyForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        bool hasBodyForward = bodyForward.sqrMagnitude > 0.0001f;
        Quaternion bodyFlatRotation = hasBodyForward
            ? Quaternion.LookRotation(bodyForward.normalized, Vector3.up)
            : Quaternion.identity;

        var clip = new Vector3[2];
        var clipRotation = new Quaternion[2];
        for (int i = 0; i < 2; i++)
        {
            clip[i] = animator.GetIKPosition(goals[i]);
            clipRotation[i] = hasBodyForward ? bodyFlatRotation : Flat(animator.GetIKRotation(goals[i]));
        }

        if (capturePending)
        {
            // Some retargeted clips report the same IK goal for both feet on the first pass.
            // In that case use the animated stance instead of pinning both ankles to one point.
            if (Vector3.Dot(clip[1] - clip[0], transform.right) < 0.08f)
            {
                Transform left = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
                Transform right = animator.GetBoneTransform(HumanBodyBones.RightFoot);
                Vector3 mid = left != null && right != null
                    ? (left.position + right.position) * 0.5f : transform.position;
                float half = left != null && right != null
                    ? Mathf.Clamp(Vector3.Dot(right.position - left.position, transform.right) * 0.5f, 0.06f, 0.13f)
                    : 0.075f;
                clip[0] = mid - transform.right * half;
                clip[1] = mid + transform.right * half;
            }
            for (int i = 0; i < 2; i++)
            {
                pin[i] = standSpot[i] = clip[i];
                pinRotation[i] = standRotation[i] = clipRotation[i];
            }
            Vector3 sep = Vector3.ProjectOnPlane(standSpot[1] - standSpot[0], Vector3.up);
            standHalfWidth = Mathf.Clamp(sep.magnitude * 0.5f, 0.06f, 0.13f);
            capturePending = false;
            hasStandSpots = true;
            mode = Mode.Pinned;
        }
        if (floorStartPending)
        {
            // Floor mode held the clip's feet: start the step from exactly those goals.
            for (int i = 0; i < 2; i++)
            {
                ResolveSeatedFootGoal(i, clip, clipRotation, out Vector3 seatedPos, out Quaternion seatedRot);
                pin[i] = stepFrom[i] = seatedPos;
                pinRotation[i] = stepFromRotation[i] = seatedRot;
            }
            floorStartPending = false;
        }

        if (mode == Mode.Stepping) AdvanceStep(clip, clipRotation);

        AvatarIKHint[] hints = { AvatarIKHint.LeftKnee, AvatarIKHint.RightKnee };
        HumanBodyBones[] upperLegs = { HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg };
        Vector3 hintForward = hasBodyForward
            ? bodyForward
            : Vector3.ProjectOnPlane(SeatForward, Vector3.up);
        bool hasHintForward = hintForward.sqrMagnitude > 0.0001f;
        Vector3 forwardDir = hasHintForward ? hintForward.normalized : Vector3.zero;

        float weight = mode == Mode.None ? 0f : Mathf.Clamp01(Weight);
        for (int i = 0; i < 2; i++)
        {
            animator.SetIKPositionWeight(goals[i], weight);
            animator.SetIKRotationWeight(goals[i], weight);
            Transform upperLeg = weight > 0f && hasHintForward ? animator.GetBoneTransform(upperLegs[i]) : null;
            if (upperLeg != null)
            {
                animator.SetIKHintPositionWeight(hints[i], weight);
                animator.SetIKHintPosition(hints[i], upperLeg.position + forwardDir * 0.55f + Vector3.down * 0.05f);
            }
            else
            {
                animator.SetIKHintPositionWeight(hints[i], 0f);
            }
            if (weight <= 0f) continue;

            // The foot goal is the ankle; the sole is `ankle` below it.
            Vector3 position;
            Quaternion goalRotation;
            if (mode == Mode.Floor)
            {
                ResolveSeatedFootGoal(i, clip, clipRotation, out position, out goalRotation);
            }
            else
            {
                position = pin[i];
                goalRotation = pinRotation[i];
            }
            float lift = mode == Mode.Stepping && i == stepFoot ? Mathf.Sin(Mathf.Clamp01(stepTime / StepSeconds) * Mathf.PI) * StepHeight : 0f;
            position.y = FloorY + ankle[i] + lift;
            animator.SetIKPosition(goals[i], position);
            animator.SetIKRotation(goals[i], goalRotation);
        }
    }

    private void ResolveSeatedFootGoal(int footIndex, Vector3[] clip, Quaternion[] clipRotation,
        out Vector3 position, out Quaternion rotation)
    {
        position = clip[footIndex];
        rotation = clipRotation[footIndex];
        Vector3 flatForward = Vector3.ProjectOnPlane(SeatForward, Vector3.up);
        if (flatForward.sqrMagnitude <= 0.0001f) return;

        flatForward.Normalize();
        Vector3 seatRight = Vector3.Cross(Vector3.up, flatForward);
        Vector3 mid = (clip[0] + clip[1]) * 0.5f;
        float forwardOffset = Vector3.Dot(clip[footIndex] - mid, flatForward) + seatedFootForwardOffset;
        float sideOffset = footIndex == 0 ? -standHalfWidth : standHalfWidth;
        position = mid + flatForward * forwardOffset + seatRight * sideOffset;
        rotation = Quaternion.LookRotation(flatForward, Vector3.up);
    }

    private void AdvanceStep(Vector3[] clip, Quaternion[] clipRotation)
    {
        stepTime += Time.deltaTime;
        float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(stepTime / StepSeconds));
        int i = stepFoot;
        Vector3 to;
        Quaternion toRotation;
        if (stepToStand)
        {
            to = standSpot[i];
            toRotation = standRotation[i];
        }
        else
        {
            ResolveSeatedFootGoal(i, clip, clipRotation, out to, out toRotation);
        }
        pin[i] = Vector3.Lerp(stepFrom[i], to, t);
        pinRotation[i] = Quaternion.Slerp(stepFromRotation[i], toRotation, t);
        if (stepTime < StepSeconds) return;

        stepFoot++;
        stepTime = 0f;
        if (stepFoot < 2) return;
        mode = stepToStand ? Mode.Pinned : Mode.Floor;
    }

    private static Quaternion Flat(Quaternion rotation)
    {
        Vector3 toes = Vector3.ProjectOnPlane(rotation * Vector3.forward, Vector3.up);
        return toes.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(toes, Vector3.up) : rotation;
    }
}
