using System;
using System.Collections.Generic;
using Serene.Display;
using Serene.Shared.Contract;
using UnityEngine;
#if UNITY_EDITOR
using UnityEngine.InputSystem;
#endif

// Clicks on things in the room while it is the wallpaper (room.touched, contract version 1.11): the wall clock and the
// papers on the desk. Serene decides what they do (the timers, the text editor).
// The wallpaper never becomes the foreground window, so Unity's own input does not see the mouse there: like the
// mascot, this reads the button and the cursor from Windows, and only counts a click when the room itself is under
// the cursor (no app window, and none of Serene's icons, in front). In the Editor, a click in the Game view outside
// furniture editing counts, so the reaction can be tried in Play.
[DisallowMultipleComponent]
public sealed class WallpaperTouch : MonoBehaviour
{
    // Name of the papers' node in the desk model (Assets/3Dmodels/Team/Room/RoomDesk.glb).
    public const string PapersNodeName = "Papers";
    // Bounds of the flat papers are grown by this much on every side (metres), so a click on their edge counts.
    private const float PapersPadding = 0.02f;
    private const float RayLength = 100f;

    // The target (TouchTargets) of each click. RuntimePipeClient sends it to Serene.
    public static event Action<string> Touched;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatic() => Touched = null;

    private bool pressing;
    private float pressTime;
    private Vector2 pressPosition;
    private string lastTarget;
    private float lastTouchTime = -100f;
    private FurnitureEditController furniture;
    private readonly List<WallpaperTouchRules.Candidate> candidates = new List<WallpaperTouchRules.Candidate>();
    private readonly List<Transform> candidateRoots = new List<Transform>();

    private void Update()
    {
        if (!TryReadPointer(out bool down, out Vector2 position, out bool overRoom))
        {
            pressing = false;
            return;
        }
        if (down && !pressing)
        {
            // A press that starts on another window (or on Serene's icons) is not ours, even if it ends on the room.
            if (!overRoom) return;
            pressing = true;
            pressTime = Time.unscaledTime;
            pressPosition = position;
            return;
        }
        if (down || !pressing) return;
        pressing = false;
        if (!overRoom) return;
        Vector2 moved = position - pressPosition;
        if (!WallpaperTouchRules.IsClick(Time.unscaledTime - pressTime, Mathf.RoundToInt(moved.x), Mathf.RoundToInt(moved.y)))
            return;
        string target = Pick(position);
        if (target == null) return;
        if (target == lastTarget && Time.unscaledTime - lastTouchTime < WallpaperTouchRules.RepeatGuardSeconds) return;
        lastTarget = target;
        lastTouchTime = Time.unscaledTime;
        Debug.Log($"[Touch] {target}");
        Touched?.Invoke(target);
    }

    // position: in Unity's screen coordinates (origin bottom left) of the room camera.
    private bool TryReadPointer(out bool down, out Vector2 position, out bool overRoom)
    {
        down = overRoom = false;
        position = default;
        if (DisplayModeController.Switching) return false;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        IntPtr hWnd = DisplayModeController.PlayerWindow;
        if (DisplayModeController.ShownMode != DisplayMode.Wallpaper || hWnd == IntPtr.Zero) return false;
        down = WallpaperWindowNative.IsLeftButtonDown();
        overRoom = WallpaperWindowNative.CursorOver(hWnd, out int screenX, out int screenY);
        if (!WallpaperWindowNative.ScreenToClientPoint(hWnd, screenX, screenY, out int x, out int y, out int width, out int height))
            return false;
        position = new Vector2(x * (float)Screen.width / width, Screen.height - y * (float)Screen.height / height);
        return true;
#elif UNITY_EDITOR
        if (DisplayModeController.ShownMode != DisplayMode.Room || Mouse.current == null) return false;
        if (Furniture() != null && furniture.IsEditMode) return false;
        down = Mouse.current.leftButton.isPressed;
        position = Mouse.current.position.ReadValue();
        overRoom = position.x >= 0 && position.y >= 0 && position.x < Screen.width && position.y < Screen.height;
        return true;
#else
        return false;
#endif
    }

    private FurnitureEditController Furniture()
    {
        if (furniture == null) furniture = FindAnyObjectByType<FurnitureEditController>();
        return furniture;
    }

    private string Pick(Vector2 position)
    {
        Camera view = Furniture() != null && furniture.RoomViewCamera != null ? furniture.RoomViewCamera : Camera.main;
        if (view == null || !view.isActiveAndEnabled) return null;
        Ray ray = view.ScreenPointToRay(position);
        candidates.Clear();
        candidateRoots.Clear();

        foreach (FurnitureClock clock in FindObjectsByType<FurnitureClock>())
        {
            if (!clock.isActiveAndEnabled) continue;
            EditableFurniture owner = clock.GetComponentInParent<EditableFurniture>();
            Transform root = owner != null ? owner.transform : clock.transform;
            AddCandidate(TouchTargets.Clock, root, root, ray, 0f);
        }
        foreach (EditableFurniture item in FindObjectsByType<EditableFurniture>())
        {
            if (!item.isActiveAndEnabled) continue;
            Transform papers = FindDeep(item.transform, PapersNodeName);
            if (papers != null) AddCandidate(TouchTargets.DeskPapers, papers, item.transform, ray, PapersPadding);
        }
        if (candidates.Count == 0) return null;

        float? firstHit = null;
        string firstHitTarget = null;
        if (Physics.Raycast(ray, out RaycastHit hit, RayLength, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            firstHit = hit.distance;
            // A collider of the target's own furniture (the desk under the papers) does not hide it.
            for (int i = 0; i < candidates.Count; i++)
                if (hit.collider.transform.IsChildOf(candidateRoots[i]))
                {
                    firstHitTarget = candidates[i].Target;
                    break;
                }
        }
        return WallpaperTouchRules.Pick(candidates, firstHit, firstHitTarget);
    }

    private void AddCandidate(string target, Transform shape, Transform owner, Ray ray, float padding)
    {
        bool any = false;
        Bounds bounds = default;
        foreach (Renderer part in shape.GetComponentsInChildren<Renderer>())
        {
            if (!part.enabled || !part.gameObject.activeInHierarchy) continue;
            if (!any) { bounds = part.bounds; any = true; }
            else bounds.Encapsulate(part.bounds);
        }
        if (!any) return;
        if (padding > 0f) bounds.Expand(padding * 2f);
        if (!bounds.IntersectRay(ray, out float distance)) return;
        candidates.Add(new WallpaperTouchRules.Candidate(target, distance));
        candidateRoots.Add(owner);
    }

    private static Transform FindDeep(Transform parent, string name)
    {
        foreach (Transform child in parent)
        {
            if (child.name == name) return child;
            Transform found = FindDeep(child, name);
            if (found != null) return found;
        }
        return null;
    }
}
