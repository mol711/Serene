using System;
using UnityEngine;

// A wall clock that runs: the hands show the computer's local time and the pendulum swings. The hands and the
// pendulum must have their origin on their axis (tools/room-models does this). The hands are modelled at
// 12 o'clock and turn around the dial's normal; the pendulum hangs straight down and swings in the dial plane.
[DisallowMultipleComponent]
public sealed class FurnitureClock : MonoBehaviour
{
    [SerializeField] private Transform hourHand;
    [SerializeField] private Transform minuteHand;
    [SerializeField] private Transform pendulum;
    // Local axis of the dial's normal, pointing out of the face toward the viewer (the model's front is -Z).
    [SerializeField] private Vector3 dialNormal = Vector3.back;
    [SerializeField, Range(0f, 30f)] private float swingDegrees = 7f;
    // 2 pi sqrt(L / g) for the 26 cm pendulum is about 1.0 s.
    [SerializeField, Min(0.1f)] private float swingPeriod = 1.0f;

    private Quaternion hourRest, minuteRest, pendulumRest;
    private bool captured;

    public void Configure(Transform hour, Transform minute, Transform swing)
    {
        hourHand = hour;
        minuteHand = minute;
        pendulum = swing;
    }

    private void Awake() => Capture();

    private void Capture()
    {
        if (captured) return;
        if (hourHand != null) hourRest = hourHand.localRotation;
        if (minuteHand != null) minuteRest = minuteHand.localRotation;
        if (pendulum != null) pendulumRest = pendulum.localRotation;
        captured = true;
    }

    private void Update() => ShowTime(DateTime.Now, Time.time);

    // Sets the hands to `time` and the pendulum to its angle at `seconds` (also used by the checks).
    public void ShowTime(DateTime time, float seconds)
    {
        Capture();
        Vector3 axis = dialNormal.sqrMagnitude > 1e-6f ? dialNormal.normalized : Vector3.back;
        float minutes = time.Minute + time.Second / 60f;
        float hours = (time.Hour % 12) + minutes / 60f;
        // Clockwise as seen from the front: around the normal that points at the viewer.
        if (hourHand != null) hourHand.localRotation = hourRest * Quaternion.AngleAxis(hours * 30f, axis);
        if (minuteHand != null) minuteHand.localRotation = minuteRest * Quaternion.AngleAxis(minutes * 6f, axis);
        if (pendulum != null)
        {
            float angle = swingDegrees * Mathf.Sin(seconds * 2f * Mathf.PI / swingPeriod);
            pendulum.localRotation = pendulumRest * Quaternion.AngleAxis(angle, axis);
        }
    }
}
