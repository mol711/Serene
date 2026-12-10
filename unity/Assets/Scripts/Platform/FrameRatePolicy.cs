// Frame-rate cap for the resident 3D room (no UnityEngine, so the .NET tests can check it).
// The project renders with vSyncCount 0, so without a target Unity draws as fast as the GPU allows.
// Serene stays open all day, so it draws at 60 fps while the window is in front and 30 fps otherwise
// (another app in front, or shown as a wallpaper through Lively).
public static class FrameRatePolicy
{
    public const int ForegroundFps = 60;
    public const int BackgroundFps = 30;

    public static int TargetFor(bool hasFocus) => hasFocus ? ForegroundFps : BackgroundFps;
}
