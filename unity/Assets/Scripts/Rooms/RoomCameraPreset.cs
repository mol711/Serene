using Serene.Shared;
using System;
using System.IO;
using UnityEngine;

internal sealed class RoomCameraPreset
{
    private const float LookStep = 5f;
    private const float PitchLimit = 89f;

    [Serializable]
    private sealed class View
    {
        public string name;
        public Vector3 position = new Vector3(float.NaN, float.NaN, float.NaN);
        public Vector3 rotationDegrees = new Vector3(float.NaN, float.NaN, float.NaN);
        public bool orthographic;
        public float fieldOfView;
        public float orthographicSize;
        public float nearClipPlane;
        public float farClipPlane;

        public View Copy() => (View)MemberwiseClone();
    }

    [Serializable]
    private sealed class Settings
    {
        public int version;
        public int selected;
        public View[] views;
        // The scene camera these views were made from. When the scene camera changes (e.g. after a pull),
        // the saved views are out of date and are rebuilt from the scene.
        public View sceneDefault;
    }

    private readonly Camera camera;
    private readonly string path;
    private readonly View[] defaultViews;
    private readonly FurnitureEditHistory editHistory;
    private Settings settings;

    public event Action HistoryRestored;

    public string CurrentName => settings?.views[settings.selected].name ?? "Scene camera";
    public bool CanSwitch => settings != null && settings.views.Length > 1 && camera != null;
    public bool CanEditView => settings != null && camera != null;
    public bool CanResetView => CanEditView && FindDefaultView() != null;

    public string ZoomLabel
    {
        get
        {
            if (!CanEditView) return "Zoom unavailable";
            View view = settings.views[settings.selected];
            return view.orthographic ? $"View size: {view.orthographicSize:G4}" : $"FOV: {view.fieldOfView:0.#}°";
        }
    }

