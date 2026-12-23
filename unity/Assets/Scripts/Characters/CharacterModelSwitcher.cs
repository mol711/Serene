using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Serene.Characters;
using Serene.Shared.Contract;
using UniGLTF;
using UnityEngine;
using UniVRM10;

// Switches the active VRM character model at runtime from bundled CharacterRoster entries and runtime-loaded
// VRMs provided via Pipe B roster.set (S2, U3), without modifying scenes or prefabs.
// Preserves component settings, AnimatorController and the live Pipe B connection.
// Runtime-loaded VRM resources are released via RuntimeGltfInstance.Dispose() on removal or teardown.
internal sealed class CharacterModelSwitcher : IDisposable
{
    private const string PreferenceKey = "Serene.Character.ModelId";
    private const string StartupPreferenceKey = "Serene.Character.StartupModelId";
    private const long MaxVrmBytes = 200L * 1024 * 1024;
    private const int MaxRuntimeModels = 32;
    private const uint GlbMagic = 0x46546C67;
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(10);

    internal sealed class RosterApplyOutcome
    {
        public RosterApplyOutcome(RosterSetResultPayload result, bool rosterChanged)
        {
            Result = result;
            RosterChanged = rosterChanged;
        }

        public RosterSetResultPayload Result { get; }
        public bool RosterChanged { get; }
    }

    private sealed class RosterSlot
    {
        public string ModelId;
        public string DisplayName;
        public bool Bundled;
        public GameObject Prefab;
        public string SourcePath;
        public long FileLength;
        public long LastWriteUtcTicks;
        public GameObject RuntimeRoot;
        public RuntimeGltfInstance GltfInstance;

        public bool IsLoaded => Bundled ? Prefab != null : RuntimeRoot != null;
    }

    private readonly FurnitureEditController furnitureController;
    private readonly List<RosterSlot> bundledSlots;
    private readonly Dictionary<string, RosterSlot> bundledById;
    private readonly Dictionary<string, RosterSlot> runtimeById = new Dictionary<string, RosterSlot>(StringComparer.Ordinal);
    private readonly List<RosterSlot> orderedSlots = new List<RosterSlot>();
    private readonly CancellationTokenSource lifetimeCts = new CancellationTokenSource();
    private RuntimeAnimatorController cachedAnimatorController;
    private CharacterActionController currentActions;
    private int currentIndex = -1;
    private bool currentIsRuntime;
    private bool hasUserSwitched;
    private bool initialRosterApplied;
    private bool isApplyingRoster;
    private bool isSwitchingModel;
    private bool disposed;

    private CharacterModelSwitcher(
        FurnitureEditController furnitureController,
        List<CharacterRoster.Entry> bundledEntries,
        CharacterActionController initialActions)
    {
        this.furnitureController = furnitureController;
        bundledSlots = new List<RosterSlot>(bundledEntries.Count);
        bundledById = new Dictionary<string, RosterSlot>(StringComparer.Ordinal);

        for (int i = 0; i < bundledEntries.Count; i++)
        {
            CharacterRoster.Entry entry = bundledEntries[i];
            var slot = new RosterSlot
            {
                ModelId = entry.modelId,
                DisplayName = string.IsNullOrWhiteSpace(entry.displayName) ? entry.modelId : entry.displayName.Trim(),
                Bundled = true,
                Prefab = entry.prefab
            };
            bundledSlots.Add(slot);
            bundledById[slot.ModelId] = slot;
            orderedSlots.Add(slot);
        }

        currentActions = initialActions;
        if (initialActions != null)
        {
            Animator animator = initialActions.GetComponentInChildren<Animator>(true);
            if (animator != null) cachedAnimatorController = animator.runtimeAnimatorController;
        }
    }

    public CharacterActionController CurrentActions => currentActions;

