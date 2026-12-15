using System;
using System.Collections.Generic;
using UnityEngine;

// Drives the Animator's "Upper Body" layer while seated in Working or Sitting (motion-studio-spec 10.5).
// Keeps the layer weight at 0 whenever the Base Layer is outside Working/Sitting, in transition, or the
// target upper-body state has no Motion assigned, so appearance and seated foot IK stay unchanged until
// an upper-body clip is assigned.
[DisallowMultipleComponent]
public sealed class UpperBodyOverlay : MonoBehaviour
{
    public const string LayerName = "Upper Body";
    public const string EmptyStateName = "Empty";
    public const string WorkingUpperStateName = "Working_Upper";
    public const string SittingUpperStateName = "Sitting_Upper";
    public const float DefaultFadeSeconds = 0.25f;

    public readonly struct Decision
    {
        public readonly string StateName;
        public readonly float TargetWeight;

        public Decision(string stateName, float targetWeight)
        {
            StateName = stateName;
            TargetWeight = targetWeight;
        }
    }

    [SerializeField, Min(0.001f)] private float fadeSeconds = DefaultFadeSeconds;

    private Animator animator;
    private CharacterActionController actionController;
    private CharacterAnimationSettings animationSettings;
    private RuntimeAnimatorController observedController;
    private int upperLayerIndex = -1;
    private int workingBaseHash;
    private int sittingBaseHash;
    private int emptyUpperHash;
    private int workingUpperHash;
    private int sittingUpperHash;
    private int currentUpperStateHash;
    private bool? hasWorkingMotion;
    private bool? hasSittingMotion;
    private float currentWeight;
    private readonly List<AnimatorClipInfo> clipInfoBuffer = new List<AnimatorClipInfo>(4);

    public float CurrentWeight => currentWeight;

    public static Decision Decide(
        int baseStateFullPathHash,
        bool baseInTransition,
        int workingStateHash,
        int sittingStateHash,
        bool hasWorkingMotion,
        bool hasSittingMotion)
    {
        if (baseInTransition)
            return new Decision(null, 0f);

        if (workingStateHash != 0 && baseStateFullPathHash == workingStateHash)
            return new Decision(WorkingUpperStateName, hasWorkingMotion ? 1f : 0f);

        if (sittingStateHash != 0 && baseStateFullPathHash == sittingStateHash)
            return new Decision(SittingUpperStateName, hasSittingMotion ? 1f : 0f);

        return new Decision(null, 0f);
    }

    public static float StepWeight(float currentWeight, float targetWeight, float deltaTime, float fadeDuration = DefaultFadeSeconds)
    {
        float clampedCurrent = Mathf.Clamp01(currentWeight);
        float clampedTarget = Mathf.Clamp01(targetWeight);
        if (fadeDuration <= 0f) return clampedTarget;
        if (deltaTime <= 0f) return clampedCurrent;
        return Mathf.MoveTowards(clampedCurrent, clampedTarget, deltaTime / fadeDuration);
    }

    internal void Configure(Animator targetAnimator, CharacterAnimationSettings settings)
    {
        animator = targetAnimator;
        animationSettings = settings;
        ResolveBaseStateHashes();
        ResetLayerBindings();
    }

    private void Awake()
    {
        animator = GetComponent<Animator>();
        if (animator == null) animator = GetComponentInChildren<Animator>();
        actionController = GetComponent<CharacterActionController>();
        if (actionController == null) actionController = GetComponentInParent<CharacterActionController>();
        ResolveBaseStateHashes();
        ResetLayerBindings();
    }

    private void OnDisable()
    {
        currentWeight = 0f;
        currentUpperStateHash = 0;
        if (animator != null && upperLayerIndex >= 0 && upperLayerIndex < animator.layerCount)
            animator.SetLayerWeight(upperLayerIndex, 0f);
    }

    private void Update()
    {
        RefreshBindingsIfNeeded();
        if (animator == null || !animator.isActiveAndEnabled || upperLayerIndex < 0 || upperLayerIndex >= animator.layerCount)
            return;

        UpdateMotionObservation();

        bool baseInTransition = animator.IsInTransition(0);
        int baseStateHash = animator.GetCurrentAnimatorStateInfo(0).fullPathHash;
        bool workingHasMotion = hasWorkingMotion == true && animator.HasState(upperLayerIndex, workingUpperHash);
        bool sittingHasMotion = hasSittingMotion == true && animator.HasState(upperLayerIndex, sittingUpperHash);

        Decision decision = Decide(
            baseStateHash,
            baseInTransition,
            workingBaseHash,
            sittingBaseHash,
            workingHasMotion,
            sittingHasMotion);

        int desiredUpperHash = ResolveUpperStateHash(decision.StateName);
        if (desiredUpperHash != 0 && animator.HasState(upperLayerIndex, desiredUpperHash))
        {
            if (currentUpperStateHash != desiredUpperHash)
            {
                if (currentWeight <= 0f)
                {
                    // Layer is invisible at weight 0: jump directly to avoid blending through Empty's default pose.
                    animator.Play(desiredUpperHash, upperLayerIndex, 0f);
                    currentUpperStateHash = desiredUpperHash;
                }
                else if (decision.TargetWeight > 0f)
                {
                    animator.CrossFadeInFixedTime(desiredUpperHash, fadeSeconds, upperLayerIndex);
                    currentUpperStateHash = desiredUpperHash;
                }
            }
        }

        currentWeight = StepWeight(currentWeight, decision.TargetWeight, Time.deltaTime, fadeSeconds);
        animator.SetLayerWeight(upperLayerIndex, currentWeight);

        if (desiredUpperHash == 0 && currentWeight <= 0f && currentUpperStateHash != 0 && currentUpperStateHash != emptyUpperHash)
        {
            if (animator.HasState(upperLayerIndex, emptyUpperHash))
                animator.Play(emptyUpperHash, upperLayerIndex, 0f);
            currentUpperStateHash = emptyUpperHash;
        }
    }

