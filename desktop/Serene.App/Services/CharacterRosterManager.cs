#nullable enable
using System.IO;
using System.Runtime.Versioning;
using Serene.Characters;
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal enum ModelOperationErrorKind
{
    None,
    FailureReason,
    UnityTimeout,
    UnityProtocolError,
    UnsupportedUnityVersion,
    NotFound,
    CannotRemoveBundled,
    InvalidDisplayName,
    InvalidPersonaId,
    FileCopyFailed,
    SaveFailed,
    InvalidIcon,
    ModelSwitchFailed
}

internal sealed record ModelOperationResult(
    bool Succeeded,
    string? ModelId = null,
    ModelOperationErrorKind ErrorKind = ModelOperationErrorKind.None,
    string? FailureReason = null,
    string? Detail = null,
    bool SavedStartupOnlyOffline = false);

internal sealed record ModelRosterRowView(
    string ModelId,
    string DisplayName,
    bool Bundled,
    bool Loaded,
    bool IsActive,
    bool IsStartupModel,
    bool IsRadioSelected,
    string EffectivePersonaId,
    bool ShowUnityStoppedNote,
    string? FailureReason,
    bool HasIcon = false);

internal sealed record ModelsPersonasViewState(
    bool UnityConnected,
    IReadOnlyList<ModelRosterRowView> Models,
    IReadOnlyList<PersonaOptionInfo> AvailablePersonas,
    string? StartupModelId,
    string? ActiveModelId);

// Pipe B surface needed by CharacterRosterManager so tests can substitute a fake transport or real RuntimeLinkServer.
internal interface IRosterSyncTransport
{
    bool IsConnected { get; }
    StatePayload? State { get; }
    event Action<bool>? ConnectionChanged;
    event Action<StatePayload>? StateSnapshotReceived;
    event Action<StatePayload>? StateChangedReceived;
    Task<RosterSyncResponse> SendRosterSetAsync(
        RosterSetPayload payload,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null);
    Task<CommandResultPayload> SendCommandAsync(
        string verb,
        CharacterCommandArgs? args,
        string? decisionId = null,
        string? correlationId = null,
        CancellationToken cancellationToken = default,
        string? commandId = null);
}

[SupportedOSPlatform("windows")]
internal sealed class RuntimeLinkRosterTransport : IRosterSyncTransport
{
    private readonly RuntimeLinkServer server;

    public RuntimeLinkRosterTransport(RuntimeLinkServer server)
    {
        this.server = server ?? throw new ArgumentNullException(nameof(server));
        server.ConnectionChanged += connected => ConnectionChanged?.Invoke(connected);
        server.StateSnapshotReceived += snapshot => StateSnapshotReceived?.Invoke(snapshot);
        server.StateChangedReceived += change => StateChangedReceived?.Invoke(change);
    }

    public bool IsConnected => server.IsConnected;
    public StatePayload? State => server.State;
    public event Action<bool>? ConnectionChanged;
    public event Action<StatePayload>? StateSnapshotReceived;
    public event Action<StatePayload>? StateChangedReceived;

    public Task<RosterSyncResponse> SendRosterSetAsync(
        RosterSetPayload payload,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null) =>
        server.SendRosterSetAsync(payload, cancellationToken, timeout);

    public Task<CommandResultPayload> SendCommandAsync(
        string verb,
        CharacterCommandArgs? args,
        string? decisionId = null,
        string? correlationId = null,
        CancellationToken cancellationToken = default,
        string? commandId = null) =>
        server.SendCommandAsync(verb, args, decisionId, correlationId, cancellationToken, commandId);
}

// System Core source of truth for user-added VRM models (U3 §1, message-contract §5.8).
// Copies VRM files into %LOCALAPPDATA%\Serene\characters\, updates settings.json, and synchronizes with Unity over Pipe B.
internal sealed class CharacterRosterManager : IDisposable
{
    public const string DefaultMoganaModelId = "mogana";
    public const string DefaultShinoModelId = "sendagaya-shino";

