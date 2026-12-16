using System;
using System.Collections;
using System.IO;
using Serene.Display;
using Serene.Mascot;
using UnityEngine;

// Switches the display of the running renderer between the room window, the wallpaper and the mascot, without
// restarting it: the character, its state and the chat go on.
//   room      : an ordinary window.
//   wallpaper : the room fills the primary monitor on the desktop, above the icons (WallpaperWindowNative).
//   mascot    : only the character on a transparent topmost window (MascotStage, MascotWindow). The room keeps running
//               underneath; Serene sets a still image of it (without the character) as the Windows wallpaper.
// Hybrid (2026-12-14): in wallpaper mode, a window of another app over the wallpaper turns the character into the
// mascot; when the desktop is clear again it goes back into the wallpaper. Serene's setting can turn this off.
public sealed partial class DisplayModeController : MonoBehaviour
{
    private const float CoverCheckInterval = 0.25f;
    private const float KeepOnTopInterval = 2f;
    private const float WindowWaitSeconds = 10f;
    private const string StillFilePrefix = "display-still-";

    // The mode shown now. Static so the pipe and the room can read it without a reference.
    public static DisplayMode ShownMode { get; private set; }
    // The newest still image of the room (two files are used in turn: Windows keeps a wallpaper by its path).
    public static string StillImagePath { get; private set; }
    public static DisplayModeController Current { get; private set; }
    public static event Action Changed;

    private DisplayMode requested;
    private bool autoMascot;
    private bool ready;
    private readonly CoverDebounce cover = new CoverDebounce();
    private GameObject mascotRoot;
    private int nextStill;
    private float nextCoverCheck;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private float nextKeepOnTop;
    private IntPtr hWnd;
    private MascotRect roomRect;
    private bool roomRectKnown;
#endif

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetState()
    {
        ShownMode = DisplayMode.Room;
        StillImagePath = null;
        Current = null;
        Changed = null;
    }

    public void Initialize(DisplayMode mode, bool automatic)
    {
        requested = mode;
        autoMascot = automatic;
        Current = this;
    }

    // display.set from Serene: the mode the user chose. A choice starts from the current windows without waiting.
    public void Request(DisplayMode mode, bool? automatic)
    {
        bool changed = mode != requested || (automatic.HasValue && automatic.Value != autoMascot);
        requested = mode;
        if (automatic.HasValue) autoMascot = automatic.Value;
        if (changed) Debug.Log($"[Display] requested {DisplayLaunchOptions.Name(mode)} (auto mascot {autoMascot})");
        if (changed && DisplayModePolicy.WatchesWindows(requested, autoMascot)) cover.Reset(OtherWindowOver());
        ApplyEffective();
    }

    private IEnumerator Start()
    {
        StillImagePath = NewestStill();
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        // The player window can appear a few frames after the first scene loads.
        float until = Time.realtimeSinceStartup + WindowWaitSeconds;
        while (hWnd == IntPtr.Zero && Time.realtimeSinceStartup < until)
        {
            hWnd = MascotWindowNative.FindOwnWindow();
            if (hWnd == IntPtr.Zero) yield return null;
        }
        if (hWnd == IntPtr.Zero)
        {
            Debug.LogWarning("[Display] player window not found; the display stays a room window.");
            yield break;
        }
        WallpaperWindowNative.SaveOriginalStyle(hWnd);
        roomRect = WallpaperWindowNative.GetRect(hWnd);
        roomRectKnown = roomRect.Width >= MinRoomWidth;
#else
        yield return null;
#endif
        ready = true;
        if (DisplayModePolicy.WatchesWindows(requested, autoMascot)) cover.Reset(OtherWindowOver());
        ApplyEffective();
    }

    private readonly MosaicTransition mosaic = new MosaicTransition();
    private DisplayMode destination;

    private void Update()
    {
        if (!ready) return;
        if (DisplayModePolicy.WatchesWindows(requested, autoMascot) && Time.unscaledTime >= nextCoverCheck)
        {
            nextCoverCheck = Time.unscaledTime + CoverCheckInterval;
            bool before = cover.Covered;
            if (cover.Update(OtherWindowOver(), Time.unscaledTimeAsDouble) != before) ApplyEffective();
        }
        if (destination != ShownMode || mosaic.Amount > 0)
        {
            // A covering window can disappear during the outgoing animation, before
            // the normal debounce would notice. Recheck once before changing styles.
            if (destination != ShownMode && mosaic.Amount >= 1 &&
                DisplayModePolicy.WatchesWindows(requested, autoMascot))
            {
                bool covered = OtherWindowOver();
                if (covered != cover.Covered)
                {
                    cover.Reset(covered);
                    ApplyEffective();
                }
            }
            bool framed = mascotRoot == null || mascotRoot.GetComponent<MascotStage>().IsFramed;
            if (mosaic.Advance(ShownMode, destination, Time.unscaledDeltaTime, framed))
                SwitchTo(destination);
        }
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        if (ShownMode == DisplayMode.Wallpaper && Time.unscaledTime >= nextKeepOnTop)
        {
            nextKeepOnTop = Time.unscaledTime + KeepOnTopInterval;
            if (!WallpaperWindowNative.KeepOnTop(hWnd))
            {
                Debug.Log("[Display] the desktop window changed (Explorer restarted?); putting the wallpaper back");
                EmbedWallpaper();
            }
        }
#endif
    }

