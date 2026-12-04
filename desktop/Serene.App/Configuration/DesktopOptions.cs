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

    public static DesktopOptions FromEnvironment() => new()
    {
        LivelyExecutable = Environment.GetEnvironmentVariable("SERENE_LIVELY_EXE"),
        LivelyWallpaperFolder = Environment.GetEnvironmentVariable("SERENE_LIVELY_WALLPAPER_FOLDER"),
        LivelyMonitor = int.TryParse(Environment.GetEnvironmentVariable("SERENE_LIVELY_MONITOR"), out int monitor) && monitor > 0
            ? monitor : 1
    };
}
