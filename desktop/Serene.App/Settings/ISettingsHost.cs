#nullable enable
using System.Windows;
using System.Windows.Media;

namespace Serene.Desktop;

internal sealed record DeveloperViewState(
    string RendererStatus,
    bool CanStartRenderer,
    bool CanStopRenderer,
    string WallpaperStatus,
    bool CanChangeWallpaper,
    ImageSource? WallpaperPreview,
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
    bool IdleSearchEnabled = false);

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
    bool MascotMode);

internal sealed record ResidentSaveResult(bool Succeeded, string Message);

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

    void OpenLogFolder(Window owner);
    Task RestartAgentAsync();

    void StartRenderer(Window owner);
    void StopRenderer();
    Task ApplyWallpaperAsync();
    Task CloseWallpaperAsync();
    void ChooseImage(Window owner);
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

    ResidentViewState GetResidentState();
    ResidentSaveResult SetStartWithWindows(bool enabled);
    ResidentSaveResult SaveResidentSettings(ResidentSettings residentSettings);
}
