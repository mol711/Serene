using System;
using Serene.Mascot;
using UnityEngine;

// Mascot mode: only the character, on a transparent always-on-top window (no room).
// Serene starts the renderer with "-serene-mascot"; without it the renderer is the usual room.
// The scene is not changed: this bootstrap adds the mascot objects at runtime.
public static class MascotRuntime
{
    // Smaller than this in room mode means the window kept a mascot size from an earlier run.
    private const int MinRoomWindowWidth = 640;

    public static bool IsActive { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetState() => IsActive = false;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Bootstrap()
    {
        IsActive = MascotLaunchOptions.Detect(Environment.GetCommandLineArgs(),
            Environment.GetEnvironmentVariable(MascotLaunchOptions.EnvironmentVariable));
        if (!IsActive)
        {
            RestoreRoomWindowSize();
            return;
        }

        Debug.Log("[Mascot] mascot mode");
        var root = new GameObject("SereneMascot");
        UnityEngine.Object.DontDestroyOnLoad(root);
        root.AddComponent<MascotStage>();
        root.AddComponent<MascotWindow>();
    }

    // Unity remembers the last window size; a room started after mascot mode would open mascot-sized
    // and cannot be resized (resizableWindow is off).
    private static void RestoreRoomWindowSize()
    {
#if !UNITY_EDITOR
        if (Screen.fullScreenMode == FullScreenMode.Windowed && Screen.width < MinRoomWindowWidth)
            Screen.SetResolution(1024, 768, FullScreenMode.Windowed);
#endif
    }
}