    private bool OtherWindowOver()
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        WallpaperWindowNative.PrimaryMonitor(out MascotRect monitor, out _);
        return WallpaperWindowNative.OtherWindowOver(monitor);
#else
        return false;
#endif
    }

    private void ApplyEffective()
    {
        if (!ready) return;
        DisplayMode target = DisplayModePolicy.Effective(requested, autoMascot, cover.Covered);
        // The first apply always places the window: a room start may need its size fixed (see RoomRect).
        destination = target;
        if (firstPlacementDone && target != DisplayMode.Room && ShownMode != DisplayMode.Room) return;
        mosaic.Reset();
        if (!firstPlacementDone || target != ShownMode) SwitchTo(target);
    }

    private bool firstPlacementDone;

    private void SwitchTo(DisplayMode target)
    {
        DisplayMode from = ShownMode;
        firstPlacementDone = true;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        if (from == DisplayMode.Room && mascotRoot == null && !WallpaperWindowNative.IsEmbedded(hWnd))
        {
            MascotRect now = WallpaperWindowNative.GetRect(hWnd);
            if (now.Width >= MinRoomWidth) { roomRect = now; roomRectKnown = true; }
        }
#endif
        // The still image needs the room as it is drawn now: take it before the mascot turns the room's lights off.
        if (target == DisplayMode.Mascot && mascotRoot == null && from != DisplayMode.Mascot) CaptureStill();
        if (target != DisplayMode.Mascot && mascotRoot != null)
        {
            // Now, not at the end of the frame: the window's next style must not be undone by the mascot's clean-up.
            DestroyImmediate(mascotRoot);
            mascotRoot = null;
        }

        bool placed = true;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        switch (target)
        {
            case DisplayMode.Room:
                WallpaperWindowNative.Release(hWnd, RoomRect(), showFrame: true);
                break;
            case DisplayMode.Wallpaper:
                placed = EmbedWallpaper();
                break;
            case DisplayMode.Mascot:
                if (WallpaperWindowNative.IsEmbedded(hWnd))
                {
                    WallpaperWindowNative.PrimaryMonitor(out MascotRect monitor, out _);
                    WallpaperWindowNative.Release(hWnd, monitor, showFrame: false);
                }
                break;
        }
#endif
        if (!placed)
        {
            Debug.LogWarning("[Display] the desktop window was not found; showing the room window instead.");
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            WallpaperWindowNative.Release(hWnd, RoomRect(), showFrame: true);
#endif
            target = DisplayMode.Room;
        }
        if (target == DisplayMode.Mascot && mascotRoot == null)
        {
            mascotRoot = new GameObject("SereneMascot");
            DontDestroyOnLoad(mascotRoot);
            mascotRoot.AddComponent<MascotStage>();
            mascotRoot.AddComponent<MascotWindow>();
        }
        destination = target;
        if (target == DisplayMode.Room) mosaic.Reset();
        ShownMode = target;
        Debug.Log($"[Display] {DisplayLaunchOptions.Name(from)} -> {DisplayLaunchOptions.Name(target)}" +
            (target == DisplayMode.Mascot ? $" (still {StillImagePath ?? "none"})" : ""));
        Changed?.Invoke();
    }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private bool EmbedWallpaper()
    {
        WallpaperWindowNative.PrimaryMonitor(out MascotRect monitor, out _);
        return WallpaperWindowNative.Embed(hWnd, monitor);
    }

    // The room window as it was last; a renderer that started as wallpaper or mascot gets 1024 x 768 in the middle of
    // the primary monitor (Unity would reopen it in the size of the last run, which may be the whole monitor).
    private MascotRect RoomRect()
    {
        if (roomRectKnown) return roomRect;
        WallpaperWindowNative.PrimaryMonitor(out _, out MascotRect work);
        int width = Math.Min(1024, work.Width), height = Math.Min(768, work.Height);
        return new MascotRect(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height);
    }
#endif

    // Smaller than this, the room window kept a mascot size from an earlier run.
    private const int MinRoomWidth = 640;

    private void CaptureStill()
    {
        FurnitureEditController room = FindFirstObjectByType<FurnitureEditController>();
        if (room == null) return;
        int width = 1920, height = 1080;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        WallpaperWindowNative.PrimaryMonitor(out MascotRect monitor, out _);
        width = monitor.Width;
        height = monitor.Height;
#endif
        string path = Path.Combine(Application.persistentDataPath, StillFilePrefix + nextStill + ".png");
        if (!room.TryExportStillImage(path, width, height)) return;
        nextStill = 1 - nextStill;
        StillImagePath = path;
    }

    // The still image of the last run, for a renderer that starts as the mascot (the room is not drawn then).
    private string NewestStill()
    {
        string newest = null;
        DateTime newestTime = DateTime.MinValue;
        for (int i = 0; i < 2; i++)
        {
            string path = Path.Combine(Application.persistentDataPath, StillFilePrefix + i + ".png");
            if (!File.Exists(path)) continue;
            DateTime time = File.GetLastWriteTimeUtc(path);
            if (time <= newestTime) continue;
            newest = path;
            newestTime = time;
            nextStill = 1 - i;
        }
        return newest;
    }

    private void OnDestroy()
    {
        if (ReferenceEquals(Current, this)) Current = null;
    }
}
