using System.Collections.Generic;
using UnityEngine;

// Small additive movements on top of the humanoid clips. Only rotates bones, never the character
// root, seat, or furniture. Authored gestures, reading, sleeping and camera contact have priority.
internal sealed class RoomLifeMotion
{
    private EditableFurniture seat;
    private Transform papers;
    private Vector3 preview;
    private float previewUntil, attendUntil;
    private float seatedTime, focusTime, nextFocus, phase, lineTime;
    private float rest, desk, work, yaw, pitch, lean, roll;
    private bool lookingAway;
    private readonly System.Random random = new System.Random();

    public bool Attending => Time.time < attendUntil;
    public void Attend() => attendUntil = Time.time + 2.4f;

    public void Preview(Vector3 destination)
    {
        preview = destination;
        previewUntil = Time.time + 0.65f;
        attendUntil = 0f;
    }

    public void CancelPreview() => previewUntil = 0f;

    public void Reset()
    {
        seat = null;
        papers = null;
        previewUntil = attendUntil = 0f;
        seatedTime = focusTime = nextFocus = phase = lineTime = 0f;
        rest = desk = work = yaw = pitch = lean = roll = 0f;
        lookingAway = false;
    }

    public void BindSeat(EditableFurniture chair, IReadOnlyList<EditableFurniture> furniture,
        Vector3 hips, Vector3 forward)
    {
        if (chair != seat || seatedTime <= 0f)
        {
            seatedTime = focusTime = lineTime = 0f;
            nextFocus = 6f + (float)random.NextDouble() * 5f;
            lookingAway = false;
        }
        seat = chair;
        papers = null;
        if (IsBed || furniture == null) return;

        // The desk collider also contains the inkwell and quill. The paper node marks the actual
        // working surface, even after the user moved or rotated the furniture.
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < furniture.Count; i++)
        {
            EditableFurniture item = furniture[i];
            if (item == null || !item.isActiveAndEnabled || item.ModelId != "room-desk") continue;
            foreach (Transform child in item.GetComponentsInChildren<Transform>())
            {
                if (child.name != "Papers") continue;
                Vector3 offset = child.position - hips;
                if (Vector3.Dot(offset, forward) > 0f && offset.sqrMagnitude < nearest)
                {
                    papers = child;
                    nearest = offset.sqrMagnitude;
                }
            }
        }
    }

    private bool IsBed => seat != null && seat.ModelId == AmbientBehavior.BedModelId;

    public void Apply(CharacterActionController owner, Animator rig, bool hasOverlay)
    {
        if (MascotRuntime.IsActive || rig == null || !rig.isActiveAndEnabled || !rig.isHuman)
        {
            if (seat != null || rest > 0f || desk > 0f || Attending) Reset();
            return;
        }

        Transform root = owner.transform;
        Transform hips = rig.GetBoneTransform(HumanBodyBones.Hips);
        Transform head = rig.GetBoneTransform(HumanBodyBones.Head);
        if (hips == null || head == null) return;
        float dt = Time.deltaTime;
        bool quiet = !hasOverlay && !owner.IsSeatedGesturing && !Attending;
        bool seated = owner.CanChangeSeatActivity && seat != null;
        bool working = seated && owner.CurrentAction == CharacterAction.Working;
        bool standing = owner.IsStandingIdle;
        if (!seated) seatedTime = 0f;
        if (quiet && (standing || seated))
        {
            if (seated) seatedTime += dt;
            phase += dt;
            focusTime += dt;
            if (focusTime >= nextFocus)
            {
                lookingAway = !lookingAway;
                focusTime = 0f;
                nextFocus = lookingAway ? 1.7f + 2.6f * (float)random.NextDouble()
                    : 7f + 10f * (float)random.NextDouble();
            }
        }

        bool bed = seated && IsBed;
        bool table = seated && !bed && papers != null && papers.gameObject.activeInHierarchy &&
            IsInReach(root.InverseTransformDirection(papers.position - hips.position), rig.humanScale);
        bool glance = lookingAway;
        if (table && quiet && !glance) lineTime += dt * (working ? 0.32f : 0.19f);
        float cycle = Mathf.Repeat(lineTime, 1f);
        float track = Mathf.SmoothStep(-0.045f, 0.049f, Mathf.InverseLerp(0.06f, 0.71f, cycle))
            - Mathf.SmoothStep(0f, 0.094f, Mathf.InverseLerp(0.83f, 1f, cycle));
        float breath = Mathf.Sin(phase * 1.54f) * 0.65f;
        float shift = Mathf.Sin(phase * 0.38f) + 0.5f * Mathf.Sin(phase * 0.17f);
        float targetLean = 0f, targetRoll = 0f, targetYaw = 0f, targetPitch = 0f;
        bool previewing = Time.time < previewUntil && quiet;
        if (previewing)
        {
            Aim(root, preview - head.position, out targetYaw, out targetPitch);
            targetLean = 4f;
        }
        else if (quiet && (seated || standing))
        {
            if (table)
            {
                Aim(root, papers.position + root.right * (track * 1.6f) - head.position, out targetYaw, out targetPitch);
                targetLean = working ? 18f : 12f;
                targetPitch = Mathf.Min(targetPitch, 16f);
                if (glance)
                {
                    targetLean = working ? 14f : 8f;
                    targetPitch = 5f;
                    targetYaw = -21f;
                }
                targetRoll = -2.5f + shift;
            }
            else if (bed)
            {
                // Lean on one palm, occasionally lifting the chin to look across the room.
                targetLean = glance ? -7f : 4f;
                targetRoll = -7f + 2.2f * shift;
                targetYaw = glance ? -34f : 9f + 3f * shift;
                targetPitch = glance ? -3f : 14f;
            }
            else
            {
                targetLean = standing ? 0.8f : 7f;
                targetRoll = 1.8f * shift;
                targetYaw = glance ? 29f : -11f + 3f * shift;
                targetPitch = glance ? 4f : (standing ? 12f : 17f);
            }
            targetLean += breath;
            if (seated) targetLean += 3.5f * Mathf.Exp(-seatedTime * 3f);
        }

        float release = !quiet || (!standing && !seated) ? 14f : 4.5f;
        float follow = 1f - Mathf.Exp(-release * dt);
        float look = 1f - Mathf.Exp(-(previewing ? 11f : release + 2f) * dt);
        yaw = Mathf.Lerp(yaw, targetYaw, look);
        pitch = Mathf.Lerp(pitch, targetPitch, look);
        lean = Mathf.Lerp(lean, targetLean, follow);
        roll = Mathf.Lerp(roll, targetRoll, follow);
        rest = Blend(rest, quiet && bed, dt);
        desk = Blend(desk, quiet && table, dt);
        work = Blend(work, quiet && working && table, dt);
        if (Mathf.Abs(lean) + Mathf.Abs(yaw) + Mathf.Abs(pitch) + Mathf.Abs(roll) < 0.01f && desk <= 0f && rest <= 0f)
            return;

        // Spread the bend over the back. Keep the gaze on the page as the shoulders come forward.
        Transform spine = rig.GetBoneTransform(HumanBodyBones.Spine);
        Transform chest = rig.GetBoneTransform(HumanBodyBones.Chest);
        Transform neck = rig.GetBoneTransform(HumanBodyBones.Neck);
        Rotate(spine, root, lean * (chest == null ? 1f : 0.65f), yaw * 0.12f, roll * 0.65f);
        Rotate(chest, root, lean * 0.35f, yaw * 0.10f, roll * 0.35f);
        float nod = pitch - lean * 0.78f;
        Rotate(neck, root, nod * 0.38f, yaw * 0.30f, -roll * 0.19f);
        Rotate(head, root, nod * (neck == null ? 1f : 0.62f), yaw * (neck == null ? 0.78f : 0.48f), -roll * 0.27f);

        if (rest > 0f)
        {
            Vector3 support = hips.position + root.right * 0.205f - root.forward * 0.14f - Vector3.up * 0.077f;
            Reach(rig, root, true, support, root.right + root.forward * 0.5f, rest, false);
        }
        if (desk > 0f && papers != null)
        {
            // Hold one corner. With the other hand follow a line, pause, then return to the margin.
            float lift = Mathf.Sin(Mathf.PI * Mathf.InverseLerp(0.78f, 1f, cycle));
            Vector3 edge = papers.position - root.forward * 0.20f + Vector3.up * 0.069f;
            Vector3 trace = edge + root.right * (0.115f + track * work)
                + root.forward * (0.022f * work) + Vector3.up * (lift * 0.018f * work);
            if (work > 0f)
                Reach(rig, root, false, edge - root.right * 0.165f, root.forward + root.right * 0.55f, work, true);
            Reach(rig, root, true, trace, root.forward - root.right * 0.45f, desk, true);
        }
    }

    private static float Blend(float value, bool active, float dt) =>
        Mathf.MoveTowards(value, active ? 1f : 0f, dt / (active ? 0.82f : 0.32f));

    internal static bool IsInReach(Vector3 offset, float scale) =>
        offset.z >= 0.36f && offset.z <= 0.78f * scale && Mathf.Abs(offset.x) < 0.25f * scale &&
        offset.y > 0.04f && offset.y < 0.33f * scale;

    private static void Aim(Transform root, Vector3 direction, out float yaw, out float pitch)
    {
        Vector3 local = root.InverseTransformDirection(direction);
        yaw = Mathf.Clamp(Mathf.Atan2(local.x, Mathf.Max(0.05f, local.z)) * Mathf.Rad2Deg, -42f, 42f);
        pitch = Mathf.Clamp(-Mathf.Atan2(local.y, new Vector2(local.x, local.z).magnitude) * Mathf.Rad2Deg, -10f, 24f);
    }

    private static void Rotate(Transform bone, Transform root, float bend, float turn, float bank)
    {
        if (bone == null) return;
        bone.rotation = Quaternion.AngleAxis(turn, Vector3.up) * Quaternion.AngleAxis(bank, root.forward)
            * Quaternion.AngleAxis(bend, root.right) * bone.rotation;
    }

    // Two-bone reach after the torso bend. Solve using actual limb lengths so a shorter avatar never
    // stretches its bones. The pole keeps the elbow outside the body and clear of the tabletop.
    private static void Reach(Animator rig, Transform root, bool right, Vector3 target,
        Vector3 fingers, float weight, bool atDesk)
    {
        Transform upper = rig.GetBoneTransform(right ? HumanBodyBones.RightUpperArm : HumanBodyBones.LeftUpperArm);
        Transform lower = rig.GetBoneTransform(right ? HumanBodyBones.RightLowerArm : HumanBodyBones.LeftLowerArm);
        Transform hand = rig.GetBoneTransform(right ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand);
        if (upper == null || lower == null || hand == null) return;

        float side = right ? 1f : -1f;
        float t = Mathf.SmoothStep(0f, 1f, weight);
        if (atDesk) target.y += Mathf.Sin(t * Mathf.PI) * 0.11f;
        Vector3 direction = target - upper.position;
        float a = Vector3.Distance(upper.position, lower.position);
        float b = Vector3.Distance(lower.position, hand.position);
        if (a < 0.01f || b < 0.01f || direction.sqrMagnitude < 0.0001f) return;
        float d = Mathf.Clamp(direction.magnitude, Mathf.Abs(a - b) + 0.005f, a + b - 0.004f);
        direction.Normalize();
        Vector3 pole = atDesk ? root.right * side * 1.4f - Vector3.up : -root.forward + root.right * side * 0.31f;
        Vector3 bend = Vector3.ProjectOnPlane(pole, direction).normalized;
        float along = (d * d + a * a - b * b) / (2f * d);
        Vector3 elbow = upper.position + direction * along + bend * Mathf.Sqrt(Mathf.Max(0f, a * a - along * along));

        Quaternion upperStart = upper.localRotation, lowerStart = lower.localRotation, handStart = hand.localRotation;
        upper.rotation = Quaternion.FromToRotation(lower.position - upper.position, elbow - upper.position) * upper.rotation;
        lower.rotation = Quaternion.FromToRotation(hand.position - lower.position,
            upper.position + direction * d - lower.position) * lower.rotation;

        Transform index = rig.GetBoneTransform(right ? HumanBodyBones.RightIndexProximal : HumanBodyBones.LeftIndexProximal);
        Transform little = rig.GetBoneTransform(right ? HumanBodyBones.RightLittleProximal : HumanBodyBones.LeftLittleProximal);
        if (index != null && little != null)
        {
            Vector3 palm = (index.position + little.position) * 0.5f - hand.position;
            Vector3 normal = Vector3.Cross(palm, (little.position - index.position) * side);
            if (normal.sqrMagnitude > 1e-8f)
            {
                Quaternion basis = Quaternion.LookRotation(palm, normal);
                Quaternion goal = Quaternion.LookRotation(fingers.normalized - Vector3.up * (atDesk ? 0.22f : 0.16f));
                hand.rotation = goal * Quaternion.Inverse(basis) * hand.rotation;
            }
        }
        upper.localRotation = Quaternion.Slerp(upperStart, upper.localRotation, t);
        lower.localRotation = Quaternion.Slerp(lowerStart, lower.localRotation, t);
        hand.localRotation = Quaternion.Slerp(handStart, hand.localRotation, t);
    }
}
