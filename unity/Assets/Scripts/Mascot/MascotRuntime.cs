using System;
using Serene.Display;
using UnityEngine;

// Starts the display of the renderer. Serene passes the first mode ("-serene-display room|wallpaper|mascot") and
// changes it while the renderer runs (display.set); DisplayModeController does the switching.
// The scene is not changed: this bootstrap adds the display objects at runtime.
public static class MascotRuntime
{
    // True while only the character is shown (mascot mode); the room keeps running underneath.
    public static bool IsActive => DisplayModeController.ShownMode == DisplayMode.Mascot;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Bootstrap()
    {
        string[] args = Environment.GetCommandLineArgs();
        DisplayMode mode = DisplayLaunchOptions.DetectMode(args,
            Environment.GetEnvironmentVariable(DisplayLaunchOptions.EnvironmentVariable));
        bool autoMascot = DisplayLaunchOptions.DetectAutoMascot(args);
        Debug.Log($"[Display] start in {DisplayLaunchOptions.Name(mode)} mode (auto mascot {autoMascot})");
        var root = new GameObject("SereneDisplay");
        UnityEngine.Object.DontDestroyOnLoad(root);
        root.AddComponent<DisplayModeController>().Initialize(mode, autoMascot);
    }
}
