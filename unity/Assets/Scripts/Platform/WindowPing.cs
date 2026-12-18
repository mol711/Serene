using System;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

// Keeps Windows from judging the player "not responding" while it runs normally (the mascot window).
//
// As the mascot window (transparent, topmost, never activated) the Unity player keeps drawing and handles messages,
// yet Windows marks the window hung within seconds and keeps it so: it puts a frozen copy over it (the "ghost", the
// character looks stopped) and, on a click, offers to end it (exit code 0xCFFFFFFF; Serene then restarts the 3D).
// Measured 2026-12-14 (6000.6.12f1, mascot alone): hung 167 of 177 checks. Reading the queue from the main thread
// once a frame (PeekMessage, with or without removing input) did not change it; a message sent from another thread
// clears it. So a background thread sends WM_NULL to the window once a second: hung 0 of 118 checks.
//
// A real hang still shows: a main thread that stopped does not answer the sent message, so Windows' detection,
// the ghost and the watchdog work as before.
//
// SERENE_WINDOW_PING=0 turns it off. SERENE_WINDOW_PING_LOG=1 logs every 10 s how often Windows saw the window hung.
public sealed class WindowPing : MonoBehaviour
{
    public const string EnableVariable = "SERENE_WINDOW_PING";
    public const string LogVariable = "SERENE_WINDOW_PING_LOG";
    public const int PingIntervalMs = 1000;
    public const uint PingTimeoutMs = 2000;
    private const float LogIntervalSeconds = 10f;
    private const float FindIntervalSeconds = 0.5f;

    public static bool IsEnabled(string value) => (value ?? "").Trim() != "0";

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private const uint WM_NULL = 0x0000;
    private const uint SMTO_NORMAL = 0x0000;

    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr w, IntPtr l, uint flags, uint timeoutMs, out IntPtr result);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);

    private static Thread pinger;
    private static long target;
    private static volatile bool stopping;

    private bool log;
    private float nextFind;
    private float nextLog;
    private int frames, hungFrames;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (!IsEnabled(Environment.GetEnvironmentVariable(EnableVariable)))
        {
            Debug.Log("[WindowPing] off (" + EnableVariable + "=0)");
            return;
        }
        var host = new GameObject(nameof(WindowPing)) { hideFlags = HideFlags.HideAndDontSave };
        DontDestroyOnLoad(host);
        host.AddComponent<WindowPing>();
        Application.quitting += () => stopping = true;
    }

    private void Awake()
    {
        log = Environment.GetEnvironmentVariable(LogVariable) == "1";
        nextLog = Time.realtimeSinceStartup + LogIntervalSeconds;
    }

    // The player window can appear a few frames after the first scene loads, and it is looked up again if it changes.
    private void Update()
    {
        float now = Time.realtimeSinceStartup;
        IntPtr hWnd = new IntPtr(Interlocked.Read(ref target));
        if (hWnd != IntPtr.Zero && !IsWindow(hWnd))
        {
            Interlocked.Exchange(ref target, 0);
            hWnd = IntPtr.Zero;
        }
        if (hWnd == IntPtr.Zero && now >= nextFind)
        {
            nextFind = now + FindIntervalSeconds;
            hWnd = MascotWindowNative.FindOwnWindow();
            if (hWnd != IntPtr.Zero) StartPinging(hWnd);
        }
        if (log && hWnd != IntPtr.Zero) Measure(hWnd, now);
    }

    private static void StartPinging(IntPtr hWnd)
    {
        Interlocked.Exchange(ref target, hWnd.ToInt64());
        if (pinger != null) return;
        pinger = new Thread(Ping) { IsBackground = true, Name = "Serene window ping" };
        pinger.Start();
        Debug.Log($"[WindowPing] sending WM_NULL to the player window every {PingIntervalMs} ms");
    }

    private static void Ping()
    {
        while (!stopping)
        {
            Thread.Sleep(PingIntervalMs);
            if (stopping) break;
            IntPtr hWnd = new IntPtr(Interlocked.Read(ref target));
            if (hWnd != IntPtr.Zero) SendMessageTimeoutW(hWnd, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_NORMAL, PingTimeoutMs, out _);
        }
    }

    private void Measure(IntPtr hWnd, float now)
    {
        frames++;
        if (IsHungAppWindow(hWnd)) hungFrames++;
        if (now < nextLog) return;
        Debug.Log($"[WindowPing] hung by Windows {hungFrames}/{frames} frames (display {DisplayModeController.ShownMode})");
        frames = hungFrames = 0;
        nextLog = now + LogIntervalSeconds;
    }

    private void OnDestroy() => stopping = true;
#endif
}