    public RoomCameraPreset(Camera camera, string settingsFile, FurnitureEditHistory editHistory)
    {
        this.camera = camera;
        this.editHistory = editHistory;
        path = Path.Combine(Application.persistentDataPath, settingsFile);
        if (camera == null) return;

        // Capture room defaults before applying any saved adjustments.
        Settings initial = CreateViews(new View
        {
            position = camera.transform.position,
            rotationDegrees = camera.transform.eulerAngles,
            orthographic = camera.orthographic,
            fieldOfView = camera.fieldOfView,
            orthographicSize = camera.orthographicSize,
            nearClipPlane = camera.nearClipPlane,
            farClipPlane = camera.farClipPlane
        });
        defaultViews = initial.views;

        try
        {
            if (!File.Exists(path))
            {
                Write(initial);
                Debug.Log($"カメラ設定を書き出しました: {path}");
                settings = initial;
                return;
            }

            string json = File.ReadAllText(path);
            var loaded = new Settings { selected = -1 };
            JsonUtility.FromJsonOverwrite(json, loaded);
            if (loaded.version == 1)
            {
                var original = new View();
                JsonUtility.FromJsonOverwrite(json, original);
                original.name = "Default";
                if (!IsValid(original)) throw new InvalidDataException("以前のカメラ設定の数値が不正です。");
                loaded = CreateViews(original);
            }

            if (!SameView(loaded.sceneDefault, defaultViews[0]))
            {
                Write(initial);
                Debug.Log($"シーンのカメラが変わったため、カメラ設定を作り直しました: {path}");
                settings = initial;
                return;
            }

            if (loaded.version != 2 || loaded.views == null ||
                loaded.selected < 0 || loaded.selected >= loaded.views.Length ||
                Array.Exists(loaded.views, view => !IsValid(view)))
                throw new InvalidDataException("カメラ設定の形式か数値が不正です。");

            Apply(loaded.views[loaded.selected]);
            settings = loaded;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
        {
            Debug.LogWarning($"カメラ設定を読み込めません。シーンのカメラを使います: {ex.Message}");
        }
    }

    public bool TrySwitch(int direction)
    {
        if (!CanSwitch) return false;

        int index = (settings.selected + settings.views.Length + direction) % settings.views.Length;
        var updated = new Settings { version = 2, selected = index, views = settings.views };
        return TryCommitEdit(updated);
    }

    public bool TryAdjustZoom(bool zoomIn)
    {
        if (!CanEditView) return false;

        View view = settings.views[settings.selected].Copy();
        if (view.orthographic)
        {
            view.orthographicSize = zoomIn ? view.orthographicSize / 1.1f : view.orthographicSize * 1.1f;
        }
        else
        {
            view.fieldOfView = Mathf.Clamp(view.fieldOfView + (zoomIn ? -5f : 5f), 1f, 179f);
        }

        return TrySaveEditedView(view);
    }

    public bool TryAdjustLook(int pitchDirection, int yawDirection)
    {
        if (!CanEditView) return false;

        View view = settings.views[settings.selected].Copy();
        if (pitchDirection != 0)
        {
            float pitch = Mathf.DeltaAngle(0f, view.rotationDegrees.x);
            // Allow existing angles outside the limit to move back without jumping.
            float minPitch = Mathf.Min(pitch, -PitchLimit);
            float maxPitch = Mathf.Max(pitch, PitchLimit);
            float updatedPitch = Mathf.Clamp(pitch + pitchDirection * LookStep, minPitch, maxPitch);
            if (updatedPitch != pitch) view.rotationDegrees.x = updatedPitch;
        }
        if (yawDirection != 0)
        {
            view.rotationDegrees.y = Mathf.Repeat(view.rotationDegrees.y % 360f + yawDirection * LookStep, 360f);
        }

        return TrySaveEditedView(view);
    }

    public bool TryResetView()
    {
        if (!CanEditView) return false;
        View original = FindDefaultView();
        if (original == null) return false;

        View view = settings.views[settings.selected].Copy();
        view.rotationDegrees = original.rotationDegrees;
        view.fieldOfView = original.fieldOfView;
        view.orthographicSize = original.orthographicSize;
        return TrySaveEditedView(view);
    }

    private View FindDefaultView()
    {
        string name = CurrentName;
        return Array.Find(defaultViews, view => view.name == name);
    }

    private bool TrySaveEditedView(View view)
    {
        if (!IsValid(view)) return false;
        int index = settings.selected;
        View current = settings.views[index];
        if (view.rotationDegrees.Equals(current.rotationDegrees) &&
            view.fieldOfView == current.fieldOfView && view.orthographicSize == current.orthographicSize)
            return true;

        View[] views = (View[])settings.views.Clone();
        views[index] = view;
        return TryCommitEdit(new Settings { version = settings.version, selected = index, views = views });
    }

    private bool TryCommitEdit(Settings updated)
    {
        Settings previous = settings;
        if (!TrySaveAndApply(updated)) return false;

        editHistory.RecordTry(() => TryRestore(previous), () => TryRestore(updated));
        return true;
    }

    private bool TryRestore(Settings snapshot)
    {
        if (!TrySaveAndApply(snapshot)) return false;
        HistoryRestored?.Invoke();
        return true;
    }

    private bool TrySaveAndApply(Settings updated)
    {
        try
        {
            Write(updated);
            Apply(updated.views[updated.selected]);
            settings = updated;
            return true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Debug.LogWarning($"カメラ設定を保存できません: {ex.Message}");
            return false;
        }
    }

    private static Settings CreateViews(View original)
    {
        original.name = "Default";
        return new Settings
        {
            version = 2,
            views = new[] { original, Orbit(original, -15f, "Left angle"), Orbit(original, 15f, "Right angle") }
        };
    }

    private static View Orbit(View original, float yaw, string name)
    {
        Quaternion rotation = Quaternion.Euler(original.rotationDegrees);
        Vector3 focus = original.position + rotation * Vector3.forward * 4f;
        Quaternion turn = Quaternion.AngleAxis(yaw, Vector3.up);
        return new View
        {
            name = name,
            position = focus + turn * (original.position - focus),
            rotationDegrees = (turn * rotation).eulerAngles,
            orthographic = original.orthographic,
            fieldOfView = original.fieldOfView,
            orthographicSize = original.orthographicSize,
            nearClipPlane = original.nearClipPlane,
            farClipPlane = original.farClipPlane
        };
    }

    private void Write(Settings data)
    {
        data.sceneDefault = defaultViews[0];
        AtomicFile.WriteText(path, JsonUtility.ToJson(data, true));
    }

    private void Apply(View view)
    {
        Vector3 rotation = view.rotationDegrees;
        camera.transform.SetPositionAndRotation(view.position,
            Quaternion.Euler(rotation.x % 360f, rotation.y % 360f, rotation.z % 360f));
        camera.orthographic = view.orthographic;
        camera.fieldOfView = view.fieldOfView;
        camera.orthographicSize = view.orthographicSize;
        camera.nearClipPlane = view.nearClipPlane;
        camera.farClipPlane = view.farClipPlane;
    }

    private static bool IsValid(View view) =>
        view != null && !string.IsNullOrWhiteSpace(view.name) &&
        IsFinite(view.position) && IsFinite(view.rotationDegrees) &&
        float.IsFinite(view.fieldOfView) && view.fieldOfView >= 1f && view.fieldOfView <= 179f &&
        float.IsFinite(view.orthographicSize) && view.orthographicSize > 0f &&
        float.IsFinite(view.nearClipPlane) && view.nearClipPlane > 0f &&
        float.IsFinite(view.farClipPlane) && view.farClipPlane > view.nearClipPlane;

    private static bool SameView(View saved, View scene) =>
        saved != null && IsFinite(saved.position) && IsFinite(saved.rotationDegrees) &&
        (saved.position - scene.position).sqrMagnitude < 1e-8f &&
        Quaternion.Angle(Quaternion.Euler(saved.rotationDegrees), Quaternion.Euler(scene.rotationDegrees)) < 0.01f &&
        saved.orthographic == scene.orthographic &&
        Mathf.Approximately(saved.fieldOfView, scene.fieldOfView) &&
        Mathf.Approximately(saved.orthographicSize, scene.orthographicSize) &&
        Mathf.Approximately(saved.nearClipPlane, scene.nearClipPlane) &&
        Mathf.Approximately(saved.farClipPlane, scene.farClipPlane);

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
}