    private void RefreshBindingsIfNeeded()
    {
        if (animator == null)
        {
            animator = GetComponent<Animator>();
            if (animator == null) animator = GetComponentInChildren<Animator>();
        }
        if (actionController == null)
        {
            actionController = GetComponent<CharacterActionController>();
            if (actionController == null) actionController = GetComponentInParent<CharacterActionController>();
        }
        if (animationSettings == null && actionController != null)
        {
            animationSettings = actionController.AnimationSettings;
            ResolveBaseStateHashes();
        }
        if (animator == null) return;

        if (observedController != animator.runtimeAnimatorController)
            ResetLayerBindings();
    }

    private void ResolveBaseStateHashes()
    {
        CharacterAnimationSettings settings = animationSettings ?? (actionController != null ? actionController.AnimationSettings : null);
        workingBaseHash = ResolveFullPathHash(settings != null ? settings.working : null, "Base Layer.Working");
        sittingBaseHash = ResolveFullPathHash(settings != null ? settings.sitting : null, "Base Layer.Sitting");
    }

    private void ResetLayerBindings()
    {
        observedController = animator != null ? animator.runtimeAnimatorController : null;
        upperLayerIndex = animator != null && observedController != null ? animator.GetLayerIndex(LayerName) : -1;
        emptyUpperHash = Animator.StringToHash(LayerName + "." + EmptyStateName);
        workingUpperHash = Animator.StringToHash(LayerName + "." + WorkingUpperStateName);
        sittingUpperHash = Animator.StringToHash(LayerName + "." + SittingUpperStateName);
        hasWorkingMotion = null;
        hasSittingMotion = null;
        currentUpperStateHash = 0;
        currentWeight = 0f;

        if (animator != null && upperLayerIndex >= 0 && upperLayerIndex < animator.layerCount)
            animator.SetLayerWeight(upperLayerIndex, 0f);
    }

    private void UpdateMotionObservation()
    {
        if (animator.IsInTransition(upperLayerIndex))
        {
            int nextHash = animator.GetNextAnimatorStateInfo(upperLayerIndex).fullPathHash;
            if (nextHash == workingUpperHash)
                hasWorkingMotion = HasNextClip(upperLayerIndex);
            else if (nextHash == sittingUpperHash)
                hasSittingMotion = HasNextClip(upperLayerIndex);
            return;
        }

        int currentHash = animator.GetCurrentAnimatorStateInfo(upperLayerIndex).fullPathHash;
        if (currentHash == workingUpperHash)
            hasWorkingMotion = HasCurrentClip(upperLayerIndex);
        else if (currentHash == sittingUpperHash)
            hasSittingMotion = HasCurrentClip(upperLayerIndex);
    }

    private bool HasCurrentClip(int layerIndex)
    {
        clipInfoBuffer.Clear();
        animator.GetCurrentAnimatorClipInfo(layerIndex, clipInfoBuffer);
        for (int i = 0; i < clipInfoBuffer.Count; i++)
        {
            if (clipInfoBuffer[i].clip != null) return true;
        }
        return false;
    }

    private bool HasNextClip(int layerIndex)
    {
        clipInfoBuffer.Clear();
        animator.GetNextAnimatorClipInfo(layerIndex, clipInfoBuffer);
        for (int i = 0; i < clipInfoBuffer.Count; i++)
        {
            if (clipInfoBuffer[i].clip != null) return true;
        }
        return false;
    }

    private int ResolveUpperStateHash(string stateName)
    {
        if (string.Equals(stateName, WorkingUpperStateName, StringComparison.Ordinal))
            return workingUpperHash;
        if (string.Equals(stateName, SittingUpperStateName, StringComparison.Ordinal))
            return sittingUpperHash;
        return 0;
    }

    private static int ResolveFullPathHash(string configuredName, string fallbackFullPath)
    {
        string name = string.IsNullOrWhiteSpace(configuredName) ? fallbackFullPath : configuredName.Trim();
        string fullPath = name.IndexOf('.') >= 0 ? name : "Base Layer." + name;
        return Animator.StringToHash(fullPath);
    }
}
