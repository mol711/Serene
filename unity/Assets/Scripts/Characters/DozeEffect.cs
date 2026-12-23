using UnityEngine;
using UniVRM10;

// Shared dozing effect used by both the mascot stage and room ambient behavior (ticket I1):
// fades the eyelids shut (VRM Blink), pauses automatic blinking, and nods the neck slightly with slow breathing.
[DisallowMultipleComponent]
public sealed class DozeEffect : MonoBehaviour
{
    public const float HeadAngle = 16f;
    public const float BreathAngle = 2.5f;
    public const float FadeSeconds = 1.5f;
    public const float BreathFrequency = 0.9f;

    private Animator animator;
    private CharacterExpressionController expressions;
    private Vrm10Instance vrm;
    private bool dozing;
    private float amount;

    public bool IsDozing => dozing;
    public float Amount => amount;

    // When true, an external owner (MascotStage) calls ApplyFrame at its exact point in LateUpdate.
    internal bool ExternalDrive { get; set; }

    public static DozeEffect EnsureOn(GameObject target)
    {
        if (target == null) return null;
        DozeEffect existing = target.GetComponent<DozeEffect>();
        return existing != null ? existing : target.AddComponent<DozeEffect>();
    }

    public void SetDozing(bool value)
    {
        dozing = value;
    }

    public void ResetImmediate()
    {
        bool hadAmount = amount > 0f;
        dozing = false;
        amount = 0f;
        ResolveTargets();
        if (expressions != null) expressions.AutoBlinkPaused = false;
        if (hadAmount && vrm != null && vrm.Runtime != null && vrm.Runtime.Expression != null)
            vrm.Runtime.Expression.SetWeight(ExpressionKey.Blink, 0f);
    }

    private void Awake()
    {
        ResolveTargets();
    }

    private void OnDisable()
    {
        ResetImmediate();
    }

    private void LateUpdate()
    {
        if (ExternalDrive) return;
        ApplyFrame(Time.unscaledDeltaTime, Time.unscaledTime);
    }

    internal void ApplyFrame(float deltaTime, float unscaledTime)
    {
        ResolveTargets();
        float target = dozing ? 1f : 0f;
        float previous = amount;
        float step = deltaTime > 0f ? deltaTime / FadeSeconds : 0f;
        amount = Mathf.MoveTowards(amount, target, step);

        // Dozing owns the blink weight: automatic blinking waits until the eyes are open again.
        if (expressions != null) expressions.AutoBlinkPaused = amount > 0f;
        if (previous <= 0f && amount <= 0f) return;

        // Only while dozing or waking up: other expressions keep the blink weight otherwise.
        if (vrm != null && vrm.Runtime != null && vrm.Runtime.Expression != null)
            vrm.Runtime.Expression.SetWeight(ExpressionKey.Blink, amount);
        if (amount <= 0f) return;

        Transform neck = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Neck) : null;
        if (neck == null) return;
        float breath = Mathf.Sin(unscaledTime * BreathFrequency) * BreathAngle;
        neck.rotation = Quaternion.AngleAxis((HeadAngle + breath) * amount, transform.right) * neck.rotation;
    }

    private void ResolveTargets()
    {
        if (animator == null) animator = GetComponentInChildren<Animator>();
        if (expressions == null) expressions = GetComponent<CharacterExpressionController>();
        if (vrm == null) vrm = GetComponentInChildren<Vrm10Instance>();
    }
}
