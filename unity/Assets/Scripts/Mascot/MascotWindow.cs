using System;
using System.Collections;
using System.IO;
using Serene.Mascot;
using UnityEngine;

// Mascot window behavior. A transparent topmost window covers the whole monitor; the character is drawn in a
// "character box" inside it. Drag moves the box, the wheel resizes it, Ctrl + wheel frames closer (full body to face),
// a click makes the character react.
// Clicks pass through to the apps below wherever the pixel under the cursor is transparent.
// The box is saved. Only the Windows player changes the window; in the Editor the Game view shows the stage as is.
[RequireComponent(typeof(MascotStage))]
public sealed class MascotWindow : MonoBehaviour
{
    private const string LayoutFile = "mascot-window.json";
    private const float AlphaHitThreshold = 0.1f;
    private const float TopmostCheckInterval = 2f;
    private const float FullScreenCheckInterval = 1f;

    private MascotStage stage;

    // The running mascot window (one per process); the pipe uses it for chat instructions.
    public static MascotWindow Current { get; private set; }

    // The cursor came onto the character or left it (debounced), or a drag started or ended: Serene shows its icons
    // (power, settings, chat) next to the character, and hides them while it is dragged (room.mascotHover,
    // room.mascotDragging, contract version 1.8; ticket F2-4). Changes of the box alone are not sent: the icons
    // stay where they appeared instead of following the width that changes with every motion.
    public static event Action HoverChanged;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private IntPtr hWnd;
    private MascotRect window;
    private MascotRect monitor;
    private MascotRect box;
    private int zoom;
    private bool hovering;
    private bool clickThrough;
    private bool pressing;
    private bool dragging;
    private bool wasDown;
    private bool panning;
    private int panLastX, panLastY;
    private double boxWidth;
    private float pressTime;
    private int pressCursorX, pressCursorY;
    private int pressBoxX, pressBoxY;
    private float nextTopmostCheck;
    private float nextFullScreenCheck;
    private bool hiddenForFullScreen;
    private int gamingX, gamingY;

    // Sitting on the top edge of a window (seatWindow) or the taskbar (seatWindow = 0, seatOnTaskbar).
    private bool seated;
    private bool seatOnTaskbar;
    private IntPtr seatWindow;
    private float seatedAt;
    private int seatEdgeY;
    private int seatWindowX;
    private readonly System.Collections.Generic.List<IntPtr> seatHandles = new System.Collections.Generic.List<IntPtr>();
    private readonly System.Collections.Generic.List<MascotRect> seatRects = new System.Collections.Generic.List<MascotRect>();

    // Dozing after no input for a while (SERENE_MASCOT_SLEEP_SECONDS overrides, for demos; 0 turns it off).
    private double sleepAfterSeconds = MascotWindowLayout.DefaultSleepAfterSeconds;
    private float nextSleepCheck;
    private Texture2D probe;
    private readonly WaitForEndOfFrame endOfFrame = new WaitForEndOfFrame();
    private readonly MascotHoverReport hoverReport = new MascotHoverReport();
    private MascotRect reportedBox;
#endif

    // True while the cursor is on the character; box is the character box in screen pixels when it came on.
    public bool TryGetCursorOnCharacter(out MascotRect characterBox)
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        characterBox = reportedBox;
        return hWnd != IntPtr.Zero && hoverReport.Reported;
#else
        characterBox = default;
        return false;
#endif
    }

    // True while the character is dragged (moved, or Ctrl + drag inside the box).
    public bool IsDragging
    {
        get
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            return hWnd != IntPtr.Zero && hoverReport.Dragging;
#else
            return false;
#endif
        }
    }

    private void Awake()
    {
        stage = GetComponent<MascotStage>();
        Current = this;
    }

    // Moves the character to the next monitor (Ctrl + Alt + M, or a chat instruction). False when there is no other
    // monitor or the window is not ready.
    public bool MoveToNextMonitor()
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        if (hWnd == IntPtr.Zero) return false;
        var monitors = MascotWindowNative.Monitors();
        int next = MascotWindowLayout.NextMonitor(monitors, box.CenterX, box.Y + box.Height / 2);
        if (next < 0)
        {
            Debug.Log("[Mascot] move to next monitor: only one monitor");
            return false;
        }
        MascotRect target = monitors[next];
        MascotWindowNative.MonitorAt(box.CenterX, box.Y + box.Height / 2, out _, out MascotRect fromArea);
        MascotWindowNative.MonitorAt(target.CenterX, target.Y + target.Height / 2, out MascotRect toMonitor, out MascotRect toArea);
        LeaveSeat();
        monitor = toMonitor;
        window = MascotWindowLayout.WindowFor(monitor);
        box = MascotWindowLayout.MoveToArea(box, fromArea, toArea);
        boxWidth = box.Width;
        MascotWindowNative.Place(hWnd, window, true);
        ApplyBox();
        SaveLayout();
        Debug.Log($"[Mascot] moved to monitor {monitor}, window {window}, character box {box}");
        return true;
