#nullable enable
using System.Windows;
using System.Windows.Media;

namespace Serene.Desktop;

internal sealed record DeveloperViewState(
    string RendererStatus,
    bool CanStartRenderer,
    bool CanStopRenderer,
    // The room's still image that Serene sets as the Windows wallpaper in mascot mode; null before the first one.
    ImageSource? WallpaperPreview,
    string? WallpaperPreviewPath,
    string AgentActionStatus);

internal sealed record AiConnectionViewState(
    string ProviderId,
    string? Endpoint,
    string? Model,
    int TimeoutSeconds,
    ApiKeySource ApiKeySource,
    bool SecretsDecryptionFailed);

internal sealed record AiConnectionSaveRequest(
    string ProviderId,
    string? Endpoint,
    string? Model,
    int TimeoutSeconds,
    string? NewApiKey,
    bool ClearStoredApiKey);

internal sealed record AiConnectionSaveResult(
    bool Succeeded,
    string Message,
    bool TimeoutRestartRequired = false);

internal sealed record TaskSettingsViewState(
    bool Enabled,
    string Cli,
    string WorkspacePath,
    bool IdleSearchEnabled = false,
    bool WorkspaceIsCustom = false);

internal sealed record TaskSettingsSaveRequest(
    bool Enabled,
    string Cli,
    bool IdleSearchEnabled = false);

internal sealed record TaskSettingsSaveResult(
    bool Succeeded,
    string Message,
    bool RestartRequired = false);

internal sealed record ResidentViewState(
    bool StartWithWindows,
    bool StartWithWindowsAvailable,
    bool CloseToTray,
    bool LaunchRendererOnStart,
    string DisplayMode,
    bool AutoMascot,
    string PowerAction,
    string TextEditor = TextEditorLauncher.Default,
    string TimerWallpaper = TimerDisplays.Overlay,
    string TimerMascot = TimerDisplays.Overlay);

internal sealed record ResidentSaveResult(bool Succeeded, string Message);

internal sealed record VoiceViewState(
    bool InputEnabled,
    bool OutputEnabled,
    int? VoicevoxStyleId,
    bool AsrFilesReady,
    Serene.Desktop.Voice.VoiceLocations? Locations = null);

internal sealed record VoiceSaveResult(bool Succeeded, string Message);

// Voices offered by the running VOICEVOX ENGINE; Available is false when it could not be reached.
internal sealed record VoicevoxVoicesResult(bool Available, IReadOnlyList<Serene.Desktop.Voice.VoicevoxVoice> Voices);

internal interface ISettingsHost
{
    SettingsStrings SettingsStrings { get; }
    bool IsAgentRestarting { get; }

    event Action? StatusChanged;
    event Action? DeveloperStateChanged;
    event Action? McpStateChanged;
    event Action? ModelsPersonasChanged;

    SettingsStatusInput GetStatusInput();
    DeveloperViewState GetDeveloperState();
    AiConnectionViewState GetAiConnectionState();
    AiConnectionSaveResult SaveAiConnection(AiConnectionSaveRequest request);
    Task<AiConnectionTestResult> TestAiConnectionAsync(AiConnectionSaveRequest draft, CancellationToken cancellationToken = default);
    TaskSettingsViewState GetTaskSettingsState();
    TaskSettingsSaveResult SaveTaskSettings(TaskSettingsSaveRequest request);
    void OpenTaskWorkspaceFolder(Window owner);
    // A folder the user chose for read-only tasks, checked by TaskSettings.CheckCustomWorkspace; null goes back to the
    // dedicated Serene folder. Used from the next task.
    TaskSettingsSaveResult SetTaskWorkspace(string? folderPath);

    void OpenLogFolder(Window owner);
    Task RestartAgentAsync();

    void StartRenderer(Window owner);
    void StopRenderer();
    void OpenSettingsFolder(Window owner);

    IReadOnlyList<McpServerStatusSnapshot> GetMcpServers();
    IReadOnlyList<McpRunningToolSnapshot> GetMcpRunningTools();
    bool HasMcpEnvSecret(string serverId, string envName);
    Task<McpServerSaveResult> SaveMcpServerAsync(McpServerSaveRequest request, CancellationToken cancellationToken = default);
    Task SetMcpServerEnabledAsync(string serverId, bool enabled, CancellationToken cancellationToken = default);
    Task RestartMcpServerAsync(string serverId, CancellationToken cancellationToken = default);
    Task<McpServerTestResult> TestMcpServerAsync(string serverId, CancellationToken cancellationToken = default);
    Task DeleteMcpServerAsync(string serverId);
    void SetMcpToolPolicy(string qualifiedToolName, McpToolPolicy policy);

    ModelsPersonasViewState GetModelsPersonasState();
    (bool IsValid, string? FailureReason) ValidateVrmFile(string sourcePath);
    Task<ModelOperationResult> AddVrmModelAsync(string sourcePath, string displayName, CancellationToken cancellationToken = default);
    Task<ModelOperationResult> RemoveVrmModelAsync(string modelId, CancellationToken cancellationToken = default);
    Task<ModelOperationResult> SelectModelAsync(string modelId, CancellationToken cancellationToken = default);
    ModelOperationResult SetModelPersona(string modelId, string personaId);
    // An added VRM's own app icon, from a picture file; clearing goes back to its persona's icon.
    ModelOperationResult SetVrmModelIcon(string modelId, string picturePath);
    ModelOperationResult ClearVrmModelIcon(string modelId);
    void OpenPersonasFolder(Window owner);
    // The persona's memory (K1 knowledge base: <persona folder>\kb) in Explorer, so the user can read or delete notes.
    void OpenPersonaMemoryFolder(Window owner, string personaId);
    // Persona look page (2026-12-15): the persona's colours, icon shapes and pictures; saving repaints at once when
    // it is the persona in use.
    PersonaLookEditState GetPersonaLook(string personaId);
    PersonaLookSaveResult SavePersonaLook(string personaId, PersonaLookSaveRequest request);
    // The persona's name, description, traits and search topics (persona.json); saving starts the persona in use again
    // so the AI reads the new text.
    PersonaProfileEditState GetPersonaProfile(string personaId);
    PersonaLookSaveResult SavePersonaProfile(string personaId, PersonaProfileDraft draft);

    ResidentViewState GetResidentState();
    ResidentSaveResult SetStartWithWindows(bool enabled);
    ResidentSaveResult SaveResidentSettings(ResidentSettings residentSettings);

    VoiceViewState GetVoiceState();
    // Saves and applies at once: the mic button, the ASR process and the read-aloud follow the new values.
    VoiceSaveResult SaveVoiceSettings(bool inputEnabled, bool outputEnabled, int? voicevoxStyleId);
    // Saves the ASR program, model, threads and the VOICEVOX URL, then applies them like SaveVoiceSettings.
    VoiceSaveResult SaveVoiceLocations(Serene.Desktop.Voice.VoiceLocations locations);
    Task<VoicevoxVoicesResult> GetVoicevoxVoicesAsync(CancellationToken cancellationToken = default);
    // Reads a short sentence aloud in the given voice (with the mouth moving); false when VOICEVOX failed.
    Task<bool> TestVoiceAsync(int voicevoxStyleId, CancellationToken cancellationToken = default);
}
