#nullable enable
using System.Windows;
using System.Windows.Media;

namespace Serene.Desktop;

internal sealed record DeveloperViewState(
    string RendererStatus,
    bool CanStartRenderer,
    bool CanStopRenderer,
    string ExpressionStatus,
    bool CanSendExpression,
    string WallpaperStatus,
    bool CanChangeWallpaper,
    ImageSource? WallpaperPreview,
    string AgentActionStatus);

internal interface ISettingsHost
{
    SettingsStrings SettingsStrings { get; }
    bool IsAgentRestarting { get; }

    event Action? StatusChanged;
    event Action? DeveloperStateChanged;

    SettingsStatusInput GetStatusInput();
    DeveloperViewState GetDeveloperState();

    void OpenLogFolder(Window owner);
    Task RestartAgentAsync();

    void StartRenderer(Window owner);
    void StopRenderer();
    Task SendSmileAsync();
    Task ResetSmileAsync();
    Task ApplyWallpaperAsync();
    Task CloseWallpaperAsync();
    void ChooseImage(Window owner);
    void OpenSettingsFolder(Window owner);
}
