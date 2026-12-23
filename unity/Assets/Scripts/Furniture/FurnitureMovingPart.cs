using UnityEngine;

// A part of a furniture model that opens and closes: a hinged leaf or door, a sliding drawer, or a curtain
// that is drawn by scaling it toward its outer edge. The imported pose is "closed"; Open() moves the part
// smoothly to the open pose. The model's origin for the part must be on its hinge or outer edge
// (tools/room-models sets it), because the part rotates and scales around its own transform.
[DisallowMultipleComponent]
public sealed class FurnitureMovingPart : MonoBehaviour
{
    public enum MotionKind
    {
        Hinge,   // rotate around localAxis by amount degrees
        Slide,   // move along localAxis by amount metres
        Gather,  // scale along localAxis (x, y or z) to amount times the size
    }

    [SerializeField] private MotionKind kind = MotionKind.Hinge;
    [SerializeField] private Vector3 localAxis = Vector3.up;
    [SerializeField] private float amount = 90f;
    [SerializeField, Min(0.05f)] private float seconds = 0.8f;
    [SerializeField] private bool startOpen;
    // Parts with the same group open and close together (the two window leaves, the two curtains).
    [SerializeField] private string group = "";

    private Vector3 closedPosition;
    private Quaternion closedRotation;
    private Vector3 closedScale;
    private bool captured;
    private float progress;   // 0 closed .. 1 open
    private float target;

    public MotionKind Kind => kind;
    public string Group => group;
    public bool IsOpen => target > 0.5f;
    public bool IsMoving => !Mathf.Approximately(progress, target);
    public float Progress => progress;

    public void Configure(MotionKind motion, Vector3 axis, float openAmount, float durationSeconds, bool openAtStart, string partGroup)
    {
        kind = motion;
        localAxis = axis;
        amount = openAmount;
        seconds = Mathf.Max(0.05f, durationSeconds);
        startOpen = openAtStart;
        group = partGroup ?? "";
    }

    private void Awake()
    {
        Capture();
        progress = target = startOpen ? 1f : 0f;
        Apply();
    }

    public void Open() => SetOpen(true);
    public void Close() => SetOpen(false);
    public void Toggle() => SetOpen(!IsOpen);

    public void SetOpen(bool open)
    {
        Capture();
        target = open ? 1f : 0f;
        enabled = true;
    }

    // Jump to a pose without the animation (checks, restoring a saved room).
    public void SetOpenImmediate(float openness)
    {
        Capture();
        progress = target = Mathf.Clamp01(openness);
        Apply();
    }

    // Open or close every part of the same group on this furniture (both window leaves, both curtains).
    public void ToggleGroup()
    {
        bool open = !IsOpen;
        Transform root = transform.root;
        foreach (var part in root.GetComponentsInChildren<FurnitureMovingPart>())
            if (part == this || (!string.IsNullOrEmpty(group) && part.group == group)) part.SetOpen(open);
    }

    private void Update()
    {
        if (!IsMoving) { enabled = false; return; }
        progress = Mathf.MoveTowards(progress, target, Time.deltaTime / seconds);
        Apply();
    }

    private void Capture()
    {
        if (captured) return;
        closedPosition = transform.localPosition;
        closedRotation = transform.localRotation;
        closedScale = transform.localScale;
        captured = true;
    }

    private void Apply()
    {
        float t = Mathf.SmoothStep(0f, 1f, progress);
        Vector3 axis = localAxis.sqrMagnitude > 1e-6f ? localAxis.normalized : Vector3.up;
        switch (kind)
        {
            case MotionKind.Hinge:
                transform.localRotation = closedRotation * Quaternion.AngleAxis(amount * t, axis);
                break;
            case MotionKind.Slide:
                transform.localPosition = closedPosition + closedRotation * axis * (amount * t);
                break;
            case MotionKind.Gather:
                Vector3 s = closedScale;
                Vector3 a = new Vector3(Mathf.Abs(axis.x), Mathf.Abs(axis.y), Mathf.Abs(axis.z));
                float f = Mathf.Lerp(1f, amount, t);
                transform.localScale = new Vector3(s.x * (a.x > 0.5f ? f : 1f), s.y * (a.y > 0.5f ? f : 1f), s.z * (a.z > 0.5f ? f : 1f));
                break;
        }
    }
}
