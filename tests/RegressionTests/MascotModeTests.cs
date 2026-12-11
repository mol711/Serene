using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Desktop;
using Serene.Mascot;
using Serene.Shared.Contract;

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
        ("mascot hides for a full-screen app and moves to the next monitor in reading order, keeping its place", Sync(FullScreenAndMonitors)),
        ("move_display intent: in the AI schema and prompt, allowed, and sent to the renderer as mascot.move_display", Sync(MoveDisplayIntent)),
        ("mascot sits on the nearest uncovered window top or the taskbar, and dozes only after the idle time", Sync(SeatAndSleep)),
        ("mascot box may hang below the screen, its width follows the drawing, and the Ctrl + drag offset is saved", Sync(BoxFollowsDrawing)),
        ("UI stall detector reports a 5 s silence once and the recovery once", Sync(UiStall)),
        ("sitting needs the hips inside the box; swaying parts widen the box fully and raise it partly", Sync(SeatAndSwing)),
        ("mascot framing zooms from full body to face with Ctrl + wheel, evenly and within limits", Sync(Framing)),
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

    static void FullScreenAndMonitors()
    {
        var monitor = new MascotRect(0, 0, 1920, 1080);
        Check(MascotWindowLayout.CoversMonitor(new MascotRect(0, 0, 1920, 1080), monitor), "full screen");
        Check(MascotWindowLayout.CoversMonitor(new MascotRect(-8, -8, 1936, 1096), monitor), "borderless with overhang");
        Check(!MascotWindowLayout.CoversMonitor(new MascotRect(0, 0, 1920, 1040), monitor), "maximized leaves the taskbar");
        Check(!MascotWindowLayout.CoversMonitor(new MascotRect(1920, 0, 1920, 1080), monitor), "full screen on another monitor");

        var left = new MascotRect(-1920, 0, 1920, 1080);
        var main = new MascotRect(0, 0, 2560, 1440);
        var right = new MascotRect(2560, 200, 1920, 1080);
        var monitors = new[] { main, right, left };
        Check(MascotWindowLayout.NextMonitor(monitors, 100, 100) == 1, "main -> right");
        Check(MascotWindowLayout.NextMonitor(monitors, 3000, 500) == 2, "right wraps to the leftmost");
        Check(MascotWindowLayout.NextMonitor(monitors, -500, 500) == 0, "left -> main");
        Check(MascotWindowLayout.NextMonitor(new[] { main }, 100, 100) == -1, "one monitor: nowhere to go");

        var fromArea = new MascotRect(0, 0, 2560, 1400);
        var toArea = new MascotRect(2560, 200, 1920, 1040);
        MascotRect box = MascotWindowLayout.Default(fromArea);
        MascotRect moved = MascotWindowLayout.MoveToArea(box, fromArea, toArea);
        Check(toArea.Right - moved.Right <= MascotWindowLayout.EdgeMargin, "still at the right " + moved);
        Check(moved.Bottom == toArea.Bottom, "still at the bottom " + moved);
        Check(moved.Height <= toArea.Height && moved.X >= toArea.X, "inside the new work area " + moved);
    }

    static void MoveDisplayIntent()
    {
        Check(IntentNames.IsKnown(IntentNames.MoveDisplay) && CommandVerbs.IsKnown(CommandVerbs.MascotMoveDisplay), "vocabulary");
        JObject schema = DialogueOutputSchema.CreateSchema();
        var names = ((JArray)schema["properties"]!["intent"]!["properties"]!["name"]!["enum"]!).Select(t => (string)t!).ToList();
        Check(names.Contains(IntentNames.MoveDisplay), "schema enum");
        string prompt = LlmDialogueResponder.BuildSystemPrompt("mogana", new PersonaDocument { Name = "もがな" }, null);
        Check(prompt.Contains("move_display", StringComparison.Ordinal), "prompt explains it");

        long now = 10_000;
        var pm = new PermissionManager(() => now, () => true);
        var decision = pm.Evaluate(new ActionIntentPayload
        {
            DecisionId = "m-1",
            ExpiresAt = 20_000,
            Intent = new ActionIntent { Name = IntentNames.MoveDisplay }
        }, new StatePayload());
        Check(decision.Outcome == PermissionOutcome.Allowed, "allowed, even while furniture editing is reported");

        TranslatedCommand command = CommandTranslator.Translate(new ActionIntent { Name = IntentNames.MoveDisplay });
        Check(command.Verb == CommandVerbs.MascotMoveDisplay, "verb " + command.Verb);
    }

    static void SeatAndSleep()
    {
        var monitor = new MascotRect(0, 0, 1920, 1080);
        var work = new MascotRect(0, 0, 1920, 1032); // taskbar 48 px at the bottom
        var editor = new MascotRect(200, 400, 1000, 500);
        var browser = new MascotRect(100, 300, 600, 500); // above the editor in the z-order, covers its left part
        var maximized = new MascotRect(0, 0, 1920, 1032);
        var windows = new[] { browser, editor };

        int seat = MascotWindowLayout.FindSeatEdge(900, 410, windows, monitor, work, out int y);
        Check(seat == 1 && y == 400, $"editor top edge where it is visible {seat} {y}");
        seat = MascotWindowLayout.FindSeatEdge(400, 410, windows, monitor, work, out _);
        Check(seat == MascotWindowLayout.NoSeat, "editor top hidden under the browser: no seat " + seat);
        seat = MascotWindowLayout.FindSeatEdge(400, 290, windows, monitor, work, out y);
        Check(seat == 0 && y == 300, "browser top " + seat);
        seat = MascotWindowLayout.FindSeatEdge(1500, 1020, windows, monitor, work, out y);
        Check(seat == MascotWindowLayout.TaskbarSeat && y == 1032, "taskbar " + seat);
        seat = MascotWindowLayout.FindSeatEdge(1500, 700, windows, monitor, work, out _);
        Check(seat == MascotWindowLayout.NoSeat, "nothing near: keep standing");
        seat = MascotWindowLayout.FindSeatEdge(900, 10, new[] { maximized }, monitor, work, out _);
        Check(seat == MascotWindowLayout.NoSeat, "a maximized window's top is the screen top: no seat");
        seat = MascotWindowLayout.FindSeatEdge(900, 1020, null, monitor, monitor, out _);
        Check(seat == MascotWindowLayout.NoSeat, "taskbar hidden or on the side: no taskbar seat");

        Check(!MascotWindowLayout.ShouldSleep(299, 300, false), "not yet");
        Check(MascotWindowLayout.ShouldSleep(300, 300, false), "after the idle time");
        Check(!MascotWindowLayout.ShouldSleep(900, 300, true), "not while held");
        Check(!MascotWindowLayout.ShouldSleep(900, 0, false), "0 turns it off");
    }

    static void BoxFollowsDrawing()
    {
        var area = new MascotRect(0, 0, 1920, 1199);
        var low = MascotWindowLayout.KeepMostlyInside(new MascotRect(800, 1000, 300, 400), area);
        Check(low.Y == 1000, "legs may hang below the screen " + low);
        var tooLow = MascotWindowLayout.KeepMostlyInside(new MascotRect(800, 1150, 300, 400), area);
        Check(tooLow.Bottom - area.Bottom <= 300 && area.Bottom - tooLow.Y == 100, "a quarter stays on the screen " + tooLow);
        var high = MascotWindowLayout.KeepMostlyInside(new MascotRect(800, -50, 300, 400), area);
        Check(high.Y == 0, "never above the top " + high);
        var side = MascotWindowLayout.KeepMostlyInside(new MascotRect(-400, 100, 300, 400), area);
        Check(side.X == -150, "half may go past the side " + side);

        Check(MascotWindowLayout.WidthForAspect(400, 0.45) == 180, "width from the aspect");
        Check(MascotWindowLayout.WidthForAspect(400, 0.01) == 120 && MascotWindowLayout.WidthForAspect(400, 9) == 560, "aspect limits");
        var wider = MascotWindowLayout.WithWidth(new MascotRect(100, 50, 200, 400), 300);
        Check(wider.CenterX == 200 && wider.Width == 300 && wider.Y == 50, "around the center " + wider);
        Check(MascotWindowLayout.FollowWidth(200, 260, 0.016) == 260, "grows at once");
        double shrink = MascotWindowLayout.FollowWidth(260, 200, 0.016);
        Check(shrink < 260 && shrink > 250, "shrinks slowly " + shrink);

        string json = MascotWindowLayout.Serialize(new MascotRect(1, 2, 100, 300), 30, -120, -450);
        MascotWindowLayout.ParsePan(json, out int px, out int py);
        Check(px == -120 && py == -450 && MascotWindowLayout.ParseZoom(json) == 30, "pan round trips " + json);
        MascotWindowLayout.ParsePan("{\"x\":1}", out px, out py);
        Check(px == 0 && py == 0, "no pan in old files");
    }

    static void Framing()
    {
        Check(MascotWindowLayout.ZoomByWheel(0, 120) == MascotWindowLayout.ZoomStep, "one notch up is one step closer");
        Check(MascotWindowLayout.ZoomByWheel(0, -120) == 0, "not farther than full body");
        Check(MascotWindowLayout.ZoomByWheel(95, 240) == MascotWindowLayout.MaxZoom, "not closer than the face");

        var rect = new MascotRect(10, 20, MascotWindowLayout.WidthFor(400), 400);
        string json = MascotWindowLayout.Serialize(rect, 40);
        Check(MascotWindowLayout.ParseZoom(json) == 40 && MascotWindowLayout.TryParse(json, out MascotRect read) && read.Equals(rect),
            "zoom round trips with the box " + json);
        Check(MascotWindowLayout.ParseZoom("{\"version\":1,\"x\":1,\"y\":2,\"height\":300}") == 0, "old files are full body");
        Check(MascotWindowLayout.ParseZoom("{\"zoom\":900}") == MascotWindowLayout.MaxZoom, "clamped");

        Check(Math.Abs(MascotWindowLayout.FramedHeight(1.6, 0.4, 0) - 1.6) < 1e-9, "0 = full body");
        Check(Math.Abs(MascotWindowLayout.FramedHeight(1.6, 0.4, 100) - 0.4) < 1e-9, "100 = face");
        // Even steps: every notch scales the framed height by the same ratio.
        double r1 = MascotWindowLayout.FramedHeight(1.6, 0.4, 10) / MascotWindowLayout.FramedHeight(1.6, 0.4, 0);
        double r2 = MascotWindowLayout.FramedHeight(1.6, 0.4, 100) / MascotWindowLayout.FramedHeight(1.6, 0.4, 90);
        Check(Math.Abs(r1 - r2) < 1e-9, $"same ratio per step {r1} {r2}");
        Check(MascotWindowLayout.FramedHeight(1.6, 2.0, 50) == 1.6, "a face taller than the body is ignored");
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

    static void UiStall()
    {
        var d = new UiStallDetector(5000);
        Check(d.Observe(1000, 2000) is null, "1 s of silence is not a stall");
        string? stalled = d.Observe(1000, 6500);
        Check(stalled is not null && stalled.Contains("5500 ms") && d.IsStalled, "5.5 s of silence is a stall");
        Check(d.Observe(1000, 9000) is null, "a stall is reported once");
        string? back = d.Observe(9500, 9600);
        Check(back is not null && back.Contains("8500 ms") && !d.IsStalled, "recovery reports how long the UI was silent");
        Check(d.Observe(10500, 10600) is null, "no line while responding");
    }

    static void SeatAndSwing()
    {
        Check(MascotWindowLayout.HipsVisible(0.6f), "hips in the box: may sit");
        Check(!MascotWindowLayout.HipsVisible(1.4f), "zoomed in, hips below the box: no sitting");
        Check(!MascotWindowLayout.HipsVisible(-0.1f), "hips above the box: no sitting");
        Check(Math.Abs(MascotWindowLayout.SwingSide(-0.1f, 0.4f) - 0.5f) < 1e-5, "a chain may swing its whole length to the side");
        Check(Math.Abs(MascotWindowLayout.SwingTop(1.4f, 0.4f) - (1.4f + 0.4f * MascotWindowLayout.SwingUpShare)) < 1e-5, "upward only part of the length");
        Check(MascotWindowLayout.SwingTop(1.4f, 0.4f) - 1.4f < MascotWindowLayout.SwingSide(0f, 0.4f), "the box grows less upward than sideways");
        Check(MascotWindowLayout.SwingInFrame(1.4f, 0.3f, 1.0f, 1.6f), "a ribbon at the head is in a bust framing");
        Check(!MascotWindowLayout.SwingInFrame(0.5f, 0.2f, 1.0f, 1.6f), "a skirt chain below the framing does not widen it");
    }
}