    public static CharacterModelSwitcher Initialize(
        FurnitureEditController furnitureController,
        CharacterActionController initialActions,
        out CharacterActionController activeActions)
    {
        activeActions = initialActions;
        if (initialActions == null) return null;

        CharacterRoster roster = CharacterRoster.LoadDefault();
        List<CharacterRoster.Entry> validEntries = roster != null
            ? roster.CollectValidEntries()
            : new List<CharacterRoster.Entry>();
        var switcher = new CharacterModelSwitcher(furnitureController, validEntries, initialActions);
        if (switcher.orderedSlots.Count == 0) return switcher;

        string startupModelId = LoadSavedStartupModelId();
        string savedModelId = LoadSavedModelId();
        string targetModelId = CharacterStartupModelSelector.Resolve(
            switcher.CollectOrderedModelIds(),
            startupModelId,
            savedModelId);
        int targetIndex = FindIndexByModelId(switcher.orderedSlots, targetModelId);
        if (targetIndex < 0) targetIndex = 0;

        RosterSlot target = switcher.orderedSlots[targetIndex];
        RuntimePipeClient pipe = initialActions.GetComponent<RuntimePipeClient>();
        string sceneModelId = pipe != null
            ? pipe.CurrentModelId
            : initialActions.transform.root.name.ToLowerInvariant();

        if (string.Equals(sceneModelId, target.ModelId, StringComparison.Ordinal))
        {
            switcher.currentIndex = targetIndex;
            switcher.currentIsRuntime = !target.Bundled;
            pipe?.SetModelId(target.ModelId, notifyIfConnected: false);
            return switcher;
        }

        if (switcher.TrySwitchToIndex(targetIndex, saveSelection: false, allowNonIdle: true, notifyModelChanged: false))
        {
            activeActions = switcher.currentActions;
        }
        else
        {
            int sceneIndex = FindIndexByModelId(switcher.orderedSlots, sceneModelId);
            switcher.currentIndex = sceneIndex >= 0 ? sceneIndex : 0;
            switcher.currentIsRuntime = false;
        }

        return switcher;
    }

    public List<ModelState> BuildModelStates()
    {
        var list = new List<ModelState>(orderedSlots.Count);
        for (int i = 0; i < orderedSlots.Count; i++)
        {
            RosterSlot slot = orderedSlots[i];
            if (slot == null) continue;
            list.Add(new ModelState
            {
                ModelId = slot.ModelId,
                DisplayName = string.IsNullOrWhiteSpace(slot.DisplayName) ? slot.ModelId : slot.DisplayName,
                Bundled = slot.Bundled,
                Loaded = slot.IsLoaded
            });
        }
        return list;
    }

    public bool TrySwitchToNext(out CharacterActionController updatedActions)
    {
        updatedActions = currentActions;
        if (disposed || isApplyingRoster || isSwitchingModel) return false;
        if (orderedSlots.Count <= 1) return false;

        if (currentActions == null || !currentActions.IsStandingFree)
        {
            Debug.LogWarning("モデルを切り替えられません。立って待機している状態（Idle）のときに押してください。", currentActions);
            return false;
        }

        int start = currentIndex >= 0 ? currentIndex : 0;
        for (int offset = 1; offset < orderedSlots.Count; offset++)
        {
            int candidate = (start + offset) % orderedSlots.Count;
            if (!orderedSlots[candidate].IsLoaded) continue;
            currentActions.CancelAmbientGesture();
            if (TrySwitchToIndex(candidate, saveSelection: true, allowNonIdle: false, notifyModelChanged: true))
            {
                hasUserSwitched = true;
                updatedActions = currentActions;
                return true;
            }
        }
        return false;
    }

    // Switches to a specific modelId requested by System Core via character.command verb "model.set" (message-contract §5.8).
    // Uses the same CharacterModelSwitcher path as key M; decision rules live in CharacterModelSwitchPolicy.
    public ModelSetDecision TrySwitchToModelId(string requestedModelId, out CharacterActionController updatedActions)
    {
        updatedActions = currentActions;
        if (disposed) return ModelSetDecision.NotPossible;

        ModelSetDecision decision = CharacterModelSwitchPolicy.EvaluateModelSet(
            requestedModelId,
            GetCurrentModelId(),
            CollectOrderedModelIds(),
            isApplyingRoster || isSwitchingModel,
            currentActions != null && currentActions.IsStandingFree);

        if (decision != ModelSetDecision.Switch)
            return decision;

        int targetIndex = FindIndexByModelId(orderedSlots, requestedModelId.Trim());
        if (targetIndex < 0)
            return ModelSetDecision.NotPossible;

        currentActions.CancelAmbientGesture();
        if (!TrySwitchToIndex(targetIndex, saveSelection: true, allowNonIdle: false, notifyModelChanged: false))
            return ModelSetDecision.NotPossible;

        hasUserSwitched = true;
        updatedActions = currentActions;
        return ModelSetDecision.Switch;
    }

