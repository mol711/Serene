#nullable enable
using System.IO;
using Serene.Shared;

namespace Serene.Desktop;

internal sealed record DesktopOptions
{
    public string DisplayName { get; init; } = RuntimeContract.ApplicationName;
    public string PipeName { get; init; } = RuntimeContract.ResolvePipeName();
    public string SettingsDirectory { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), RuntimeContract.ApplicationName);
    public string? LivelyExecutable { get; init; }
    public string? LivelyWallpaperFolder { get; init; }
    public int LivelyMonitor { get; init; } = 1;
    public TimeSpan WallpaperTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public bool AgentInProcess { get; init; }
    public string? AgentExecutable { get; init; }
    public string? RendererExecutable { get; init; }

    public static DesktopOptions FromEnvironment() => new()
    {
        LivelyExecutable = Environment.GetEnvironmentVariable("SERENE_LIVELY_EXE"),
        LivelyWallpaperFolder = Environment.GetEnvironmentVariable("SERENE_LIVELY_WALLPAPER_FOLDER"),
        LivelyMonitor = int.TryParse(Environment.GetEnvironmentVariable("SERENE_LIVELY_MONITOR"), out int monitor) && monitor > 0
            ? monitor : 1,
        AgentInProcess = ParseFlag(Environment.GetEnvironmentVariable("SERENE_AGENT_INPROCESS")),
        AgentExecutable = Environment.GetEnvironmentVariable(AgentExecutableResolver.EnvironmentVariableName),
        RendererExecutable = Environment.GetEnvironmentVariable(RendererExecutableResolver.EnvironmentVariableName)
    };

    private static bool ParseFlag(string? value) =>
        string.Equals(value?.Trim(), "1", StringComparison.Ordinal) ||
        string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
}
