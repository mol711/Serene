using Serene.Desktop;
using Serene.Mascot;

// Mascot mode (character only, transparent topmost window):
// - The desktop passes the same flag the renderer looks for, plus Direct3D 11; the room gets no arguments.
// - Geometry: the window covers the monitor (one pixel short); the character box defaults to the bottom right,
//   resizes around the feet, stays on the monitor, maps to a camera viewport; drag threshold; the saved box file.
// - Speech bubble placement and display time.
// - resident.mascotMode round trip and strings.
static class MascotModeTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("mascot launch flag matches the renderer and asks for Direct3D 11; room has no arguments", Sync(LaunchArguments)),
        ("mascot window defaults to the bottom right and resizes around the feet within limits", Sync(WindowGeometry)),
        ("mascot window covers the monitor; the character box stays inside it, maps to a viewport and detects drags", Sync(WindowVisibility)),
        ("mascot window position file round trips and rejects broken files", Sync(WindowFile)),
        ("mascot bubble goes above the character, below when there is no room, inside the work area", Sync(BubblePlacement)),
        ("mascot bubble display time grows with the text and is capped", Sync(BubbleDuration)),
        ("resident.mascotMode defaults off, round trips and loads its strings", Sync(Settings)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static readonly MascotRect Work = new(0, 0, 1920, 1040);

    static void LaunchArguments()
    {
        Check(RendererLaunchArguments.For(false) is null, "room: no arguments (same as Lively)");
        string mascot = RendererLaunchArguments.For(true);
        string[] parts = mascot.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Check(MascotLaunchOptions.Detect(parts, null), "renderer detects the desktop's flag");
        Check(parts.Contains("-force-d3d11"), "transparent window needs Direct3D 11");
        Check(RendererLaunchArguments.MascotFlag == MascotLaunchOptions.CommandLineFlag, "one flag");
        Check(!MascotLaunchOptions.Detect(new[] { "-serene-mascots", "mascot" }, null), "exact flag only");
        Check(MascotLaunchOptions.Detect(Array.Empty<string>(), "Mascot"), "environment variable, case-insensitive");
        Check(!MascotLaunchOptions.Detect(null, null), "nothing set");
    }

    static void WindowGeometry()
    {
        MascotRect d = MascotWindowLayout.Default(Work);
        Check(d.Height == 468 && d.Width == MascotWindowLayout.WidthFor(468), "45% of the work area height " + d);
        Check(d.Bottom == Work.Bottom && d.Right == Work.Right - MascotWindowLayout.EdgeMargin, "bottom right " + d);

        MascotRect bigger = MascotWindowLayout.ResizeByWheel(d, 120, Work);
        Check(bigger.Height > d.Height && bigger.Bottom == d.Bottom, "wheel up enlarges, feet stay " + bigger);
        Check(Math.Abs(bigger.CenterX - d.CenterX) <= 1, "centered " + bigger);
        MascotRect smaller = MascotWindowLayout.ResizeByWheel(d, -240, Work);
        Check(smaller.Height < d.Height && smaller.Bottom == d.Bottom, "wheel down shrinks " + smaller);

        MascotRect tiny = MascotWindowLayout.Resize(d, 10, Work);
        Check(tiny.Height == MascotWindowLayout.MinHeight, "minimum size " + tiny);
        MascotRect huge = MascotWindowLayout.Resize(d, 5000, Work);
        Check(huge.Height == Work.Height, "at most the work area height " + huge);
        Check(MascotWindowLayout.ResizeByWheel(d, 0, Work).Equals(d), "no wheel, no change");

        var small = new MascotRect(100, 100, MascotWindowLayout.WidthFor(170), 170);
        Check(MascotWindowLayout.ResizeByWheel(small, 1, Work).Height == 171, "a fine wheel step still changes the size");
    }

    static void WindowVisibility()
    {
        var monitorRect = new MascotRect(-1920, 0, 1920, 1080);
        MascotRect window = MascotWindowLayout.WindowFor(monitorRect);
        Check(window.X == -1920 && window.Y == 0 && window.Width == 1920 && window.Height == 1079, "monitor minus one pixel " + window);

        var far = new MascotRect(5000, -3000, 300, 460);
        MascotRect kept = MascotWindowLayout.KeepInside(far, Work);
        Check(kept.Right == Work.Right && kept.Y == Work.Y && kept.Width == 300, "pulled fully inside " + kept);
        var inside = new MascotRect(500, 300, 300, 460);
        Check(MascotWindowLayout.KeepInside(inside, Work).Equals(inside), "inside is unchanged");

        // Box at the bottom left of a window at (100,50) 1000x500: viewport origin is the bottom left.
        var win = new MascotRect(100, 50, 1000, 500);
        MascotWindowLayout.Viewport(new MascotRect(100, 350, 200, 200), win, out float x, out float y, out float w, out float h);
        Check(Math.Abs(x) < 1e-6 && Math.Abs(y) < 1e-6 && Math.Abs(w - 0.2f) < 1e-6 && Math.Abs(h - 0.4f) < 1e-6,
            $"bottom left viewport {x},{y},{w},{h}");
        MascotWindowLayout.Viewport(new MascotRect(600, 50, 500, 250), win, out x, out y, out w, out h);
        Check(Math.Abs(x - 0.5f) < 1e-6 && Math.Abs(y - 0.5f) < 1e-6, $"top right viewport {x},{y}");

        Check(!MascotWindowLayout.IsDrag(2, 3), "small jitter is a click");
        Check(MascotWindowLayout.IsDrag(4, 0) && MascotWindowLayout.IsDrag(-3, -3), "moving is a drag");
    }

    static void WindowFile()
    {
        var rect = new MascotRect(-1200, 300, MascotWindowLayout.WidthFor(500), 500);
        string json = MascotWindowLayout.Serialize(rect);
        Check(MascotWindowLayout.TryParse(json, out MascotRect read) && read.Equals(rect), "round trip " + json);
        Check(!MascotWindowLayout.TryParse("", out _), "empty");
        Check(!MascotWindowLayout.TryParse("{\"x\":1,\"y\":2}", out _), "missing height");
        Check(!MascotWindowLayout.TryParse("{\"x\":1,\"y\":2,\"height\":0}", out _), "zero height");
        Check(!MascotWindowLayout.TryParse("not json", out _), "garbage");

        // Saved on a 4K monitor that is gone: fitted to this one and fully on it.
        var saved = new MascotRect(3000, 0, MascotWindowLayout.WidthFor(2000), 2000);
        MascotRect restored = MascotWindowLayout.Restore(saved, Work);
        Check(restored.Height == Work.Height, "fitted height " + restored);
        Check(restored.Right <= Work.Right && restored.X >= Work.X && restored.Bottom <= Work.Bottom, "on screen " + restored);
    }

    static void BubblePlacement()
    {
        var work = new PixelRect(0, 0, 1920, 1040);
        var mascot = new PixelRect(1500, 560, 312, 480);
        PixelRect above = MascotBubblePlacement.Place(mascot, 300, 120, work);
        Check(above.Bottom <= mascot.Y + (int)Math.Round(mascot.Height * MascotBubblePlacement.HeadOverlapRatio), "above the head " + above);
        Check(above.Right <= work.Right && above.X >= work.X, "inside horizontally " + above);

        var atTop = new PixelRect(800, 0, 312, 480);
        PixelRect below = MascotBubblePlacement.Place(atTop, 300, 120, work);
        Check(below.Y > atTop.Y && below.Bottom <= work.Bottom, "below when no room above " + below);

        var nearRight = new PixelRect(1800, 500, 312, 480);
        PixelRect clamped = MascotBubblePlacement.Place(nearRight, 300, 120, work);
        Check(clamped.Right == work.Right, "clamped to the right edge " + clamped);
    }

    static void BubbleDuration()
    {
        Check(MascotBubblePlacement.DisplayDuration("") == MascotBubblePlacement.MinDuration, "minimum");
        Check(MascotBubblePlacement.DisplayDuration("こんにちは") > MascotBubblePlacement.MinDuration, "grows with text");
        Check(MascotBubblePlacement.DisplayDuration(new string('あ', 1000)) == MascotBubblePlacement.MaxDuration, "capped");
    }

    static void Settings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "serene-mascot-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new SettingsStore(directory);
            Check(!store.LoadResidentSettings().MascotMode, "off by default");
            store.SaveResidentSettings(new ResidentSettings { LaunchRendererOnStart = true, MascotMode = true });
            ResidentSettings loaded = store.LoadResidentSettings();
            Check(loaded.MascotMode && loaded.LaunchRendererOnStart && loaded.CloseToTray, "round trip");
            File.WriteAllText(Path.Combine(directory, "settings.json"),
                "{\"settingsVersion\":2,\"resident\":{\"launchRendererOnStart\":true}}");
            Check(!store.LoadResidentSettings().MascotMode, "older settings.json without the key: off");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        SettingsStrings s = SettingsStrings.LoadDefault();
        Check(s.ResidentMascotMode == SettingsStrings.Default.ResidentMascotMode && s.ResidentMascotMode.Length > 0, "label in JSON");
        Check(s.ResidentMascotModeHint == SettingsStrings.Default.ResidentMascotModeHint && s.ResidentMascotModeHint.Length > 0, "hint in JSON");
    }
}
