using System;
using Serene.Display;
using Serene.Mascot;
using UnityEngine;

// Where the character is drawn on the screen while the room is shown (room window and wallpaper), published on the
// player window as the same properties the mascot uses (MascotWindowNative.PublishBox: Serene.Mascot.X, Y, Width,
// Height). Serene's speech bubble (the greeting at start, "じゃあね" at the power icon, the timers) reads them and
// stays next to the character. In mascot mode MascotWindow publishes the box itself; nothing is done here.
[DisallowMultipleComponent]
public sealed class CharacterScreenBox : MonoBehaviour
{
    private const float Interval = 0.1f;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private float nextUpdate;
    private CharacterActionController character;
    private SkinnedMeshRenderer[] parts;
    private FurnitureEditController furniture;
    private MascotRect published;
    private bool hasPublished;
    private DisplayMode publishedMode;
    private readonly Vector3[] corners = new Vector3[8];
#endif

    private void Update()
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        if (Time.unscaledTime < nextUpdate) return;
        nextUpdate = Time.unscaledTime + Interval;
        IntPtr hWnd = DisplayModeController.PlayerWindow;
        DisplayMode mode = DisplayModeController.ShownMode;
        if (hWnd == IntPtr.Zero || mode == DisplayMode.Mascot || DisplayModeController.Switching)
        {
            hasPublished = false;
            return;
        }
        if (!TryMeasure(hWnd, out MascotRect box)) return;
        // The mascot removes the properties when it goes away: publish again after a mode change.
        if (hasPublished && publishedMode == mode && Same(box, published)) return;
        MascotWindowNative.PublishBox(hWnd, box);
        published = box;
        publishedMode = mode;
        hasPublished = true;
#endif
    }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private bool TryMeasure(IntPtr hWnd, out MascotRect box)
    {
        box = default;
        if (character == null || parts == null || Array.TrueForAll(parts, r => r == null))
        {
            character = FindAnyObjectByType<CharacterActionController>();
            parts = character != null ? character.GetComponentsInChildren<SkinnedMeshRenderer>() : null;
        }
        if (furniture == null) furniture = FindAnyObjectByType<FurnitureEditController>();
        Camera view = furniture != null && furniture.RoomViewCamera != null ? furniture.RoomViewCamera : Camera.main;
        if (character == null || parts == null || parts.Length == 0 || view == null) return false;

        bool any = false;
        Bounds bounds = default;
        foreach (SkinnedMeshRenderer part in parts)
        {
            if (part == null || !part.enabled || !part.gameObject.activeInHierarchy) continue;
            if (!any) { bounds = part.bounds; any = true; }
            else bounds.Encapsulate(part.bounds);
        }
        if (!any)
        {
            parts = null; // the model was switched: look again next time
            return false;
        }

        Vector3 min = bounds.min, max = bounds.max;
        corners[0] = new Vector3(min.x, min.y, min.z);
        corners[1] = new Vector3(max.x, min.y, min.z);
        corners[2] = new Vector3(min.x, max.y, min.z);
        corners[3] = new Vector3(max.x, max.y, min.z);
        corners[4] = new Vector3(min.x, min.y, max.z);
        corners[5] = new Vector3(max.x, min.y, max.z);
        corners[6] = new Vector3(min.x, max.y, max.z);
        corners[7] = new Vector3(max.x, max.y, max.z);
        float left = float.MaxValue, right = float.MinValue, bottom = float.MaxValue, top = float.MinValue;
        foreach (Vector3 corner in corners)
        {
            Vector3 p = view.WorldToScreenPoint(corner);
            if (p.z <= 0f) return false; // behind the camera
            left = Mathf.Min(left, p.x);
            right = Mathf.Max(right, p.x);
            bottom = Mathf.Min(bottom, p.y);
            top = Mathf.Max(top, p.y);
        }
        if (!WallpaperWindowNative.ClientSize(hWnd, out int width, out int height) || Screen.width <= 0 || Screen.height <= 0)
            return false;
        float sx = width / (float)Screen.width, sy = height / (float)Screen.height;
        // Unity's screen origin is the bottom left; the window's client area starts at the top left.
        int x0 = Mathf.Clamp(Mathf.RoundToInt(left * sx), 0, width);
        int x1 = Mathf.Clamp(Mathf.RoundToInt(right * sx), 0, width);
        int y0 = Mathf.Clamp(Mathf.RoundToInt((Screen.height - top) * sy), 0, height);
        int y1 = Mathf.Clamp(Mathf.RoundToInt((Screen.height - bottom) * sy), 0, height);
        if (x1 - x0 < 2 || y1 - y0 < 2) return false; // off the screen
        if (!WallpaperWindowNative.ClientToScreenPoint(hWnd, x0, y0, out int screenX, out int screenY)) return false;
        box = new MascotRect(screenX, screenY, x1 - x0, y1 - y0);
        return true;
    }

    private static bool Same(MascotRect a, MascotRect b) =>
        Math.Abs(a.X - b.X) <= 2 && Math.Abs(a.Y - b.Y) <= 2 && Math.Abs(a.Width - b.Width) <= 2 && Math.Abs(a.Height - b.Height) <= 2;
#endif
}