    private readonly string charactersDirectory;
    private readonly SettingsStore settingsStore;
    private readonly PersonaStore personaStore;
    private readonly IRosterSyncTransport transport;
    private readonly Action<PersonaResolver, string?>? onPersonaResolverUpdated;
    private readonly Action<string> log;
    private readonly SemaphoreSlim operationGate = new(1, 1);
    private readonly object statusGate = new();
    private readonly Dictionary<string, string> lastFailureReasonsByModelId = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource lifetime = new();
    private bool started;
    private bool syncedForCurrentConnection;
    private int disposed;

    public CharacterRosterManager(
        string settingsDirectory,
        SettingsStore settingsStore,
        PersonaStore personaStore,
        IRosterSyncTransport transport,
        Action<PersonaResolver, string?>? onPersonaResolverUpdated = null,
        Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(settingsDirectory))
            throw new ArgumentException("Settings directory is required.", nameof(settingsDirectory));
        charactersDirectory = Path.GetFullPath(Path.Combine(settingsDirectory, "characters"));
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        this.personaStore = personaStore ?? throw new ArgumentNullException(nameof(personaStore));
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.onPersonaResolverUpdated = onPersonaResolverUpdated;
        this.log = log ?? (_ => { });
    }

    public string CharactersDirectory => charactersDirectory;
    public event Action? RosterChanged;

    public void Start()
    {
        if (started) return;
        started = true;
        transport.ConnectionChanged += OnUnityConnectionChanged;
        transport.StateSnapshotReceived += OnUnityStateSnapshot;
        transport.StateChangedReceived += OnUnityStateChanged;
    }

    public (bool IsValid, string? FailureReason) ValidateCandidateVrmFile(
        string? sourcePath,
        long maxBytes = VrmFilePreValidator.MaxVrmBytes) =>
        VrmFilePreValidator.Validate(sourcePath, maxBytes);

    public ModelsPersonasViewState GetViewState(SettingsStrings? strings = null)
    {
        SettingsStrings s = strings ?? SettingsStrings.Default;
        CharacterRosterSettings saved = settingsStore.LoadCharacterSettings(log);
        PersonaResolver resolver = settingsStore.LoadPersonaResolver(log);
        bool unityConnected = transport.IsConnected;
        StatePayload? unityState = unityConnected ? transport.State : null;
        string? activeModelId = unityState?.Character?.ModelId;

        var bundledMap = new Dictionary<string, ModelState>(StringComparer.Ordinal);
        var bundledIds = new List<string>();
        var unityModelById = new Dictionary<string, ModelState>(StringComparer.Ordinal);

        if (unityState?.Models is { Count: > 0 } unityModels)
        {
            foreach (ModelState m in unityModels)
            {
                if (m is null || string.IsNullOrWhiteSpace(m.ModelId)) continue;
                string id = m.ModelId.Trim();
                unityModelById[id] = m;
                if (m.Bundled && !bundledMap.ContainsKey(id))
                {
                    bundledMap[id] = m;
                    bundledIds.Add(id);
                }
            }
        }

        if (bundledIds.Count == 0)
        {
            bundledIds.Add(DefaultMoganaModelId);
            bundledIds.Add(DefaultShinoModelId);
            bundledMap[DefaultMoganaModelId] = new ModelState
            {
                ModelId = DefaultMoganaModelId,
                DisplayName = s.ModelDisplayNameMogana,
                Bundled = true,
                Loaded = unityConnected
            };
            bundledMap[DefaultShinoModelId] = new ModelState
            {
                ModelId = DefaultShinoModelId,
                DisplayName = s.ModelDisplayNameSendagayaShino,
                Bundled = true,
                Loaded = unityConnected
            };
        }

        var addedById = new Dictionary<string, AddedCharacterEntry>(StringComparer.Ordinal);
        var addedIds = new List<string>();
        foreach (AddedCharacterEntry entry in saved.Added)
        {
            if (bundledMap.ContainsKey(entry.ModelId)) continue;
            if (addedById.TryAdd(entry.ModelId, entry))
                addedIds.Add(entry.ModelId);
        }

        List<string> orderedIds = CharacterStartupModelSelector.BuildOrderedIds(
            bundledIds,
            addedIds,
            saved.Order);

        Dictionary<string, string> failureCopy;
        lock (statusGate)
        {
            failureCopy = new Dictionary<string, string>(lastFailureReasonsByModelId, StringComparer.Ordinal);
        }

        var rows = new List<ModelRosterRowView>(orderedIds.Count);
        var referencedPersonas = new List<string> { resolver.FallbackPersonaId };

        foreach (string id in orderedIds)
        {
            bool isBundled = bundledMap.TryGetValue(id, out ModelState? bundledState);
            bool isAdded = addedById.TryGetValue(id, out AddedCharacterEntry? addedEntry);
            if (!isBundled && !isAdded) continue;

            string displayName;
            bool loaded;
            if (isBundled)
            {
                displayName = !string.IsNullOrWhiteSpace(bundledState!.DisplayName)
                    ? bundledState.DisplayName.Trim()
                    : s.ResolveModelDisplayName(id);
                loaded = bundledState.Loaded;
            }
            else
            {
                displayName = !string.IsNullOrWhiteSpace(addedEntry!.DisplayName)
                    ? addedEntry.DisplayName.Trim()
                    : id;
                loaded = unityConnected && unityModelById.TryGetValue(id, out ModelState? um) && um.Loaded;
            }

            string effectivePersona = resolver.ResolveForModel(id);
            referencedPersonas.Add(effectivePersona);

            failureCopy.TryGetValue(id, out string? failureReason);
            if (loaded) failureReason = null;

            bool isActive = unityConnected && string.Equals(activeModelId, id, StringComparison.Ordinal);
            bool isStartupModel = string.Equals(saved.StartupModelId, id, StringComparison.Ordinal);

            rows.Add(new ModelRosterRowView(
                ModelId: id,
                DisplayName: displayName,
                Bundled: isBundled,
                Loaded: loaded,
                IsActive: isActive,
                IsStartupModel: isStartupModel,
                IsRadioSelected: unityConnected ? isActive : isStartupModel,
                EffectivePersonaId: effectivePersona,
                ShowUnityStoppedNote: !isBundled && !unityConnected,
                FailureReason: unityConnected ? failureReason : null,
                HasIcon: !isBundled && HasModelIcon(id)));
        }

        IReadOnlyList<PersonaOptionInfo> personas = personaStore.ListAvailablePersonas(referencedPersonas);
        return new ModelsPersonasViewState(
            UnityConnected: unityConnected,
            Models: rows,
            AvailablePersonas: personas,
            StartupModelId: saved.StartupModelId,
            ActiveModelId: activeModelId);
    }

    public string? ResolveModelDisplayName(string? modelId, SettingsStrings? strings = null)
    {
        if (string.IsNullOrWhiteSpace(modelId))
            return null;

        string trimmed = modelId.Trim();
        if (transport.IsConnected && transport.State?.Models is { Count: > 0 } unityModels)
        {
            foreach (ModelState m in unityModels)
            {
                if (m is not null &&
                    string.Equals(m.ModelId, trimmed, StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace(m.DisplayName))
                {
                    return m.DisplayName.Trim();
                }
            }
        }

        CharacterRosterSettings saved = settingsStore.LoadCharacterSettings();
        foreach (AddedCharacterEntry entry in saved.Added)
        {
            if (string.Equals(entry.ModelId, trimmed, StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(entry.DisplayName))
            {
                return entry.DisplayName.Trim();
            }
        }

        return (strings ?? SettingsStrings.Default).ResolveModelDisplayName(trimmed);
    }

    public async Task<ModelOperationResult> AddModelAsync(
        string sourcePath,
        string displayName,
        CancellationToken cancellationToken = default,
        long maxBytes = VrmFilePreValidator.MaxVrmBytes,
        TimeSpan? syncTimeout = null)
    {
        string trimmedName = (displayName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmedName))
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.InvalidDisplayName);

        (bool preValid, string? preReason) = VrmFilePreValidator.Validate(sourcePath, maxBytes);
        if (!preValid)
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.FailureReason, FailureReason: preReason);

        await operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CharacterRosterSettings current = settingsStore.LoadCharacterSettings(log);
            HashSet<string> existingIds = CollectExistingIds(current);
            string modelId = CharacterModelIdGenerator.Generate(trimmedName, sourcePath, existingIds);
            string fileName = modelId + ".vrm";
            string targetPath = ResolveCharacterFilePath(fileName);

            try
            {
                Directory.CreateDirectory(charactersDirectory);
                CopyFileAtomically(sourcePath, targetPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"Failed to copy VRM '{modelId}': {ex.Message}");
                TryDeleteFile(targetPath);
                return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.FileCopyFailed, Detail: ex.Message);
            }

            CharacterRosterSettings candidate = CloneSettings(current);
            EnsureBundledIdsInOrder(candidate);
            candidate.Added.Add(new AddedCharacterEntry
            {
                ModelId = modelId,
                DisplayName = trimmedName,
                File = fileName
            });
            if (!candidate.Order.Contains(modelId, StringComparer.Ordinal))
                candidate.Order.Add(modelId);

            if (transport.IsConnected)
            {
                RosterSetPayload payload = BuildRosterSetPayload(candidate);
                RosterSyncResponse response = await transport
                    .SendRosterSetAsync(payload, cancellationToken, syncTimeout)
                    .ConfigureAwait(false);

                if (response.TimedOut)
                {
                    TryDeleteFile(targetPath);
                    return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.UnityTimeout);
                }

                if (response.ProtocolError is not null)
                {
                    TryDeleteFile(targetPath);
                    ModelOperationErrorKind kind = string.Equals(response.ProtocolError.Code, ErrorCodes.UnknownType, StringComparison.Ordinal)
                        ? ModelOperationErrorKind.UnsupportedUnityVersion
                        : ModelOperationErrorKind.UnityProtocolError;
                    return new ModelOperationResult(false, ErrorKind: kind, Detail: response.ProtocolError.Message);
                }

                if (!response.UnityUnavailable)
                {
                    RosterEntryResult? addedResult = response.Result?.Entries?.FirstOrDefault(
                        e => e is not null && string.Equals(e.ModelId, modelId, StringComparison.Ordinal));
                    if (addedResult is null || !string.Equals(addedResult.Status, RosterResultStatus.Ok, StringComparison.Ordinal))
                    {
                        TryDeleteFile(targetPath);
                        string reason = !string.IsNullOrWhiteSpace(addedResult?.Reason)
                            ? addedResult!.Reason
                            : RosterFailureReasons.InvalidVrm;
                        log($"Unity rejected VRM '{modelId}' with reason '{reason}'; removed copied file.");
                        return new ModelOperationResult(
                            false,
                            ErrorKind: ModelOperationErrorKind.FailureReason,
                            FailureReason: reason);
                    }

                    RecordSyncResults(response.Result);
                }
            }

            try
            {
                settingsStore.SaveCharacterSettings(candidate);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDeleteFile(targetPath);
                log($"Failed to save settings.json after adding VRM '{modelId}': {ex.Message}");
                return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.SaveFailed, Detail: ex.Message);
            }

            lock (statusGate)
            {
                lastFailureReasonsByModelId.Remove(modelId);
            }

            RosterChanged?.Invoke();
            return new ModelOperationResult(true, ModelId: modelId);
        }
        finally
        {
            operationGate.Release();
        }
    }

    public async Task<ModelOperationResult> RemoveModelAsync(
        string modelId,
        CancellationToken cancellationToken = default,
        TimeSpan? syncTimeout = null)
    {
        string trimmedId = (modelId ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmedId))
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.NotFound);

        await operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CharacterRosterSettings current = settingsStore.LoadCharacterSettings(log);
            AddedCharacterEntry? target = current.Added.FirstOrDefault(
                e => string.Equals(e.ModelId, trimmedId, StringComparison.Ordinal));
            if (target is null)
            {
                bool isBundled = IsKnownBundledModelId(trimmedId);
                return new ModelOperationResult(
                    false,
                    ErrorKind: isBundled ? ModelOperationErrorKind.CannotRemoveBundled : ModelOperationErrorKind.NotFound);
            }

            CharacterRosterSettings updated = CloneSettings(current);
            updated.Added.RemoveAll(e => string.Equals(e.ModelId, trimmedId, StringComparison.Ordinal));
            updated.Order.RemoveAll(id => string.Equals(id, trimmedId, StringComparison.Ordinal));
            if (string.Equals(updated.StartupModelId, trimmedId, StringComparison.Ordinal))
                updated.StartupModelId = null;

            if (transport.IsConnected)
            {
                RosterSetPayload payload = BuildRosterSetPayload(updated);
                RosterSyncResponse response = await transport
                    .SendRosterSetAsync(payload, cancellationToken, syncTimeout)
                    .ConfigureAwait(false);

                if (response.TimedOut)
                    return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.UnityTimeout);

                if (response.ProtocolError is not null)
                {
                    ModelOperationErrorKind kind = string.Equals(response.ProtocolError.Code, ErrorCodes.UnknownType, StringComparison.Ordinal)
                        ? ModelOperationErrorKind.UnsupportedUnityVersion
                        : ModelOperationErrorKind.UnityProtocolError;
                    return new ModelOperationResult(false, ErrorKind: kind, Detail: response.ProtocolError.Message);
                }

                if (!response.UnityUnavailable && response.Result is not null)
                    RecordSyncResults(response.Result);
            }

            try
            {
                settingsStore.SaveCharacterSettings(updated);
                RemoveModelPersonaEntry(trimmedId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"Failed to save settings.json after removing VRM '{trimmedId}': {ex.Message}");
                return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.SaveFailed, Detail: ex.Message);
            }

            if (SettingsStore.IsSafeCharacterFileName(target.File))
            {
                string copiedPath = ResolveCharacterFilePath(target.File);
                TryDeleteFile(copiedPath);
            }
            if (CharacterIconResolver.ModelIconPath(charactersDirectory, trimmedId) is string iconPath)
                TryDeleteFile(iconPath);

            lock (statusGate)
            {
                lastFailureReasonsByModelId.Remove(trimmedId);
            }

            RosterChanged?.Invoke();
            return new ModelOperationResult(true, ModelId: trimmedId);
        }
        finally
        {
            operationGate.Release();
        }
    }

    // Selects the active display model (U3 追加 #1, message-contract §5.8).
    // When Unity is connected: sends character.command verb "model.set"; only on completed saves startupModelId.
    // When Unity is disconnected: saves startupModelId only and reports SavedStartupOnlyOffline = true.
    public async Task<ModelOperationResult> SelectModelAsync(
        string modelId,
        CancellationToken cancellationToken = default,
        TimeSpan? syncTimeout = null)
    {
        string normalized = (modelId ?? string.Empty).Trim();
        if (!CharacterModelId.IsValid(normalized))
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.NotFound);

        await operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!transport.IsConnected)
            {
                CharacterRosterSettings offlineUpdated = settingsStore.LoadCharacterSettings(log);
                EnsureBundledIdsInOrder(offlineUpdated);
                offlineUpdated.StartupModelId = normalized;
                try
                {
                    settingsStore.SaveCharacterSettings(offlineUpdated);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log($"Failed to save startupModelId offline: {ex.Message}");
                    return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.SaveFailed, Detail: ex.Message);
                }

                log($"Unity is not connected; '{normalized}' is saved as the startup model.");
                RosterChanged?.Invoke();
                return new ModelOperationResult(true, ModelId: normalized, SavedStartupOnlyOffline: true);
            }

            log($"model.set '{normalized}' sent to Unity.");
            CommandResultPayload cmdResult;
            try
            {
                cmdResult = await transport.SendCommandAsync(
                    CommandVerbs.ModelSet,
                    new CharacterCommandArgs { ModelId = normalized },
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                log($"model.set '{normalized}' got no answer from Unity in time.");
                RosterChanged?.Invoke();
                return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.UnityTimeout);
            }

            if (!string.Equals(cmdResult.Status, ResultStatus.Completed, StringComparison.Ordinal))
            {
                log($"Unity did not switch model to '{normalized}': status={cmdResult.Status} reason={cmdResult.Reason ?? "-"}.");
                RosterChanged?.Invoke();
                return new ModelOperationResult(
                    false,
                    ModelId: normalized,
                    ErrorKind: ModelOperationErrorKind.ModelSwitchFailed,
                    FailureReason: cmdResult.Reason);
            }

            log($"Unity switched the model to '{normalized}'; it is the startup model now.");
            CharacterRosterSettings updated = settingsStore.LoadCharacterSettings(log);
            EnsureBundledIdsInOrder(updated);
            updated.StartupModelId = normalized;
            try
            {
                settingsStore.SaveCharacterSettings(updated);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"Failed to save startupModelId after model.set: {ex.Message}");
                return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.SaveFailed, Detail: ex.Message);
            }

            if (transport.IsConnected)
            {
                RosterSetPayload payload = BuildRosterSetPayload(updated);
                RosterSyncResponse response = await transport
                    .SendRosterSetAsync(payload, cancellationToken, syncTimeout)
                    .ConfigureAwait(false);
                if (!response.UnityUnavailable && response.Result is not null)
                    RecordSyncResults(response.Result);
            }

            RosterChanged?.Invoke();
            return new ModelOperationResult(true, ModelId: normalized);
        }
        finally
        {
            operationGate.Release();
        }
    }

    public async Task<ModelOperationResult> SetStartupModelAsync(
        string? modelId,
        CancellationToken cancellationToken = default,
        TimeSpan? syncTimeout = null)
    {
        string? normalized = string.IsNullOrWhiteSpace(modelId) ? null : modelId.Trim();
        if (normalized is not null && !CharacterModelId.IsValid(normalized))
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.NotFound);

        await operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CharacterRosterSettings updated = settingsStore.LoadCharacterSettings(log);
            EnsureBundledIdsInOrder(updated);
            updated.StartupModelId = normalized;

            try
            {
                settingsStore.SaveCharacterSettings(updated);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"Failed to save startupModelId: {ex.Message}");
                return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.SaveFailed, Detail: ex.Message);
            }

            if (transport.IsConnected)
            {
                RosterSetPayload payload = BuildRosterSetPayload(updated);
                RosterSyncResponse response = await transport
                    .SendRosterSetAsync(payload, cancellationToken, syncTimeout)
                    .ConfigureAwait(false);
                if (!response.UnityUnavailable && response.Result is not null)
                    RecordSyncResults(response.Result);
            }

            RosterChanged?.Invoke();
            return new ModelOperationResult(true, ModelId: normalized);
        }
        finally
        {
            operationGate.Release();
        }
    }

    // An added VRM's own app icon (an .ico made by CharacterIconImporter); bundled models use their persona's icon.
    public bool HasModelIcon(string? modelId) =>
        CharacterIconResolver.ModelIconPath(charactersDirectory, modelId) is string path && File.Exists(path);

    public ModelOperationResult SetModelIcon(string modelId, byte[] icoData)
    {
        string trimmedId = (modelId ?? string.Empty).Trim();
        if (!IsAddedModel(trimmedId))
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.NotFound);
        if (icoData is null || IcoFileWriter.ReadSizes(icoData).Count == 0)
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.InvalidIcon);

        string target = CharacterIconResolver.ModelIconPath(charactersDirectory, trimmedId)!;
        string tempPath = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(charactersDirectory);
            File.WriteAllBytes(tempPath, icoData);
            File.Move(tempPath, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"Failed to save the icon of '{trimmedId}': {ex.Message}");
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.FileCopyFailed, Detail: ex.Message);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }

        RosterChanged?.Invoke();
        return new ModelOperationResult(true, ModelId: trimmedId);
    }

    public ModelOperationResult ClearModelIcon(string modelId)
    {
        string trimmedId = (modelId ?? string.Empty).Trim();
        if (!IsAddedModel(trimmedId))
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.NotFound);
        string target = CharacterIconResolver.ModelIconPath(charactersDirectory, trimmedId)!;
        try
        {
            if (File.Exists(target)) File.Delete(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"Failed to remove the icon of '{trimmedId}': {ex.Message}");
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.SaveFailed, Detail: ex.Message);
        }

        RosterChanged?.Invoke();
        return new ModelOperationResult(true, ModelId: trimmedId);
    }

    private bool IsAddedModel(string modelId) =>
        CharacterModelId.IsValid(modelId) &&
        settingsStore.LoadCharacterSettings(log).Added.Any(e => string.Equals(e.ModelId, modelId, StringComparison.Ordinal));

    public ModelOperationResult SetModelPersona(string modelId, string personaId)
    {
        string trimmedModelId = (modelId ?? string.Empty).Trim();
        string trimmedPersonaId = (personaId ?? string.Empty).Trim();
        if (!CharacterModelId.IsValid(trimmedModelId))
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.NotFound);
        if (!PersonaStore.IsValidPersonaId(trimmedPersonaId))
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.InvalidPersonaId);

        try
        {
            IReadOnlyDictionary<string, string> existing = settingsStore.LoadModelPersonas(log);
            var updated = new Dictionary<string, string>(existing, StringComparer.Ordinal)
            {
                [trimmedModelId] = trimmedPersonaId
            };
            settingsStore.SaveModelPersonas(updated);
            PersonaResolver resolver = settingsStore.LoadPersonaResolver(log);
            onPersonaResolverUpdated?.Invoke(resolver, transport.State?.Character?.ModelId);
            RosterChanged?.Invoke();
            return new ModelOperationResult(true, ModelId: trimmedModelId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"Failed to save modelPersonas['{trimmedModelId}']: {ex.Message}");
            return new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.SaveFailed, Detail: ex.Message);
        }
    }

    public async Task SyncToUnityAsync(CancellationToken cancellationToken = default, TimeSpan? syncTimeout = null)
    {
        if (!transport.IsConnected) return;

        await operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!transport.IsConnected) return;
            CharacterRosterSettings saved = settingsStore.LoadCharacterSettings(log);
            EnsureBundledIdsInOrder(saved);
            RosterSetPayload payload = BuildRosterSetPayload(saved);

            RosterSyncResponse response = await transport
                .SendRosterSetAsync(payload, cancellationToken, syncTimeout)
                .ConfigureAwait(false);

            if (response.TimedOut)
            {
                log("Initial roster.set to Unity timed out.");
            }
            else if (response.ProtocolError is not null)
            {
                log($"Unity answered roster.set with error {response.ProtocolError.Code}: {response.ProtocolError.Message}");
            }
            else if (response.Result is not null)
            {
                RecordSyncResults(response.Result);
            }

            RosterChanged?.Invoke();
        }
        finally
        {
            operationGate.Release();
        }
    }

    private void OnUnityConnectionChanged(bool connected)
    {
        if (!connected)
        {
            lock (statusGate)
            {
                syncedForCurrentConnection = false;
                lastFailureReasonsByModelId.Clear();
            }
            RosterChanged?.Invoke();
            return;
        }

        bool shouldSync = false;
        if (transport.State is not null)
        {
            lock (statusGate)
            {
                if (!syncedForCurrentConnection)
                {
                    syncedForCurrentConnection = true;
                    shouldSync = true;
                }
            }
        }

        if (shouldSync)
            _ = RunInitialSyncAsync();

        RosterChanged?.Invoke();
    }

    private void OnUnityStateSnapshot(StatePayload snapshot)
    {
        bool shouldSync;
        lock (statusGate)
        {
            shouldSync = !syncedForCurrentConnection;
            if (shouldSync) syncedForCurrentConnection = true;
        }

        if (shouldSync)
            _ = RunInitialSyncAsync();

        RosterChanged?.Invoke();
    }

    private void OnUnityStateChanged(StatePayload change)
    {
        if (change?.Character is not null)
            RosterChanged?.Invoke();
    }

    private async Task RunInitialSyncAsync()
    {
        try
        {
            await SyncToUnityAsync(lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            log($"Unexpected error syncing roster to Unity: {ex.Message}");
        }
    }

    private void RemoveModelPersonaEntry(string modelId)
    {
        IReadOnlyDictionary<string, string> existing = settingsStore.LoadModelPersonas(log);
        if (!existing.ContainsKey(modelId)) return;

        var updated = new Dictionary<string, string>(existing, StringComparer.Ordinal);
        updated.Remove(modelId);
        settingsStore.SaveModelPersonas(updated);
        PersonaResolver resolver = settingsStore.LoadPersonaResolver(log);
        onPersonaResolverUpdated?.Invoke(resolver, transport.State?.Character?.ModelId);
    }

    private void RecordSyncResults(RosterSetResultPayload? result)
    {
        if (result?.Entries is null) return;
        lock (statusGate)
        {
            foreach (RosterEntryResult entry in result.Entries)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.ModelId)) continue;
                string id = entry.ModelId.Trim();
                if (string.Equals(entry.Status, RosterResultStatus.Ok, StringComparison.Ordinal))
                {
                    lastFailureReasonsByModelId.Remove(id);
                }
                else
                {
                    string reason = !string.IsNullOrWhiteSpace(entry.Reason)
                        ? entry.Reason.Trim()
                        : RosterFailureReasons.InvalidVrm;
                    lastFailureReasonsByModelId[id] = reason;
                    log($"Unity failed to load added model '{id}': {reason}.");
                }
            }
        }
    }

    private RosterSetPayload BuildRosterSetPayload(CharacterRosterSettings settings)
    {
        var entries = new List<RosterEntry>(settings.Added.Count);
        foreach (AddedCharacterEntry item in settings.Added)
        {
            if (!SettingsStore.IsSafeCharacterFileName(item.File)) continue;
            entries.Add(new RosterEntry
            {
                ModelId = item.ModelId,
                DisplayName = item.DisplayName,
                Path = ResolveCharacterFilePath(item.File)
            });
        }

        List<string> bundledIds = GetKnownBundledModelIds();
        List<string> addedIds = settings.Added.Select(a => a.ModelId).ToList();
        List<string> order = CharacterStartupModelSelector.BuildOrderedIds(bundledIds, addedIds, settings.Order);

        return new RosterSetPayload
        {
            Entries = entries,
            Order = order,
            StartupModelId = string.IsNullOrWhiteSpace(settings.StartupModelId) ? null : settings.StartupModelId.Trim()
        };
    }

    private HashSet<string> CollectExistingIds(CharacterRosterSettings current)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (string bundled in GetKnownBundledModelIds())
            ids.Add(bundled);
        foreach (AddedCharacterEntry added in current.Added)
            ids.Add(added.ModelId);
        return ids;
    }

    private List<string> GetKnownBundledModelIds()
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (transport.IsConnected && transport.State?.Models is { Count: > 0 } models)
        {
            foreach (ModelState m in models)
            {
                if (m is not null && m.Bundled && !string.IsNullOrWhiteSpace(m.ModelId) && seen.Add(m.ModelId.Trim()))
                    list.Add(m.ModelId.Trim());
            }
        }
        if (list.Count == 0)
        {
            list.Add(DefaultMoganaModelId);
            list.Add(DefaultShinoModelId);
        }
        return list;
    }

    private bool IsKnownBundledModelId(string modelId) =>
        GetKnownBundledModelIds().Contains(modelId, StringComparer.Ordinal);

    private void EnsureBundledIdsInOrder(CharacterRosterSettings settings)
    {
        List<string> bundled = GetKnownBundledModelIds();
        List<string> added = settings.Added.Select(a => a.ModelId).ToList();
        settings.Order = CharacterStartupModelSelector.BuildOrderedIds(bundled, added, settings.Order);
    }

    private string ResolveCharacterFilePath(string fileName)
    {
        if (!SettingsStore.IsSafeCharacterFileName(fileName))
            throw new ArgumentException("Invalid character filename.", nameof(fileName));

        string fullPath = Path.GetFullPath(Path.Combine(charactersDirectory, fileName));
        string prefix = charactersDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Character filename escapes characters directory.", nameof(fileName));
        return fullPath;
    }

    private static void CopyFileAtomically(string sourcePath, string destinationPath)
    {
        string tempPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(sourcePath, tempPath, overwrite: true);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static CharacterRosterSettings CloneSettings(CharacterRosterSettings source) => new()
    {
        Added = source.Added.Select(a => new AddedCharacterEntry
        {
            ModelId = a.ModelId,
            DisplayName = a.DisplayName,
            File = a.File
        }).ToList(),
        Order = new List<string>(source.Order),
        StartupModelId = source.StartupModelId
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        if (started)
        {
            transport.ConnectionChanged -= OnUnityConnectionChanged;
            transport.StateSnapshotReceived -= OnUnityStateSnapshot;
            transport.StateChangedReceived -= OnUnityStateChanged;
        }
        try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
        lifetime.Dispose();
        operationGate.Dispose();
    }
}
