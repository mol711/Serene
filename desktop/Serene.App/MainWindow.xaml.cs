#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Serene.Agent.Core;
using Serene.Shared;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// View orchestration only: process, pipe, storage and wallpaper IO live in services.
public partial class MainWindow : Window, ISettingsHost
{
    private readonly DesktopOptions options = DesktopOptions.FromEnvironment();
    private readonly RendererProcessService renderer = new();
    private readonly RuntimeLinkServer runtimeLink;
    private readonly DesktopWallpaperService wallpaper;
    private readonly SettingsStore settings;
    private readonly SecretsStore secretsStore;
    private readonly SessionLog sessionLog;
    private readonly PersonaStore personaStore;
    private readonly McpServerManager mcpServerManager;
    private readonly AgentTaskRunner agentTaskRunner;
    private readonly AgentTaskManager agentTaskManager;
    private readonly IdleSearchScheduler idleSearchScheduler;
    private readonly CharacterRosterManager characterRosterManager;
    private AiConnectionSettings? aiSettings;
    private TaskSettings taskSettings = TaskSettings.Default;
    private string activePersonaId;
    private readonly AgentCoordinator agentCoordinator;
    private readonly AgentRuntime agentRuntime;
    private readonly CancellationTokenSource lifetime = new();
    private SettingsStrings settingsStrings = SettingsStrings.Default;
    private SettingsWindow? settingsWindow;
    private ImageSource? wallpaperPreviewSource;
    private string rendererStatusText = string.Empty;
    private string agentActionStatusText = string.Empty;
    private bool isAgentRestarting;
    private bool lastGenerationFailed;
    private bool wasUnityConnected;
    private RecentStatusError? lastStatusError;
    private string? resumeRendererPath;
    private readonly RestartPolicy rendererRestartPolicy = new();
    private CancellationTokenSource? pendingRendererRestart;
    private bool sessionLocked;
    private bool fatalShutdownRequested;