    // Applies roster.set on the Unity main thread: loads added VRMs with a 10-second CancellationToken,
    // disposes removed VRMs via RuntimeGltfInstance.Dispose(), updates ordering, and persists startupModelId.
    public async Task<RosterApplyOutcome> ApplyRosterSetAsync(RosterSetPayload payload)
    {
        var results = new List<RosterEntryResult>();
        if (disposed)
            return new RosterApplyOutcome(new RosterSetResultPayload { Entries = results }, rosterChanged: false);

        isApplyingRoster = true;
        try
        {
            string requestedStartup = payload != null ? (payload.StartupModelId ?? string.Empty).Trim() : string.Empty;
            SaveStartupModelId(requestedStartup);

            string previousSignature = BuildRosterSignature();
            string currentModelId = GetCurrentModelId();

            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var nextRuntimeById = new Dictionary<string, RosterSlot>(StringComparer.Ordinal);
            var replacedOldSlots = new List<RosterSlot>();

            if (payload != null && payload.Entries != null)
            {
                for (int i = 0; i < payload.Entries.Count; i++)
                {
                    if (disposed) break;
                    RosterEntry entry = payload.Entries[i];
                    if (entry == null) continue;

                    string modelId = (entry.ModelId ?? string.Empty).Trim();
                    string displayName = string.IsNullOrWhiteSpace(entry.DisplayName) ? modelId : entry.DisplayName.Trim();
                    string path = (entry.Path ?? string.Empty).Trim();

                    if (!CharacterModelId.IsValid(modelId))
                    {
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Failed,
                            Reason = RosterFailureReasons.InvalidVrm
                        });
                        continue;
                    }

                    if (bundledById.ContainsKey(modelId) || !seenIds.Add(modelId))
                    {
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Failed,
                            Reason = RosterFailureReasons.DuplicateId
                        });
                        continue;
                    }