#else
        return false;
#endif
    }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private void Start()
    {
        probe = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        StartCoroutine(InitializeWindow());
        StartCoroutine(HitTestLoop());
    }

    private IEnumerator InitializeWindow()
    {
        // The player window can appear a few frames after the first scene loads.
        for (int i = 0; i < 300 && hWnd == IntPtr.Zero; i++)
        {
            hWnd = MascotWindowNative.FindOwnWindow();
            if (hWnd == IntPtr.Zero) yield return null;
        }
        if (hWnd == IntPtr.Zero)
        {
            Debug.LogWarning("[Mascot] player window not found; mascot window not applied.");
            yield break;
        }
        box = LoadLayout(out monitor, out zoom, out int panX, out int panY);
        stage.Zoom = zoom / (float)MascotWindowLayout.MaxZoom;
        stage.Pan = new Vector2(panX / 1000f, panY / 1000f);
        boxWidth = box.Width;
        window = MascotWindowLayout.WindowFor(monitor);
        MascotWindowNative.MakeMascotWindow(hWnd, window);
        string sleepSetting = Environment.GetEnvironmentVariable("SERENE_MASCOT_SLEEP_SECONDS");
        if (double.TryParse(sleepSetting, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double s) && s >= 0)
            sleepAfterSeconds = s;
        if (!MascotWindowNative.RegisterMoveMonitorHotKey(hWnd))
            Debug.LogWarning("[Mascot] Ctrl+Alt+M is used by another app; move the character with a chat instruction instead.");
        clickThrough = false;
        ApplyBox();
        Debug.Log($"[Mascot] window {window}, character box {box}");
    }

    private void ApplyBox()
    {
        MascotWindowLayout.Viewport(box, window, out float x, out float y, out float w, out float h);
        stage.SetViewport(new Rect(x, y, w, h));
        MascotWindowNative.PublishBox(hWnd, box);
    }

    private void Update()
    {
        if (hWnd == IntPtr.Zero) return;

        WatchForStalls();
        MainThreadWatchdog.Mark("Mascot.PollInput");
        MascotWindowNative.PollInput(!clickThrough);

        if (MascotWindowNative.TakeHotKeyPresses() > 0) MoveToNextMonitor();

        if (Time.unscaledTime >= nextFullScreenCheck)
        {
            nextFullScreenCheck = Time.unscaledTime + FullScreenCheckInterval;
            MainThreadWatchdog.Mark("Mascot.FullScreenApp");
            FullScreenPlace place = MascotWindowNative.FullScreenApp(hWnd, monitor, out MascotRect gameMonitor);
            bool fullScreen = place == FullScreenPlace.MascotMonitor;
            if (fullScreen != hiddenForFullScreen)
            {
                hiddenForFullScreen = fullScreen;
                MascotWindowNative.SetHidden(hWnd, fullScreen);
                stage.SetVisible(!fullScreen);
                Debug.Log(fullScreen ? "[Mascot] hidden: full-screen app" : "[Mascot] shown again");
            }
            // A game (any full-screen app) on another monitor: stay and watch it (2026-12-11 decision).
            int gx = 0, gy = 0;
            if (place == FullScreenPlace.OtherMonitor) MascotWindowLayout.DirectionOf(gameMonitor, monitor, out gx, out gy);
            if (gx != gamingX || gy != gamingY)
            {
                gamingX = gx;
                gamingY = gy;
                stage.SetGaming(gx, gy);
            }
        }
        if (hiddenForFullScreen)
        {
            ReportHover(false);
            pressing = dragging = false;
            if (!clickThrough) { clickThrough = true; MascotWindowNative.SetClickThrough(hWnd, true); }
            MascotWindowNative.TakeWheelDelta();
            MascotWindowNative.TakeZoomDelta();
            return;
        }

        MainThreadWatchdog.Mark("Mascot.input and drag");
        MascotWindowNative.GetCursor(out int cx, out int cy);
        bool down = MascotWindowNative.IsLeftButtonDown();

        // Only a press that starts on the character: a button already held (dragging a window under the character)
        // must not pick it up.
        bool pressedNow = down && !wasDown;
        wasDown = down;
        if (!pressing && pressedNow && hovering)
        {
            pressing = true;
            dragging = false;
            panning = MascotWindowNative.IsControlDown();
            panLastX = cx;
            panLastY = cy;
            pressTime = Time.unscaledTime;
            pressCursorX = cx;
            pressCursorY = cy;
            pressBoxX = box.X;
            pressBoxY = box.Y;
        }
        else if (pressing && down)
        {
            int dx = cx - pressCursorX, dy = cy - pressCursorY;
            if (!dragging && MascotWindowLayout.IsDrag(dx, dy))
            {
                dragging = true;
                if (!panning) LeaveSeat();
            }
            if (dragging && panning)
            {
                // Ctrl + drag: the box stays, the picture inside moves (look at another part of the body).
                stage.PanByPixels(cx - panLastX, cy - panLastY, box.Height);
                panLastX = cx;
                panLastY = cy;
            }
            else if (dragging)
            {
                MascotRect moved = MascotWindowLayout.KeepMostlyInside(new MascotRect(pressBoxX + dx, pressBoxY + dy, box.Width, box.Height), window);
                stage.Nudge(moved.X - box.X, moved.Y - box.Y, box.Height);
                box = moved;
                ApplyBox();
            }
        }
        else if (pressing && !down)
        {
            pressing = false;
            if (dragging && panning) SaveLayout();
            else if (dragging)
            {
                TrySit();
                SaveLayout();
            }
            else if (Time.unscaledTime - pressTime <= MascotWindowLayout.ClickMaxSeconds) stage.React();
            panning = false;
            dragging = false;
        }

        int wheel = MascotWindowNative.TakeWheelDelta();
        if (wheel != 0 && !dragging)
        {
            box = MascotWindowLayout.ResizeByWheel(box, wheel, window);
            boxWidth = box.Width;
            if (seated) seatedAt = Time.unscaledTime; // the hips moved in the box: put them on the edge again
            ApplyBox();
            SaveLayout();
        }

        int zoomWheel = MascotWindowNative.TakeZoomDelta();
        if (zoomWheel != 0 && !dragging)
        {
            int next = MascotWindowLayout.ZoomByWheel(zoom, zoomWheel);
            if (next != zoom)
            {
                zoom = next;
                stage.Zoom = zoom / (float)MascotWindowLayout.MaxZoom;
                if (seated) seatedAt = Time.unscaledTime;
                SaveLayout();
            }
        }

        MainThreadWatchdog.Mark("Mascot.KeepSeated and FitWidth");
        if (seated && !pressing) KeepSeated();
        FitWidth();

        if (Time.unscaledTime >= nextSleepCheck)
        {
            nextSleepCheck = Time.unscaledTime + 1f;
            MainThreadWatchdog.Mark("Mascot.sleep check");
            // A game pad does not count as input for Windows, so the character stays awake while a game is on.
            stage.SetSleeping(!stage.IsGaming && MascotWindowLayout.ShouldSleep(MascotWindowNative.IdleSeconds(), sleepAfterSeconds, pressing));
        }

        // Keep receiving the mouse while the button is held, even if the cursor leaves the character.
        bool wantClickThrough = !(hovering || pressing);
        if (wantClickThrough != clickThrough)
        {
            clickThrough = wantClickThrough;
            MainThreadWatchdog.Mark("Mascot.SetClickThrough");
            MascotWindowNative.SetClickThrough(hWnd, clickThrough);
        }

        if (Time.unscaledTime >= nextTopmostCheck)
        {
            nextTopmostCheck = Time.unscaledTime + TopmostCheckInterval;
            MainThreadWatchdog.Mark("Mascot.KeepTopmost");
            MascotWindowNative.KeepTopmost(hWnd);
        }
        ReportHover(hovering);
    }

    private void ReportHover(bool cursorOnCharacter)
    {
        if (!hoverReport.Update(cursorOnCharacter, pressing, pressing && dragging, Time.unscaledTimeAsDouble)) return;
        reportedBox = box;
        HoverChanged?.Invoke();
    }

    // The box width follows what is drawn (zoom, gestures); the height is the user's.
    private void FitWidth()
    {
        int target = MascotWindowLayout.WidthForAspect(box.Height, stage.DesiredAspect);
        boxWidth = MascotWindowLayout.FollowWidth(boxWidth, target, Time.unscaledDeltaTime);
        int width = (int)Math.Round(boxWidth);
        if (Math.Abs(width - box.Width) < 2) return;
        box = MascotWindowLayout.KeepMostlyInside(MascotWindowLayout.WithWidth(box, width), window);
        ApplyBox();
    }

    // Dropped with the hips near the top edge of a window or the taskbar: sit there.
    private void TrySit()
    {
        if (!stage.TryGetHipsFromTop(out float hips) || !MascotWindowLayout.HipsVisible(hips)) return;
        int hipsY = box.Y + Mathf.RoundToInt(hips * box.Height);
        MascotWindowNative.MonitorAt(box.CenterX, hipsY, out MascotRect monitorRect, out MascotRect workArea);
        MainThreadWatchdog.Mark("Mascot.SeatableWindows");
        MascotWindowNative.SeatableWindows(hWnd, seatHandles, seatRects);
        int found = MascotWindowLayout.FindSeatEdge(box.CenterX, hipsY, seatRects, monitorRect, workArea, out int edgeY);
        if (found == MascotWindowLayout.NoSeat || !stage.Sit()) return;
        seated = true;
        seatOnTaskbar = found == MascotWindowLayout.TaskbarSeat;
        seatWindow = seatOnTaskbar ? IntPtr.Zero : seatHandles[found];
        seatWindowX = seatOnTaskbar ? 0 : seatRects[found].X;
        seatEdgeY = edgeY;
        seatedAt = Time.unscaledTime;
        Debug.Log($"[Mascot] sitting on {(seatOnTaskbar ? "the taskbar" : "a window")} at y={edgeY}");
    }

    private void LeaveSeat()
    {
        if (!seated) return;
        seated = false;
        seatWindow = IntPtr.Zero;
        stage.Stand();
        Debug.Log("[Mascot] standing up");
    }

    // Keeps the hips on the edge while the sitting pose settles, and follows the window when it moves.
    // The window closed, minimized or maximized (its top at the top of the monitor): stand up.
    private void KeepSeated()
    {
        if (!stage.IsSitting) { seated = false; seatWindow = IntPtr.Zero; return; }
        // Every frame: a window being dragged moves every frame, and a coarser check made the character lag and jump.
        bool edgeMoved = false;
        if (!seatOnTaskbar)
        {
            if (!MascotWindowNative.TryGetSeatWindow(seatWindow, out MascotRect rect) || rect.Y <= monitor.Y + 4)
            {
                LeaveSeat();
                return;
            }
            int shift = rect.X - seatWindowX;
            edgeMoved = shift != 0 || rect.Y != seatEdgeY;
            seatWindowX = rect.X;
            seatEdgeY = rect.Y;
            if (shift != 0)
            {
                stage.Nudge(shift, 0, box.Height);
                box = new MascotRect(box.X + shift, box.Y, box.Width, box.Height);
            }
        }
        // After the pose has settled, the hips are not chased (the framing and the swaying keep moving them a little).
        bool settling = Time.unscaledTime - seatedAt < MascotWindowLayout.SeatSettleSeconds;
        if (!settling && !edgeMoved) return;
        if (!stage.TryGetHipsFromTop(out float hips)) return;
        if (!MascotWindowLayout.HipsVisible(hips)) { LeaveSeat(); return; } // zoomed toward the face: stand up
        int y = seatEdgeY - Mathf.RoundToInt(hips * box.Height);
        if (Math.Abs(y - box.Y) < 2) return;
        MascotRect next = MascotWindowLayout.KeepMostlyInside(new MascotRect(box.X, y, box.Width, box.Height), window);
        if (next.Equals(box)) return;
        box = next;
        ApplyBox();
    }

    // Reads the alpha of the finished frame under the cursor (1 pixel), only while the cursor is in the box.
    private IEnumerator HitTestLoop()
    {
        while (true)
        {
            yield return endOfFrame;
            if (hWnd == IntPtr.Zero) continue;
            MascotWindowNative.GetCursor(out int cx, out int cy);
            if (cx < box.X || cy < box.Y || cx >= box.Right || cy >= box.Bottom)
            {
                hovering = false;
                continue;
            }
            int x = cx - window.X, y = cy - window.Y;
            if (x < 0 || y < 0 || x >= Screen.width || y >= Screen.height)
            {
                hovering = false;
                continue;
            }
            MainThreadWatchdog.Mark("Mascot.hit test (ReadPixels)");
            probe.ReadPixels(new Rect(x, Screen.height - 1 - y, 1, 1), 0, 0, false);
            hovering = probe.GetPixel(0, 0).a > AlphaHitThreshold;
        }
    }

    private static string LayoutPath => Path.Combine(Application.persistentDataPath, LayoutFile);

    // The saved box decides the monitor; the first run uses the monitor under the cursor.
    private static MascotRect LoadLayout(out MascotRect monitorRect, out int savedZoom, out int panX, out int panY)
    {
        savedZoom = 0;
        panX = panY = 0;
        try
        {
            string json = File.Exists(LayoutPath) ? File.ReadAllText(LayoutPath) : null;
            if (json != null && MascotWindowLayout.TryParse(json, out MascotRect saved))
            {
                savedZoom = MascotWindowLayout.ParseZoom(json);
                MascotWindowLayout.ParsePan(json, out panX, out panY);
                MascotWindowNative.MonitorAt(saved.CenterX, saved.Y + saved.Height / 2, out monitorRect, out _);
                return MascotWindowLayout.Restore(saved, MascotWindowLayout.WindowFor(monitorRect));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.LogWarning($"[Mascot] could not read {LayoutFile}: {ex.Message}");
        }
        MascotWindowNative.GetCursor(out int cx, out int cy);
        MascotWindowNative.MonitorAt(cx, cy, out monitorRect, out MascotRect workArea);
        return MascotWindowLayout.Default(workArea);
    }

    private void SaveLayout()
    {
        try
        {
            Vector2 pan = stage.Pan;
            Serene.Shared.AtomicFile.WriteText(LayoutPath, MascotWindowLayout.Serialize(box, zoom,
                Mathf.RoundToInt(pan.x * 1000f), Mathf.RoundToInt(pan.y * 1000f)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.LogWarning($"[Mascot] could not save {LayoutFile}: {ex.Message}");
        }
    }

    // Diagnostics for "not responding": a long gap between frames (the main loop stopped).
    private const float StallFrameSeconds = 2f;

    private void WatchForStalls()
    {
        if (Time.frameCount > 30 && Time.unscaledDeltaTime >= StallFrameSeconds)
            Debug.Log($"[Mascot] frame stalled for {Time.unscaledDeltaTime:0.0} s ({DateTime.Now:HH:mm:ss})");
    }

#endif

    // Destroyed when the display leaves mascot mode (DisplayModeController) or the renderer quits.
    private void OnDestroy()
    {
        if (ReferenceEquals(Current, this)) Current = null;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        if (hWnd != IntPtr.Zero)
        {
            MascotWindowNative.ReleaseHotKey(hWnd);
            MascotWindowNative.UnmakeMascotWindow(hWnd);
        }
        if (probe != null) Destroy(probe);
#endif
    }
}