    public MainWindow()
    {
        settings = new SettingsStore(options.SettingsDirectory);
        secretsStore = new SecretsStore(options.SettingsDirectory);
        sessionLog = new SessionLog(options.SettingsDirectory);
        settingsStrings = SettingsStrings.LoadDefault(log: message => sessionLog.Append("SettingsStrings " + message));
        settings.MigrateToCurrentVersion(message => sessionLog.Append("Settings " + message));
        aiSettings = settings.LoadAiSettings(message => sessionLog.Append("Settings " + message));
        taskSettings = settings.LoadTaskSettings(message => sessionLog.Append("Settings " + message));
        string initialProviderId = aiSettings is null ? AiProviderIds.Gemini : AiProviderIds.Normalize(aiSettings.Provider);
        ResolvedApiKey initialKeyState = secretsStore.ResolveApiKey(initialProviderId, message => sessionLog.Append("Secrets " + message));
        if (initialKeyState.DecryptionFailed)
        {
            RecordStatusError(settingsStrings.ErrorSecretsDecryptionFailed);
        }
        rendererStatusText = settingsStrings.DevRendererStopped;

        runtimeLink = new RuntimeLinkServer(options.PipeName, message => sessionLog.Append("PipeB " + message));
        wallpaper = new DesktopWallpaperService(options.SettingsDirectory, sessionLog);
        personaStore = new PersonaStore(options.SettingsDirectory);
        mcpServerManager = new McpServerManager(
            settings,
            secretsStore,
            log: message => sessionLog.Append("MCP " + message),
            settingsStrings: settingsStrings);
        PersonaResolver personaResolver = settings.LoadPersonaResolver(message => sessionLog.Append("Settings " + message));
        activePersonaId = personaResolver.FallbackPersonaId;
        IModelProvider initialModelProvider = ModelProviderFactory.CreateFromSettings(
            aiSettings,
            secretsStore,
            log: message => sessionLog.Append("AI " + message));
        agentTaskRunner = new AgentTaskRunner(
            taskSettingsProvider: () => taskSettings,
            settingsDirectory: options.SettingsDirectory,
            stringsProvider: () => chatStrings,
            log: message => sessionLog.Append("Task " + message));
        agentTaskManager = new AgentTaskManager(
            agentTaskRunner,
            taskSettingsProvider: () => taskSettings,
            stringsProvider: () => chatStrings,
            log: message => sessionLog.Append("Task " + message));
        agentCoordinator = new AgentCoordinator(
            new RuntimeLinkCommandBridge(runtimeLink),
            new PermissionManager(
                isFurnitureEditing: () => runtimeLink.State?.Room?.EditingFurniture == true,
                isTaskEnabled: () => taskSettings.Enabled,
                isTaskRunning: () => agentTaskManager.IsTaskBusy),
            personaStore,
            defaultPersonaId: activePersonaId,
            log: message => sessionLog.Append("PipeA " + message),
            modelProvider: initialModelProvider,
            personaResolver: personaResolver,
            ownsModelProvider: true,
            mcpToolHost: mcpServerManager,
            personaDisplayNameResolver: personaId => personaStore.ResolveAssistantDisplayName(personaId, chatStrings),
            agentTaskHost: agentTaskManager);
        agentRuntime = new AgentRuntime(
            agentCoordinator,
            options.AgentInProcess,
            options.AgentExecutable,
            log: message => sessionLog.Append("AgentRuntime " + message),
            agentTimeoutMsProvider: () => AgentRuntime.ResolveChildTimeoutMs(aiSettings),
            tasksEnabledProvider: () => taskSettings.Enabled);
        idleSearchScheduler = new IdleSearchScheduler(
            taskSettingsProvider: () => taskSettings,
            canStartProvider: () =>
                agentCoordinator.IsReady &&
                !agentCoordinator.HasPendingDialogue &&
                !agentCoordinator.HasPendingPersonaSwitch &&
                !agentTaskManager.IsTaskBusy &&
                !isWaitingForReply,
            topicsProvider: () => PersonaDocument.GetValidSearchTopics(personaStore.LoadPersonaDocument(agentCoordinator.CurrentPersonaId)),
            executeSearchAsync: (topic, ct) => agentCoordinator.TryExecuteAutoSearchAsync(topic, ct),
            minIntervalBetweenSearches: IdleSearchScheduler.DefaultIdleThreshold,
            log: message => sessionLog.Append("IdleSearch " + message));
        characterRosterManager = new CharacterRosterManager(
            options.SettingsDirectory,
            settings,
            personaStore,
            new RuntimeLinkRosterTransport(runtimeLink),
            onPersonaResolverUpdated: (nextResolver, currentModelId) => agentCoordinator.UpdatePersonaResolver(nextResolver, currentModelId),
            log: message => sessionLog.Append("Roster " + message));
        InitializeResident();
        InitializeComponent();
        InitializeChrome();
        Title = options.DisplayName;
        Loaded += OnLoaded;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        wallpaperPreviewSource = LoadDefaultWallpaperPreview();
        string? imagePath = settings.LoadImagePath();
        if (!string.IsNullOrWhiteSpace(imagePath))
        {
            try { wallpaperPreviewSource = LoadImage(imagePath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException)
            {
                // Keep the bundled default image if the previously selected file is unavailable.
            }
        }
    }

    SettingsStrings ISettingsHost.SettingsStrings => settingsStrings;
    bool ISettingsHost.IsAgentRestarting => isAgentRestarting;

    public event Action? StatusChanged;
    public event Action? DeveloperStateChanged;
    public event Action? McpStateChanged;
    public event Action? ModelsPersonasChanged;

    private void NotifyStatusChanged() => StatusChanged?.Invoke();
    private void NotifyDeveloperStateChanged() => DeveloperStateChanged?.Invoke();
    private void NotifyMcpStateChanged() => McpStateChanged?.Invoke();
    private void NotifyModelsPersonasChanged() => ModelsPersonasChanged?.Invoke();

    SettingsStatusInput ISettingsHost.GetStatusInput()
    {
        ActiveAiDisplayInfo aiDisplay = ModelProviderFactory.ResolveDisplayInfo(aiSettings, settingsStrings);
        McpStatusSummary mcpSummary = mcpServerManager.GetStatusSummary();
        string? currentModelId = runtimeLink.State?.Character?.ModelId;
        string? currentModelDisplayName = runtimeLink.IsConnected
            ? characterRosterManager.ResolveModelDisplayName(currentModelId, settingsStrings)
            : null;
        return new(
            AgentStatus: currentAgentStatus,
            UnityConnected: runtimeLink.IsConnected,
            UnityContractVersion: runtimeLink.PeerContractVersion,
            AiProviderName: aiDisplay.ProviderDisplayName,
            AiModelName: aiDisplay.ModelName,
            LastGenerationFailed: lastGenerationFailed,
            McpTotalCount: mcpSummary.TotalCount,
            McpRunningCount: mcpSummary.RunningCount,
            PersonaDisplayName: assistantDisplayName,
            ModelId: currentModelId,
            LastError: lastStatusError,
            ModelDisplayName: currentModelDisplayName);
    }

    AiConnectionViewState ISettingsHost.GetAiConnectionState()
    {
        string providerId = aiSettings is null ? AiProviderIds.Gemini : AiProviderIds.Normalize(aiSettings.Provider);
        ResolvedApiKey keyState = secretsStore.ResolveApiKey(providerId, message => sessionLog.Append("Secrets " + message));
        if (keyState.DecryptionFailed)
        {
            RecordStatusError(settingsStrings.ErrorSecretsDecryptionFailed);
        }

        int timeoutSeconds = aiSettings is not null
            ? AiConnectionSettings.ClampTimeoutSeconds(aiSettings.TimeoutSeconds)
            : AiConnectionSettings.ClampTimeoutSeconds(
                (int)Math.Round(Serene.Agent.Core.LlmDialogueResponder.ResolveTimeoutMsFromEnvironment() / 1000.0));

        return new AiConnectionViewState(
            ProviderId: providerId,
            Endpoint: aiSettings?.Endpoint,
            Model: aiSettings?.Model,
            TimeoutSeconds: timeoutSeconds,
            ApiKeySource: keyState.Source,
            SecretsDecryptionFailed: keyState.DecryptionFailed);
    }

    AiConnectionSaveResult ISettingsHost.SaveAiConnection(AiConnectionSaveRequest request)
    {
        string providerId = AiProviderIds.Normalize(request.ProviderId);
        bool isCli = AiProviderIds.IsCli(providerId);
        // CLI providers (claude / codex) have no endpoint; anything typed for another provider is dropped.
        string? endpoint = isCli ? null : AiConnectionSettings.NormalizeOptionalText(request.Endpoint);
        if (!isCli)
        {
            string effectiveEndpoint = endpoint ?? ModelProviderFactory.GetDefaultEndpoint(providerId);
            AiEndpointValidationResult endpointValidation = AiEndpointValidator.Validate(effectiveEndpoint);
            if (!endpointValidation.IsValid)
            {
                return new AiConnectionSaveResult(false, AiConnectionTester.FormatEndpointError(endpointValidation.ErrorKind, settingsStrings));
            }
        }

        var nextSettings = new AiConnectionSettings
        {
            Provider = providerId,
            Endpoint = endpoint,
            Model = AiConnectionSettings.NormalizeOptionalText(request.Model),
            TimeoutSeconds = AiConnectionSettings.ClampTimeoutSeconds(request.TimeoutSeconds)
        };

        try
        {
            if (request.NewApiKey is not null)
            {
                secretsStore.SaveAiApiKey(request.NewApiKey, message => sessionLog.Append("Secrets " + message));
            }
            else if (request.ClearStoredApiKey)
            {
                secretsStore.SaveAiApiKey(null, message => sessionLog.Append("Secrets " + message));
            }

            settings.SaveAiSettings(nextSettings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or PlatformNotSupportedException)
        {
            sessionLog.Append($"Failed to save AI connection settings ({ex.GetType().Name}).");
            RecordStatusError(settingsStrings.AiSaveFailedMessage);
            return new AiConnectionSaveResult(false, settingsStrings.AiSaveFailedMessage);
        }

        int previousTimeoutMs = ModelProviderFactory.ResolveEffectiveTimeoutMs(aiSettings);
        int nextTimeoutMs = ModelProviderFactory.ResolveEffectiveTimeoutMs(nextSettings);
        bool timeoutChanged = nextTimeoutMs != previousTimeoutMs;

        aiSettings = nextSettings;
        IModelProvider nextProvider = ModelProviderFactory.CreateFromSettings(
            aiSettings,
            secretsStore,
            log: message => sessionLog.Append("AI " + message));
        agentCoordinator.ReplaceModelProvider(nextProvider, ownsProvider: true);

        lastGenerationFailed = false;
        NotifyStatusChanged();

        bool timeoutRestartRequired = false;
        if (timeoutChanged && !options.AgentInProcess)
        {
            if (isWaitingForReply || agentCoordinator.HasPendingDialogue || isAgentRestarting)
            {
                timeoutRestartRequired = true;
            }
            else
            {
                _ = ((ISettingsHost)this).RestartAgentAsync();
            }
        }

        return new AiConnectionSaveResult(true, settingsStrings.AiSavedMessage, TimeoutRestartRequired: timeoutRestartRequired);
    }

    Task<AiConnectionTestResult> ISettingsHost.TestAiConnectionAsync(AiConnectionSaveRequest draft, CancellationToken cancellationToken)
    {
        string providerId = AiProviderIds.Normalize(draft.ProviderId);
        var draftSettings = new AiConnectionSettings
        {
            Provider = providerId,
            Endpoint = AiConnectionSettings.NormalizeOptionalText(draft.Endpoint),
            Model = AiConnectionSettings.NormalizeOptionalText(draft.Model),
            TimeoutSeconds = AiConnectionSettings.ClampTimeoutSeconds(draft.TimeoutSeconds)
        };

        string? effectiveApiKey;
        if (!string.IsNullOrWhiteSpace(draft.NewApiKey))
        {
            effectiveApiKey = draft.NewApiKey.Trim();
        }
        else if (draft.ClearStoredApiKey)
        {
            effectiveApiKey = string.Equals(providerId, AiProviderIds.Gemini, StringComparison.Ordinal)
                ? Environment.GetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable)
                : null;
        }
        else
        {
            effectiveApiKey = secretsStore.ResolveApiKey(providerId, message => sessionLog.Append("Secrets " + message)).Value;
        }

        return AiConnectionTester.TestAsync(
            draftSettings,
            effectiveApiKey,
            settingsStrings,
            log: message => sessionLog.Append("AiTest " + message),
            cancellationToken: cancellationToken);
    }

    TaskSettingsViewState ISettingsHost.GetTaskSettingsState() => new(
        Enabled: taskSettings.Enabled,
        Cli: TaskCliIds.Normalize(taskSettings.Cli),
        WorkspacePath: taskSettings.ResolveWorkspacePath(options.SettingsDirectory, message => sessionLog.Append("Task " + message)),
        IdleSearchEnabled: taskSettings.IdleSearchEnabled,
        WorkspaceIsCustom: TaskSettings.CheckCustomWorkspace(taskSettings.Workspace, options.SettingsDirectory, out _) == WorkspaceCheck.Ok);

    TaskSettingsSaveResult ISettingsHost.SetTaskWorkspace(string? folderPath)
    {
        string? stored = null;
        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            WorkspaceCheck check = TaskSettings.CheckCustomWorkspace(folderPath, options.SettingsDirectory, out string? full);
            if (check == WorkspaceCheck.Ok) stored = full;
            else if (check != WorkspaceCheck.IsDefault)
            {
                sessionLog.Append($"Task workspace refused ({check}).");
                return new TaskSettingsSaveResult(false, settingsStrings.TasksWorkspaceRejectedMessage(check));
            }
        }

        TaskSettings next = taskSettings with { Workspace = stored };
        try
        {
            settings.SaveTaskSettings(next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sessionLog.Append($"Failed to save task workspace ({ex.GetType().Name}).");
            RecordStatusError(settingsStrings.TasksSaveFailedMessage);
            return new TaskSettingsSaveResult(false, settingsStrings.TasksSaveFailedMessage);
        }
        taskSettings = next;
        sessionLog.Append(stored is null ? "Task workspace: dedicated folder." : "Task workspace: a folder the user chose.");
        return new TaskSettingsSaveResult(true, stored is null ? settingsStrings.TasksWorkspaceResetMessage : settingsStrings.TasksWorkspaceChosenMessage);
    }

    TaskSettingsSaveResult ISettingsHost.SaveTaskSettings(TaskSettingsSaveRequest request)
    {
        bool previousEnabled = taskSettings.Enabled;
        var next = new TaskSettings
        {
            Enabled = request.Enabled,
            IdleSearchEnabled = request.IdleSearchEnabled,
            Cli = TaskCliIds.Normalize(request.Cli),
            Workspace = taskSettings.Workspace
        };

        try
        {
            settings.SaveTaskSettings(next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sessionLog.Append($"Failed to save task settings ({ex.GetType().Name}).");
            RecordStatusError(settingsStrings.TasksSaveFailedMessage);
            return new TaskSettingsSaveResult(false, settingsStrings.TasksSaveFailedMessage);
        }

        taskSettings = next;

        bool restartRequired = false;
        if (previousEnabled != next.Enabled && !options.AgentInProcess)
        {
            if (isWaitingForReply || agentCoordinator.HasPendingDialogue || isAgentRestarting)
            {
                restartRequired = true;
            }
            else
            {
                _ = ((ISettingsHost)this).RestartAgentAsync();
            }
        }

        return new TaskSettingsSaveResult(true, settingsStrings.TasksSavedMessage, RestartRequired: restartRequired);
    }

    void ISettingsHost.OpenTaskWorkspaceFolder(Window owner)
    {
        string workspacePath = taskSettings.ResolveWorkspacePath(options.SettingsDirectory, message => sessionLog.Append("Task " + message));
        OpenDirectoryInExplorer(owner, workspacePath);
    }

    DeveloperViewState ISettingsHost.GetDeveloperState() => new(
        RendererStatus: rendererStatusText,
        CanStartRenderer: CanStartRenderer,
        CanStopRenderer: renderer.IsRunning || pendingRendererRestart is not null,
        WallpaperPreview: wallpaperPreviewSource,
        AgentActionStatus: agentActionStatusText);

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsWindow();

    private void OpenSettingsWindow()
    {
        if (settingsWindow is not null)
        {
            if (settingsWindow.WindowState == WindowState.Minimized)
                settingsWindow.WindowState = WindowState.Normal;
            settingsWindow.Activate();
            return;
        }

        settingsWindow = new SettingsWindow(this);
        settingsWindow.Closed += (_, _) => settingsWindow = null;
        settingsWindow.Show();
    }

    void ISettingsHost.OpenLogFolder(Window owner) => OpenDirectoryInExplorer(owner, options.SettingsDirectory);
    void ISettingsHost.OpenSettingsFolder(Window owner) => OpenDirectoryInExplorer(owner, options.SettingsDirectory);

    IReadOnlyList<McpServerStatusSnapshot> ISettingsHost.GetMcpServers() =>
        mcpServerManager.GetServerSnapshots();

    IReadOnlyList<McpRunningToolSnapshot> ISettingsHost.GetMcpRunningTools() =>
        mcpServerManager.GetRunningToolSnapshots();

    bool ISettingsHost.HasMcpEnvSecret(string serverId, string envName) =>
        secretsStore.HasMcpEnvSecret(serverId, envName);

    Task<McpServerSaveResult> ISettingsHost.SaveMcpServerAsync(McpServerSaveRequest request, CancellationToken cancellationToken) =>
        mcpServerManager.SaveServerAsync(request, cancellationToken);

    Task ISettingsHost.SetMcpServerEnabledAsync(string serverId, bool enabled, CancellationToken cancellationToken) =>
        mcpServerManager.SetServerEnabledAsync(serverId, enabled, cancellationToken);

    Task ISettingsHost.RestartMcpServerAsync(string serverId, CancellationToken cancellationToken) =>
        mcpServerManager.RestartServerAsync(serverId, cancellationToken);

    Task<McpServerTestResult> ISettingsHost.TestMcpServerAsync(string serverId, CancellationToken cancellationToken) =>
        mcpServerManager.TestServerAsync(serverId, cancellationToken);

    Task ISettingsHost.DeleteMcpServerAsync(string serverId) =>
        mcpServerManager.DeleteServerAsync(serverId);

    void ISettingsHost.SetMcpToolPolicy(string qualifiedToolName, McpToolPolicy policy) =>
        mcpServerManager.SetToolPolicy(qualifiedToolName, policy);

    ModelsPersonasViewState ISettingsHost.GetModelsPersonasState() =>
        characterRosterManager.GetViewState(settingsStrings);

    (bool IsValid, string? FailureReason) ISettingsHost.ValidateVrmFile(string sourcePath) =>
        characterRosterManager.ValidateCandidateVrmFile(sourcePath);

    Task<ModelOperationResult> ISettingsHost.AddVrmModelAsync(string sourcePath, string displayName, CancellationToken cancellationToken) =>
        characterRosterManager.AddModelAsync(sourcePath, displayName, cancellationToken);

    Task<ModelOperationResult> ISettingsHost.RemoveVrmModelAsync(string modelId, CancellationToken cancellationToken) =>
        characterRosterManager.RemoveModelAsync(modelId, cancellationToken);

    Task<ModelOperationResult> ISettingsHost.SelectModelAsync(string modelId, CancellationToken cancellationToken) =>
        characterRosterManager.SelectModelAsync(modelId, cancellationToken);

    ModelOperationResult ISettingsHost.SetModelPersona(string modelId, string personaId) =>
        characterRosterManager.SetModelPersona(modelId, personaId);

    ModelOperationResult ISettingsHost.SetVrmModelIcon(string modelId, string picturePath)
    {
        byte[]? ico = CharacterIconImporter.TryConvert(picturePath, message => sessionLog.Append(message));
        return ico is null
            ? new ModelOperationResult(false, ErrorKind: ModelOperationErrorKind.InvalidIcon)
            : characterRosterManager.SetModelIcon(modelId, ico);
    }

    ModelOperationResult ISettingsHost.ClearVrmModelIcon(string modelId) =>
        characterRosterManager.ClearModelIcon(modelId);

    void ISettingsHost.OpenPersonasFolder(Window owner)
    {
        personaStore.EnsurePersonaDirectory(PersonaStore.DefaultPersonaId);
        OpenDirectoryInExplorer(owner, personaStore.PersonasDirectory);
    }

    void ISettingsHost.OpenPersonaMemoryFolder(Window owner, string personaId)
    {
        // Only the Agent writes notes; an empty kb folder is what the Agent itself treats as "no memory yet".
        string personaDirectory = personaStore.EnsurePersonaDirectory(personaId);
        OpenDirectoryInExplorer(owner, PersonaStore.MemoryDirectoryOf(personaDirectory));
    }

    private void OpenDirectoryInExplorer(Window owner, string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            sessionLog.Append($"Could not open folder '{directory}': {ex.GetType().Name}");
            RecordStatusError(settingsStrings.ErrorOpenFolderFailed);
            MessageBox.Show(owner, settingsStrings.ErrorOpenFolderFailed, options.DisplayName);
        }
    }

    void ISettingsHost.ChooseImage(Window owner) => ChooseImageCore(owner);

    private void ChooseImageCore(Window owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = settingsStrings.DevImageDialogTitle,
            Filter = settingsStrings.DevImageDialogFilter
        };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            wallpaperPreviewSource = LoadImage(dialog.FileName);
            NotifyDeveloperStateChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException)
        {
            MessageBox.Show(owner, settingsStrings.DevImageLoadFailed, options.DisplayName);
            return;
        }
        try { settings.SaveImagePath(dialog.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner, settingsStrings.DevImageSaveFailed, options.DisplayName);
        }
    }

    private static BitmapImage? LoadDefaultWallpaperPreview()
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri("pack://application:,,,/Assets/DefaultWallpaper.png", UriKind.Absolute);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UriFormatException or NotSupportedException)
        {
            return null;
        }
    }

    private static BitmapImage LoadImage(string path)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private string?[] CollectSecretsForRedaction()
    {
        var secrets = new List<string?>();
        string? envApiKey = Environment.GetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(envApiKey))
            secrets.Add(envApiKey);
        foreach (string storedSecret in secretsStore.GetAllSecretValuesForRedaction())
            secrets.Add(storedSecret);
        return secrets.ToArray();
    }

    // Multi-line redaction for crash.log (stack traces are kept).
    internal string RedactSecrets(string text)
    {
        foreach (string? secret in CollectSecretsForRedaction())
            if (!string.IsNullOrWhiteSpace(secret)) text = GeminiModelProvider.RedactSecret(text, secret);
        return text;
    }

    internal static string RedactEnvironmentSecrets(string text)
    {
        string? envApiKey = Environment.GetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable);
        return string.IsNullOrWhiteSpace(envApiKey) ? text : GeminiModelProvider.RedactSecret(text, envApiKey);
    }

    // Called by App after an unexpected UI-thread exception that the app survived.
    internal void ReportUnexpectedError() => RecordStatusError(settingsStrings.ErrorUnexpected);

    // Called by App when unexpected exceptions keep happening: ask the renderer to close, tell the user, exit.
    internal void ShutdownAfterFatalError(string crashLogPath)
    {
        fatalShutdownRequested = true;
        resumeRendererPath = null;
        CancelPendingRendererRestart();
        try { RequestRendererStop(); }
        catch (Exception ex) { sessionLog.Append($"Renderer stop during fatal shutdown failed ({ex.GetType().Name})."); }
        sessionLog.Append("Shutting down after repeated unexpected errors.");
        MessageBox.Show(this, settingsStrings.FormatFatalErrorDialog(crashLogPath), options.DisplayName);
        Application.Current.Shutdown(1);
    }

    // A second launch asked this instance to come to the front.
    internal void ActivateFromOtherInstance()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // Topmost toggle brings the window over the foreground app when Windows refuses plain activation.
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void RecordStatusError(string? message)
    {
        string sanitized = SettingsStatusFormatter.SanitizeErrorMessage(message, CollectSecretsForRedaction());
        if (string.IsNullOrEmpty(sanitized)) return;

        lastStatusError = new RecentStatusError(DateTimeOffset.Now, sanitized);
        NotifyStatusChanged();
    }

    // Pipe B listens from startup (message-contract 3.1). A second copy of the app cannot listen and exits.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        runtimeLink.ConnectionChanged += connected => Dispatcher.InvokeAsync(() =>
        {
            sessionLog.Append(connected
                ? $"Unity connected (contract {runtimeLink.PeerContractVersion ?? "?"}, renderer pid {renderer.ProcessId?.ToString() ?? "not started by Serene"})."
                : "Unity disconnected.");
            ShowRuntimeLink(connected);
            RefreshCharacterIcon();
            if (connected) SendDisplayMode();
        });
        // 3D state (connection, active model, models[]) feeds the status, the models section and the app icon.
        runtimeLink.StateUpdated += () => Dispatcher.InvokeAsync(() =>
        {
            NotifyStatusChanged();
            NotifyModelsPersonasChanged();
            RefreshCharacterIcon();
            FollowShownDisplayMode();
        });
        runtimeLink.VersionMismatchDetected += _ => Dispatcher.InvokeAsync(() => RecordStatusError(settingsStrings.ErrorUnityVersionMismatch));
        characterRosterManager.RosterChanged += () => Dispatcher.InvokeAsync(() =>
        {
            NotifyModelsPersonasChanged();
            NotifyStatusChanged();
            InvalidateStartupModelForIcon();
            RefreshCharacterIcon(force: true);
        });
        characterRosterManager.Start();
        // A Serene that crashed while the mascot was out left the room's still image as the wallpaper.
        if (wallpaper.HasRestorePoint) wallpaper.Restore();
        try { runtimeLink.Start(); }
        catch (RuntimeLinkUnavailableException ex)
        {
            sessionLog.Append(ex.Message);
            MessageBox.Show(this, "すでに起動しています。先に起動したアプリを使ってください。", options.DisplayName);
            exitRequested = true;
            exitReady = true;
            Close();
            return;
        }
        ShowRuntimeLink(false);
        mcpServerManager.StateChanged += () => Dispatcher.InvokeAsync(() =>
        {
            NotifyStatusChanged();
            NotifyMcpStateChanged();
        });
        _ = mcpServerManager.StartEnabledServersAsync(lifetime.Token);
        StartAgentIntegration();
        StartVoice();
        idleSearchScheduler.Start();
        StartResident();
    }

    private void ShowRuntimeLink(bool connected)
    {
        if (!connected && wasUnityConnected)
            RecordStatusError(settingsStrings.ErrorUnityDisconnected);

        wasUnityConnected = connected;
        // A restart (mode change, PC unlock) waits until the old 3D's pipe is closed; this is that moment.
        if (!connected) TryResumeRenderer();
        NotifyDeveloperStateChanged();
        NotifyStatusChanged();
        NotifyModelsPersonasChanged();
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)) return;
        sessionLog.Append(e.Reason.ToString());
        _ = Dispatcher.InvokeAsync(() => ApplySessionChange(e.Reason));
    }

    private void ApplySessionChange(SessionSwitchReason reason)
    {
        if (!IsLoaded) return;
        sessionLocked = reason == SessionSwitchReason.SessionLock;
        if (sessionLocked)
        {
            NotifyDeveloperStateChanged();
            if (renderer.ExecutablePath is string path && RequestRendererStop()) resumeRendererPath = path;
        }
        else
        {
            NotifyDeveloperStateChanged();
            TryResumeRenderer();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (settingsWindow is not null)
        {
            SettingsWindow toClose = settingsWindow;
            settingsWindow = null;
            toClose.Close();
        }

        trayIcon?.Dispose();
        trayIcon = null;
        EndDisplay();
        CloseDesktopIcons();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        resumeRendererPath = null;
        CancelPendingRendererRestart();
        DiscardPendingDialogueQueue();
        StopVoice();
        lifetime.Cancel();
        lifetime.Dispose();
        idleSearchScheduler.Dispose();
        agentTaskManager.Shutdown(TimeSpan.FromSeconds(3));
        characterRosterManager.Dispose();
        mcpServerManager.Shutdown(TimeSpan.FromSeconds(3));
        agentRuntime.Shutdown(TimeSpan.FromSeconds(2));
        _ = runtimeLink.DisposeAsync().AsTask();
        base.OnClosed(e);
    }
}
