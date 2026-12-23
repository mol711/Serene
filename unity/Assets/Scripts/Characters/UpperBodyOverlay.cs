using System;
using System.Collections.Generic;
using Serene.Shared.Contract;
using UnityEngine;

// Drives the Animator's "Upper Body" layer while seated in Working, Sitting, or ambient Reading (motion-studio-spec 10.5, ticket I2).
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
    public const string ReadingUpperStateName = "Reading_Upper";
    public const string WaveUpperStateName = "Wave_Upper";
    public const float DefaultFadeSeconds = 0.25f;
    private const int MaxReadingProbeWaitFrames = 3;

    private enum ReadingProbeState
    {
        Pending,
        InFlight,
        Done
    }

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
    private AmbientBehavior ambientBehavior;
    private CharacterAnimationSettings animationSettings;
    private RuntimeAnimatorController observedController;
    private int upperLayerIndex = -1;
    private int workingBaseHash;
    private int sittingBaseHash;
    private int emptyUpperHash;
    private int workingUpperHash;
    private int sittingUpperHash;
    private int readingUpperHash;
    private int waveUpperHash;
    private int currentUpperStateHash;
    private bool? hasWorkingMotion;
    private bool? hasSittingMotion;
    private bool? hasReadingMotion;
    private bool? hasWaveMotion;
    private string activeGestureUpperState;
    private ReadingProbeState readingProbeState = ReadingProbeState.Pending;
    private int probeReturnStateHash;
    private int probeWaitFrames;
    private float currentWeight;
    private readonly List<AnimatorClipInfo> clipInfoBuffer = new List<AnimatorClipInfo>(4);

    public float CurrentWeight => currentWeight;
    public bool HasReadingMotion => hasReadingMotion == true;
    public bool IsReadingUpperActive =>
        readingProbeState != ReadingProbeState.InFlight &&
        readingUpperHash != 0 &&
        currentUpperStateHash == readingUpperHash;

    public static Decision Decide(
        int baseStateFullPathHash,
        bool baseInTransition,
        int workingStateHash,
        int sittingStateHash,
        bool hasWorkingMotion,
        bool hasSittingMotion,
        bool isReading = false,
        bool hasReadingMotion = false,
        string gestureUpperStateName = null,
        bool hasGestureMotion = false)
    {
        if (baseInTransition)
            return new Decision(null, 0f);

        if (workingStateHash != 0 && baseStateFullPathHash == workingStateHash)
        {
            if (gestureUpperStateName == WaveUpperStateName)
                return new Decision(WaveUpperStateName, hasGestureMotion ? 1f : 0f);
            return new Decision(WorkingUpperStateName, hasWorkingMotion ? 1f : 0f);
        }

        if (sittingStateHash != 0 && baseStateFullPathHash == sittingStateHash)
        {
            if (!string.IsNullOrEmpty(gestureUpperStateName))
                return new Decision(gestureUpperStateName, hasGestureMotion ? 1f : 0f);
            if (isReading)
                return new Decision(ReadingUpperStateName, hasReadingMotion ? 1f : 0f);
            return new Decision(SittingUpperStateName, hasSittingMotion ? 1f : 0f);
        }

        return new Decision(null, 0f);
    }

    public bool CanPlayUpperGesture(string upperStateName)
    {
        RefreshBindingsIfNeeded();
        if (animator == null || !animator.isActiveAndEnabled || upperLayerIndex < 0 || upperLayerIndex >= animator.layerCount)
            return false;
        int hash = ResolveUpperStateHash(upperStateName);
        return hash != 0 && animator.HasState(upperLayerIndex, hash);
    }

    public bool TryBeginUpperGesture(string upperStateName)
    {
        if (!CanPlayUpperGesture(upperStateName))
            return false;
        int hash = ResolveUpperStateHash(upperStateName);
        activeGestureUpperState = upperStateName;
        if (currentWeight <= 0f)
            animator.Play(hash, upperLayerIndex, 0f);
        else
            animator.CrossFadeInFixedTime(hash, fadeSeconds, upperLayerIndex);
        currentUpperStateHash = hash;
        return true;
    }

    public void EndUpperGesture() => activeGestureUpperState = null;

    public bool IsUpperGesturePlaying(string upperStateName)
    {
        if (animator == null || !animator.isActiveAndEnabled || upperLayerIndex < 0 || upperLayerIndex >= animator.layerCount)
            return false;
        int hash = ResolveUpperStateHash(upperStateName);
        if (hash == 0) return false;
        if (animator.GetCurrentAnimatorStateInfo(upperLayerIndex).fullPathHash == hash)
            return true;
        return animator.IsInTransition(upperLayerIndex) &&
               animator.GetNextAnimatorStateInfo(upperLayerIndex).fullPathHash == hash;
    }

    public bool IsUpperGestureFinished(string upperStateName)
    {
        if (animator == null || !animator.isActiveAndEnabled || upperLayerIndex < 0 || upperLayerIndex >= animator.layerCount)
            return false;
        int hash = ResolveUpperStateHash(upperStateName);
        if (hash == 0 || animator.IsInTransition(upperLayerIndex)) return false;
        AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(upperLayerIndex);
        return info.fullPathHash == hash && info.normalizedTime >= 0.95f;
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
        ambientBehavior = actionController != null
            ? actionController.GetComponent<AmbientBehavior>()
            : GetComponent<AmbientBehavior>();
        if (ambientBehavior == null) ambientBehavior = GetComponentInParent<AmbientBehavior>();
        ResolveBaseStateHashes();
        ResetLayerBindings();
    }

    private void OnDisable()
    {
        currentWeight = 0f;
        currentUpperStateHash = 0;
        activeGestureUpperState = null;
        probeWaitFrames = 0;
        if (readingProbeState == ReadingProbeState.InFlight)
            readingProbeState = ReadingProbeState.Pending;
        if (animator != null && upperLayerIndex >= 0 && upperLayerIndex < animator.layerCount)
            animator.SetLayerWeight(upperLayerIndex, 0f);
    }

    private void Update()
    {
        RefreshBindingsIfNeeded();
        if (animator == null || !animator.isActiveAndEnabled || upperLayerIndex < 0 || upperLayerIndex >= animator.layerCount)
            return;

        if (TryStepReadingMotionProbe())
            return;

        UpdateMotionObservation();

        bool baseInTransition = animator.IsInTransition(0);
        int baseStateHash = animator.GetCurrentAnimatorStateInfo(0).fullPathHash;
        bool workingHasMotion = hasWorkingMotion == true && animator.HasState(upperLayerIndex, workingUpperHash);
        bool sittingHasMotion = hasSittingMotion == true && animator.HasState(upperLayerIndex, sittingUpperHash);
        bool readingHasMotion = hasReadingMotion == true && animator.HasState(upperLayerIndex, readingUpperHash);
        bool isReading = ambientBehavior != null &&
            string.Equals(ambientBehavior.CurrentActivity, AmbientActivities.Read, StringComparison.Ordinal);
        int gestureUpperHash = ResolveUpperStateHash(activeGestureUpperState);
        bool gestureHasMotion = gestureUpperHash != 0 &&
            animator.HasState(upperLayerIndex, gestureUpperHash) &&
            (hasWaveMotion ?? true);

        Decision decision = Decide(
            baseStateHash,
            baseInTransition,
            workingBaseHash,
            sittingBaseHash,
            workingHasMotion,
            sittingHasMotion,
            isReading,
            readingHasMotion,
            activeGestureUpperState,
            gestureHasMotion);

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
        if (ambientBehavior == null)
        {
            ambientBehavior = actionController != null
                ? actionController.GetComponent<AmbientBehavior>()
                : GetComponent<AmbientBehavior>();
            if (ambientBehavior == null) ambientBehavior = GetComponentInParent<AmbientBehavior>();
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
        readingUpperHash = Animator.StringToHash(LayerName + "." + ReadingUpperStateName);
        waveUpperHash = Animator.StringToHash(LayerName + "." + WaveUpperStateName);
        hasWorkingMotion = null;
        hasSittingMotion = null;
        hasReadingMotion = null;
        hasWaveMotion = null;
        activeGestureUpperState = null;
        readingProbeState = ReadingProbeState.Pending;
        probeReturnStateHash = 0;
        probeWaitFrames = 0;
        currentUpperStateHash = 0;
        currentWeight = 0f;

        if (animator != null && upperLayerIndex >= 0 && upperLayerIndex < animator.layerCount)
            animator.SetLayerWeight(upperLayerIndex, 0f);
    }

    // Probes Reading_Upper once per controller while the Upper Body layer weight is 0 so AmbientBehavior
    // can know whether a reading motion is assigned before ever selecting the `read` activity.
    private bool TryStepReadingMotionProbe()
    {
        if (readingProbeState == ReadingProbeState.Done)
            return false;

        if (!animator.HasState(upperLayerIndex, readingUpperHash))
        {
            hasReadingMotion = false;
            readingProbeState = ReadingProbeState.Done;
            return false;
        }

        if (readingProbeState == ReadingProbeState.Pending)
        {
            if (!string.IsNullOrEmpty(activeGestureUpperState))
                return false;
            if (hasReadingMotion.HasValue)
            {
                readingProbeState = ReadingProbeState.Done;
                return false;
            }

            if (currentWeight > 0f || animator.IsInTransition(upperLayerIndex))
                return false;

            probeReturnStateHash = currentUpperStateHash != 0 ? currentUpperStateHash : emptyUpperHash;
            probeWaitFrames = 0;
            currentWeight = 0f;
            animator.SetLayerWeight(upperLayerIndex, 0f);
            animator.Play(readingUpperHash, upperLayerIndex, 0f);
            currentUpperStateHash = readingUpperHash;
            readingProbeState = ReadingProbeState.InFlight;
            return true;
        }

        animator.SetLayerWeight(upperLayerIndex, 0f);
        AnimatorStateInfo currentInfo = animator.GetCurrentAnimatorStateInfo(upperLayerIndex);
        if (currentInfo.fullPathHash != readingUpperHash)
        {
            probeWaitFrames++;
            if (probeWaitFrames < MaxReadingProbeWaitFrames)
                return true;
            hasReadingMotion = false;
        }
        else
        {
            hasReadingMotion = HasCurrentClip(upperLayerIndex);
        }

        int restoreHash = probeReturnStateHash != 0 && animator.HasState(upperLayerIndex, probeReturnStateHash)
            ? probeReturnStateHash
            : emptyUpperHash;
        if (restoreHash != 0 && animator.HasState(upperLayerIndex, restoreHash))
        {
            animator.Play(restoreHash, upperLayerIndex, 0f);
            currentUpperStateHash = restoreHash;
        }
        else
        {
            currentUpperStateHash = 0;
        }

        probeReturnStateHash = 0;
        probeWaitFrames = 0;
        readingProbeState = ReadingProbeState.Done;
        return false;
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
            else if (nextHash == readingUpperHash)
                hasReadingMotion = HasNextClip(upperLayerIndex);
            else if (nextHash == waveUpperHash)
                hasWaveMotion = HasNextClip(upperLayerIndex);
            return;
        }

        int currentHash = animator.GetCurrentAnimatorStateInfo(upperLayerIndex).fullPathHash;
        if (currentHash == workingUpperHash)
            hasWorkingMotion = HasCurrentClip(upperLayerIndex);
        else if (currentHash == sittingUpperHash)
            hasSittingMotion = HasCurrentClip(upperLayerIndex);
        else if (currentHash == readingUpperHash)
            hasReadingMotion = HasCurrentClip(upperLayerIndex);
        else if (currentHash == waveUpperHash)
            hasWaveMotion = HasCurrentClip(upperLayerIndex);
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
        if (string.Equals(stateName, ReadingUpperStateName, StringComparison.Ordinal))
            return readingUpperHash;
        if (string.Equals(stateName, WaveUpperStateName, StringComparison.Ordinal))
            return waveUpperHash;
        return 0;
    }

    private static int ResolveFullPathHash(string configuredName, string fallbackFullPath)
    {
        string name = string.IsNullOrWhiteSpace(configuredName) ? fallbackFullPath : configuredName.Trim();
        string fullPath = name.IndexOf('.') >= 0 ? name : "Base Layer." + name;
        return Animator.StringToHash(fullPath);
    }
}