                    if (nextRuntimeById.Count >= MaxRuntimeModels)
                    {
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Failed,
                            Reason = RosterFailureReasons.TooLarge
                        });
                        continue;
                    }

                    if (string.IsNullOrEmpty(path))
                    {
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Failed,
                            Reason = RosterFailureReasons.FileNotFound
                        });
                        continue;
                    }

                    if (!IsSafeRuntimeVrmPath(path))
                    {
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Failed,
                            Reason = RosterFailureReasons.InvalidVrm
                        });
                        continue;
                    }

                    if (!File.Exists(path))
                    {
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Failed,
                            Reason = RosterFailureReasons.FileNotFound
                        });
                        continue;
                    }

                    FileInfo fileInfo;
                    try
                    {
                        fileInfo = new FileInfo(path);
                    }
                    catch (Exception)
                    {
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Failed,
                            Reason = RosterFailureReasons.FileNotFound
                        });
                        continue;
                    }

                    if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Failed,
                            Reason = RosterFailureReasons.InvalidVrm
                        });
                        continue;
                    }

                    if (fileInfo.Length > MaxVrmBytes)
                    {
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Failed,
                            Reason = RosterFailureReasons.TooLarge
                        });
                        continue;
                    }

                    if (!HasValidGlbMagic(path))
                    {
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Failed,
                            Reason = RosterFailureReasons.InvalidVrm
                        });
                        continue;
                    }

                    long fileLength = fileInfo.Length;
                    long lastWriteTicks = fileInfo.LastWriteTimeUtc.Ticks;

                    if (runtimeById.TryGetValue(modelId, out RosterSlot existing) &&
                        existing.IsLoaded &&
                        string.Equals(existing.SourcePath, path, StringComparison.OrdinalIgnoreCase) &&
                        existing.FileLength == fileLength &&
                        existing.LastWriteUtcTicks == lastWriteTicks)
                    {
                        existing.DisplayName = displayName;
                        nextRuntimeById[modelId] = existing;
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Ok
                        });
                        continue;
                    }

                    (RosterSlot loadedSlot, string failureReason) = await LoadRuntimeVrmAsync(
                        modelId, displayName, path, fileLength, lastWriteTicks);
                    if (disposed)
                    {
                        DisposeRuntimeSlot(loadedSlot);
                        break;
                    }

                    if (loadedSlot == null)
                    {
                        results.Add(new RosterEntryResult
                        {
                            ModelId = modelId,
                            Status = RosterResultStatus.Failed,
                            Reason = failureReason ?? RosterFailureReasons.InvalidVrm
                        });
                        continue;
                    }

                    if (existing != null)
                        replacedOldSlots.Add(existing);

                    nextRuntimeById[modelId] = loadedSlot;
                    results.Add(new RosterEntryResult
                    {
                        ModelId = modelId,
                        Status = RosterResultStatus.Ok
                    });
                }
            }

            if (disposed)
            {
                foreach (RosterSlot slot in nextRuntimeById.Values)
                {
                    if (!runtimeById.ContainsValue(slot))
                        DisposeRuntimeSlot(slot);
                }
                return new RosterApplyOutcome(new RosterSetResultPayload { Entries = results }, rosterChanged: false);
            }

            var removedSlots = new List<RosterSlot>();
            foreach (KeyValuePair<string, RosterSlot> kv in runtimeById)
            {
                if (!nextRuntimeById.ContainsKey(kv.Key))
                    removedSlots.Add(kv.Value);
            }

            bool currentWasRemoved = false;
            for (int i = 0; i < removedSlots.Count; i++)
            {
                if (string.Equals(removedSlots[i].ModelId, currentModelId, StringComparison.Ordinal))
                {
                    currentWasRemoved = true;
                    break;
                }
            }
            bool currentWasReplaced = false;
            for (int i = 0; i < replacedOldSlots.Count; i++)
            {
                if (string.Equals(replacedOldSlots[i].ModelId, currentModelId, StringComparison.Ordinal))
                {
                    currentWasReplaced = true;
                    break;
                }
            }

            // If the currently displayed added model is removed (or replaced), switch to mogana first before disposing it (U3).
            bool switchedFallback = false;
            if ((currentWasRemoved || currentWasReplaced) && bundledSlots.Count > 0)
            {
                int fallbackIndex = FindIndexByModelId(orderedSlots, CharacterRoster.DefaultModelId);
                if (fallbackIndex < 0)
                    fallbackIndex = FindIndexByModelId(orderedSlots, bundledSlots[0].ModelId);
                if (fallbackIndex >= 0)
                {
                    switchedFallback = TrySwitchToIndex(fallbackIndex, saveSelection: false, allowNonIdle: true, notifyModelChanged: false);
                    if (switchedFallback)
                        currentModelId = GetCurrentModelId();
                }
            }

            if ((currentWasRemoved || currentWasReplaced) && !switchedFallback && !string.IsNullOrEmpty(currentModelId) &&
                runtimeById.TryGetValue(currentModelId, out RosterSlot preservedSlot))
            {
                // Fallback switch failed (for example while an action is active); keep the displayed slot alive.
                for (int i = removedSlots.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(removedSlots[i], preservedSlot))
                        removedSlots.RemoveAt(i);
                }
                for (int i = replacedOldSlots.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(replacedOldSlots[i], preservedSlot))
                        replacedOldSlots.RemoveAt(i);
                }
                if (nextRuntimeById.TryGetValue(currentModelId, out RosterSlot unusedReplacement) &&
                    !ReferenceEquals(unusedReplacement, preservedSlot))
                {
                    DisposeRuntimeSlot(unusedReplacement);
                }
                nextRuntimeById[currentModelId] = preservedSlot;
            }

            // Dispose removed and replaced runtime VRMs via RuntimeGltfInstance.Dispose().
            for (int i = 0; i < removedSlots.Count; i++)
                DisposeRuntimeSlot(removedSlots[i]);
            for (int i = 0; i < replacedOldSlots.Count; i++)
                DisposeRuntimeSlot(replacedOldSlots[i]);

            runtimeById.Clear();
            foreach (KeyValuePair<string, RosterSlot> kv in nextRuntimeById)
                runtimeById[kv.Key] = kv.Value;

            RebuildOrderedSlots(payload != null ? payload.Order : null);
            currentIndex = FindIndexByModelId(orderedSlots, currentModelId);
            if (currentIndex >= 0)
                currentIsRuntime = !orderedSlots[currentIndex].Bundled;

            bool switchedOnInitialSync = false;
            if (!initialRosterApplied)
            {
                initialRosterApplied = true;
                if (!hasUserSwitched)
                {
                    string desiredStartup = CharacterStartupModelSelector.Resolve(
                        CollectOrderedModelIds(),
                        requestedStartup,
                        LoadSavedModelId());
                    int desiredIndex = FindIndexByModelId(orderedSlots, desiredStartup);
                    if (desiredIndex >= 0 && desiredIndex != currentIndex)
                    {
                        switchedOnInitialSync = TrySwitchToIndex(
                            desiredIndex,
                            saveSelection: false,
                            allowNonIdle: true,
                            notifyModelChanged: false);
                    }
                }
            }

            string nextSignature = BuildRosterSignature();
            bool changed = currentWasRemoved || currentWasReplaced || switchedOnInitialSync ||
                !string.Equals(previousSignature, nextSignature, StringComparison.Ordinal);

            return new RosterApplyOutcome(new RosterSetResultPayload { Entries = results }, changed);
        }
        finally
        {
            isApplyingRoster = false;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { lifetimeCts.Cancel(); } catch (ObjectDisposedException) { }
        lifetimeCts.Dispose();

        foreach (RosterSlot slot in runtimeById.Values)
            DisposeRuntimeSlot(slot);
        runtimeById.Clear();
    }

    private async Task<(RosterSlot Slot, string FailureReason)> LoadRuntimeVrmAsync(
        string modelId,
        string displayName,
        string path,
        long fileLength,
        long lastWriteUtcTicks)
    {
        Vrm10Instance vrmInstance = null;
        RuntimeGltfInstance gltfInstance = null;

        byte[] bytes;
        try
        {
            if (!IsSafeRuntimeVrmPath(path))
                return (null, RosterFailureReasons.InvalidVrm);
            FileAttributes attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                return (null, RosterFailureReasons.InvalidVrm);

            bytes = GlbFileValidator.Read(path, (int)MaxVrmBytes);
            using (GltfData data = new GlbBinaryParser(bytes, path).Parse())
            {
                if (!HasOnlyDataUris(data))
                    return (null, RosterFailureReasons.InvalidVrm);
            }
        }
        catch (FileNotFoundException)
        {
            return (null, RosterFailureReasons.FileNotFound);
        }
        catch (DirectoryNotFoundException)
        {
            return (null, RosterFailureReasons.FileNotFound);
        }
        catch (InvalidDataException ex)
        {
            string reason = ex.Message.IndexOf("上限", StringComparison.Ordinal) >= 0
                ? RosterFailureReasons.TooLarge
                : RosterFailureReasons.InvalidVrm;
            return (null, reason);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"VRM '{modelId}' の検証に失敗しました: {ex.Message}");
            return (null, RosterFailureReasons.InvalidVrm);
        }

        using (var loadCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeCts.Token))
        {
            loadCts.CancelAfter(LoadTimeout);
            try
            {
                vrmInstance = await Vrm10.LoadBytesAsync(
                    bytes,
                    canLoadVrm0X: true,
                    controlRigGenerationOption: ControlRigGenerationOption.None,
                    showMeshes: true,
                    ct: loadCts.Token);
            }
            catch (OperationCanceledException)
            {
                Debug.LogWarning($"VRM '{modelId}' の読み込みが制限時間（10 秒）を超えたため中止しました。");
                return (null, RosterFailureReasons.InvalidVrm);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"VRM '{modelId}' の読み込みに失敗しました: {ex.Message}");
                return (null, RosterFailureReasons.InvalidVrm);
            }
        }

        if (vrmInstance == null)
            return (null, RosterFailureReasons.InvalidVrm);

        GameObject root = vrmInstance.gameObject;
        gltfInstance = root.GetComponent<RuntimeGltfInstance>();

        if (disposed)
        {
            DisposeRuntimeObject(root, gltfInstance);
            return (null, RosterFailureReasons.InvalidVrm);
        }

        // Vrm10Importer.OnLoadHierarchy starts with Vrm10Instance disabled; ensure it is enabled for switching.
        vrmInstance.enabled = true;

        if (!HasRequiredVrmComponents(root, out string missingReason) ||
            !vrmInstance.TryGetBoneTransform(HumanBodyBones.Hips, out _) ||
            !vrmInstance.TryGetBoneTransform(HumanBodyBones.Head, out _))
        {
            Debug.LogWarning($"VRM '{modelId}' は Humanoid として使えません: {missingReason ?? "Hips/Head ボーン不足"}");
            DisposeRuntimeObject(root, gltfInstance);
            return (null, RosterFailureReasons.NotHumanoid);
        }

        root.name = modelId;
        root.SetActive(false);

        var slot = new RosterSlot
        {
            ModelId = modelId,
            DisplayName = displayName,
            Bundled = false,
            SourcePath = path,
            FileLength = fileLength,
            LastWriteUtcTicks = lastWriteUtcTicks,
            RuntimeRoot = root,
            GltfInstance = gltfInstance
        };
        return (slot, null);
    }

    private bool TrySwitchToIndex(int targetIndex, bool saveSelection, bool allowNonIdle, bool notifyModelChanged)
    {
        if (isSwitchingModel || targetIndex < 0 || targetIndex >= orderedSlots.Count || currentActions == null) return false;
        if (!allowNonIdle && !currentActions.IsStandingIdle) return false;

        isSwitchingModel = true;
        try
        {
            return SwitchToIndexCore(targetIndex, saveSelection, notifyModelChanged);
        }
        finally
        {
            isSwitchingModel = false;
        }
    }

    private bool SwitchToIndexCore(int targetIndex, bool saveSelection, bool notifyModelChanged)
    {
        RosterSlot slot = orderedSlots[targetIndex];
        if (slot == null || !slot.IsLoaded || !CharacterModelId.IsValid(slot.ModelId))
        {
            Debug.LogWarning("名簿のモデル設定が正しくないため切り替えできません。");
            return false;
        }

        GameObject sourceToCheck = slot.Bundled ? slot.Prefab : slot.RuntimeRoot;
        if (!HasRequiredVrmComponents(sourceToCheck, out string missingReason))
        {
            Debug.LogWarning($"モデル '{slot.ModelId}' に切り替えできません: {missingReason}", sourceToCheck);
            return false;
        }

        GameObject oldModel = currentActions.gameObject;
        if (ReferenceEquals(oldModel, slot.RuntimeRoot))
        {
            currentIndex = targetIndex;
            currentIsRuntime = !slot.Bundled;
            return true;
        }

        Transform oldTransform = oldModel.transform;
        Vector3 spawnPosition = currentActions.PathStartPosition;
        Quaternion spawnRotation = oldTransform.rotation;
        Transform spawnParent = oldTransform.parent;
        Animator oldAnimator = oldModel.GetComponentInChildren<Animator>(true);
        CharacterExpressionController oldExpressions = oldModel.GetComponent<CharacterExpressionController>();
        RuntimePipeClient oldPipe = oldModel.GetComponent<RuntimePipeClient>();

        RuntimeAnimatorController controller = oldAnimator != null && oldAnimator.runtimeAnimatorController != null
            ? oldAnimator.runtimeAnimatorController
            : cachedAnimatorController;
        if (controller != null) cachedAnimatorController = controller;

        GameObject newModel;
        if (slot.Bundled)
        {
            newModel = UnityEngine.Object.Instantiate(
                slot.Prefab,
                spawnPosition,
                spawnRotation,
                spawnParent);
            newModel.name = slot.ModelId;
        }
        else
        {
            newModel = slot.RuntimeRoot;
            RuntimePipeClient dormantPipe = newModel.GetComponent<RuntimePipeClient>();
            if (dormantPipe != null) dormantPipe.enabled = false;
            newModel.transform.SetParent(spawnParent, false);
            newModel.transform.SetPositionAndRotation(spawnPosition, spawnRotation);
            newModel.name = slot.ModelId;
            newModel.SetActive(true);
            Vrm10Instance vrm = newModel.GetComponent<Vrm10Instance>();
            if (vrm != null) vrm.enabled = true;
        }

        if (!HasRequiredVrmComponents(newModel, out string instanceReason))
        {
            if (slot.Bundled) UnityEngine.Object.Destroy(newModel);
            else newModel.SetActive(false);
            Debug.LogWarning($"モデル '{slot.ModelId}' の切り替えに必要な部品が見つかりません: {instanceReason}");
            return false;
        }

        Animator newAnimator = newModel.GetComponentInChildren<Animator>(true);
        if (controller != null) newAnimator.runtimeAnimatorController = controller;
        newAnimator.applyRootMotion = false;
        if (oldAnimator != null)
        {
            newAnimator.cullingMode = oldAnimator.cullingMode;
            newAnimator.updateMode = oldAnimator.updateMode;
        }

        CharacterExpressionController newExpressions = newModel.GetComponent<CharacterExpressionController>();
        if (newExpressions == null) newExpressions = newModel.AddComponent<CharacterExpressionController>();
        if (oldExpressions != null) newExpressions.CopyConfigurationFrom(oldExpressions);
        newExpressions.TrySetExpression(Expressions.Neutral, null);

        CharacterActionController newActions = newModel.GetComponent<CharacterActionController>();
        if (newActions == null) newActions = newModel.AddComponent<CharacterActionController>();
        newActions.CopyConfigurationFrom(currentActions);

        RuntimePipeClient newPipe = oldPipe != null
            ? RuntimePipeClient.AttachWithHandoff(newModel, oldPipe, slot.ModelId, furnitureController)
            : null;

        bool wasOldRuntime = currentIsRuntime;
        oldModel.SetActive(false);
        if (!wasOldRuntime)
            UnityEngine.Object.Destroy(oldModel);

        currentActions = newActions;
        currentIndex = targetIndex;
        currentIsRuntime = !slot.Bundled;
        furnitureController?.SetActiveCharacterActions(newActions);

        if (saveSelection) SaveSelectedModelId(slot.ModelId);
        if (notifyModelChanged) newPipe?.NotifyModelChanged();

        string label = string.IsNullOrWhiteSpace(slot.DisplayName) ? slot.ModelId : slot.DisplayName;
        Debug.Log($"キャラクターモデルを切り替えました: {label} ({slot.ModelId})", newModel);
        return true;
    }

    private void RebuildOrderedSlots(IReadOnlyList<string> requestedOrder)
    {
        var bundledIdList = new List<string>(bundledSlots.Count);
        for (int i = 0; i < bundledSlots.Count; i++)
            bundledIdList.Add(bundledSlots[i].ModelId);

        var addedIdList = new List<string>(runtimeById.Count);
        foreach (string id in runtimeById.Keys)
            addedIdList.Add(id);

        List<string> orderedIds = CharacterStartupModelSelector.BuildOrderedIds(
            bundledIdList,
            addedIdList,
            requestedOrder);

        orderedSlots.Clear();
        for (int i = 0; i < orderedIds.Count; i++)
        {
            string id = orderedIds[i];
            if (bundledById.TryGetValue(id, out RosterSlot bundled))
                orderedSlots.Add(bundled);
            else if (runtimeById.TryGetValue(id, out RosterSlot added))
                orderedSlots.Add(added);
        }
    }

    private List<string> CollectOrderedModelIds()
    {
        var ids = new List<string>(orderedSlots.Count);
        for (int i = 0; i < orderedSlots.Count; i++)
        {
            if (orderedSlots[i] != null && orderedSlots[i].IsLoaded)
                ids.Add(orderedSlots[i].ModelId);
        }
        return ids;
    }

    private string GetCurrentModelId()
    {
        if (currentIndex >= 0 && currentIndex < orderedSlots.Count)
            return orderedSlots[currentIndex].ModelId;
        RuntimePipeClient pipe = currentActions != null ? currentActions.GetComponent<RuntimePipeClient>() : null;
        return pipe != null ? pipe.CurrentModelId : string.Empty;
    }

    private string BuildRosterSignature()
    {
        var parts = new List<string>(orderedSlots.Count);
        for (int i = 0; i < orderedSlots.Count; i++)
        {
            RosterSlot s = orderedSlots[i];
            parts.Add($"{s.ModelId}|{s.DisplayName}|{s.Bundled}|{s.IsLoaded}");
        }
        return string.Join("\n", parts);
    }

    private static void DisposeRuntimeSlot(RosterSlot slot)
    {
        if (slot == null || slot.Bundled) return;
        DisposeRuntimeObject(slot.RuntimeRoot, slot.GltfInstance);
        slot.RuntimeRoot = null;
        slot.GltfInstance = null;
    }

    private static void DisposeRuntimeObject(GameObject root, RuntimeGltfInstance gltfInstance)
    {
        if (gltfInstance != null)
        {
            gltfInstance.Dispose();
        }
        else if (root != null)
        {
            RuntimeGltfInstance found = root.GetComponent<RuntimeGltfInstance>();
            if (found != null) found.Dispose();
            else UnityEngine.Object.Destroy(root);
        }
    }

    private static bool HasValidGlbMagic(string path)
    {
        try
        {
            using (FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length < 4) return false;
                byte[] header = new byte[4];
                int read = stream.Read(header, 0, 4);
                if (read < 4) return false;
                uint magic = (uint)(header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24));
                return magic == GlbMagic;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool HasRequiredVrmComponents(GameObject model, out string reason)
    {
        if (model == null)
        {
            reason = "モデルが未設定です。";
            return false;
        }
        if (model.GetComponent<Vrm10Instance>() == null)
        {
            reason = "Vrm10Instance がありません。";
            return false;
        }
        Animator animator = model.GetComponentInChildren<Animator>(true);
        if (animator == null)
        {
            reason = "Animator がありません。";
            return false;
        }
        bool isHumanoid = animator.isHuman || (animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman);
        if (!isHumanoid)
        {
            reason = "Animator が Humanoid ではありません。";
            return false;
        }
        reason = null;
        return true;
    }

    private static int FindIndexByModelId(List<RosterSlot> list, string modelId)
    {
        if (string.IsNullOrEmpty(modelId)) return -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].ModelId, modelId, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    private static bool IsSafeRuntimeVrmPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.StartsWith("//", StringComparison.Ordinal) ||
            path.StartsWith(@"\??\", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!Path.IsPathRooted(path)) return false;
        if (path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/'))
            return false;
        if (!path.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static bool HasOnlyDataUris(GltfData data)
    {
        if (data?.GLTF == null) return false;
        if (data.GLTF.buffers != null)
        {
            for (int i = 0; i < data.GLTF.buffers.Count; i++)
            {
                string uri = data.GLTF.buffers[i]?.uri;
                if (!string.IsNullOrEmpty(uri) && !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }
        if (data.GLTF.images != null)
        {
            for (int i = 0; i < data.GLTF.images.Count; i++)
            {
                string uri = data.GLTF.images[i]?.uri;
                if (!string.IsNullOrEmpty(uri) && !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }
        return true;
    }

    private static string LoadSavedModelId()
    {
        try
        {
            return PlayerPrefs.GetString(PreferenceKey, string.Empty);
        }
        catch (PlayerPrefsException ex)
        {
            Debug.LogWarning($"選んだキャラクターモデルの読み込みに失敗しました: {ex.Message}");
            return string.Empty;
        }
    }

    private static void SaveSelectedModelId(string modelId)
    {
        try
        {
            PlayerPrefs.SetString(PreferenceKey, modelId ?? string.Empty);
            PlayerPrefs.Save();
        }
        catch (PlayerPrefsException ex)
        {
            Debug.LogWarning($"選んだキャラクターモデルの保存に失敗しました: {ex.Message}");
        }
    }

    private static string LoadSavedStartupModelId()
    {
        try
        {
            return PlayerPrefs.GetString(StartupPreferenceKey, string.Empty);
        }
        catch (PlayerPrefsException ex)
        {
            Debug.LogWarning($"起動時モデルの読み込みに失敗しました: {ex.Message}");
            return string.Empty;
        }
    }

    private static void SaveStartupModelId(string modelId)
    {
        try
        {
            PlayerPrefs.SetString(StartupPreferenceKey, modelId ?? string.Empty);
            PlayerPrefs.Save();
        }
        catch (PlayerPrefsException ex)
        {
            Debug.LogWarning($"起動時モデルの保存に失敗しました: {ex.Message}");
        }
    }
}
