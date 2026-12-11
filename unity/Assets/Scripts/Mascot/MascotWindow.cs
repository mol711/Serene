using System;
using System.Collections;
using System.IO;
using Serene.Mascot;
using UnityEngine;

// Mascot window behavior. A transparent topmost window covers the whole monitor; the character is drawn in a
// "character box" inside it. Drag moves the box, the wheel resizes it, a click makes the character react.
// Clicks pass through to the apps below wherever the pixel under the cursor is transparent.
// The box is saved. Only the Windows player changes the window; in the Editor the Game view shows the stage as is.
[RequireComponent(typeof(MascotStage))]
public sealed class MascotWindow : MonoBehaviour
{
    private const string LayoutFile = "mascot-window.json";
    private const float AlphaHitThreshold = 0.1f;
    private const float TopmostCheckInterval = 2f;

    private MascotStage stage;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private IntPtr hWnd;
    private MascotRect window;
    private MascotRect monitor;
    private MascotRect box;
    private bool hovering;
    private bool clickThrough;
    private bool pressing;
    private bool dragging;
    private float pressTime;
    private int pressCursorX, pressCursorY;
    private int pressBoxX, pressBoxY;
    private float nextTopmostCheck;
    private Texture2D probe;
    private readonly WaitForEndOfFrame endOfFrame = new WaitForEndOfFrame();
#endif

    private void Awake()
    {
        stage = GetComponent<MascotStage>();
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
        box = LoadLayout(out monitor);
        window = MascotWindowLayout.WindowFor(monitor);
        MascotWindowNative.MakeMascotWindow(hWnd, window);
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

        MascotWindowNative.GetCursor(out int cx, out int cy);
        bool down = MascotWindowNative.IsLeftButtonDown();

        if (!pressing && down && hovering)
        {
            pressing = true;
            dragging = false;
            pressTime = Time.unscaledTime;
            pressCursorX = cx;
            pressCursorY = cy;
            pressBoxX = box.X;
            pressBoxY = box.Y;
        }
        else if (pressing && down)
        {
            int dx = cx - pressCursorX, dy = cy - pressCursorY;
            if (!dragging && MascotWindowLayout.IsDrag(dx, dy)) dragging = true;
            if (dragging)
            {
                box = MascotWindowLayout.KeepInside(new MascotRect(pressBoxX + dx, pressBoxY + dy, box.Width, box.Height), window);
                ApplyBox();
            }
        }
        else if (pressing && !down)
        {
            pressing = false;
            if (dragging) SaveLayout(box);
            else if (Time.unscaledTime - pressTime <= MascotWindowLayout.ClickMaxSeconds) stage.React();
            dragging = false;
        }

        int wheel = MascotWindowNative.TakeWheelDelta();
        if (wheel != 0 && !dragging)
        {
            box = MascotWindowLayout.ResizeByWheel(box, wheel, window);
            ApplyBox();
            SaveLayout(box);
        }

        // Keep receiving the mouse while the button is held, even if the cursor leaves the character.
        bool wantClickThrough = !(hovering || pressing);
        if (wantClickThrough != clickThrough)
        {
            clickThrough = wantClickThrough;
            MascotWindowNative.SetClickThrough(hWnd, clickThrough);
        }

        if (Time.unscaledTime >= nextTopmostCheck)
        {
            nextTopmostCheck = Time.unscaledTime + TopmostCheckInterval;
            MascotWindowNative.KeepTopmost(hWnd);
        }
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
            probe.ReadPixels(new Rect(x, Screen.height - 1 - y, 1, 1), 0, 0, false);
            hovering = probe.GetPixel(0, 0).a > AlphaHitThreshold;
        }
    }

    private static string LayoutPath => Path.Combine(Application.persistentDataPath, LayoutFile);

    // The saved box decides the monitor; the first run uses the monitor under the cursor.
    private static MascotRect LoadLayout(out MascotRect monitorRect)
    {
        try
        {
            if (File.Exists(LayoutPath) && MascotWindowLayout.TryParse(File.ReadAllText(LayoutPath), out MascotRect saved))
            {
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

    private static void SaveLayout(MascotRect value)
    {
        try
        {
            Serene.Shared.AtomicFile.WriteText(LayoutPath, MascotWindowLayout.Serialize(value));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.LogWarning($"[Mascot] could not save {LayoutFile}: {ex.Message}");
        }
    }

    private void OnDestroy()
    {
        if (hWnd != IntPtr.Zero) MascotWindowNative.Unsubclass(hWnd);
        if (probe != null) Destroy(probe);
    }
#endif
}
