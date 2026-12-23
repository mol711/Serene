using Serene.Mascot;

// 2026-12-15: a full-screen app on the mascot's monitor hides the mascot as before; on another monitor (a game there)
// the mascot stays and turns toward it (MascotWindowLayout.ClassifyFullScreen, SideOf).
static class MascotGameTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("mascot game: full-screen on the mascot's monitor hides, on another monitor plays along, maximized does not count", Sync(Classify)),
        ("mascot game: the character looks left, right, up or down toward the game", Sync(Side)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static readonly MascotRect Left = new(-1920, 0, 1920, 1080);
    static readonly MascotRect Main = new(0, 0, 2560, 1440);
    static readonly MascotRect Above = new(0, -1080, 1920, 1080);

    static void Classify()
    {
        var monitors = new List<MascotRect> { Main, Left };

        Check(MascotWindowLayout.ClassifyFullScreen(Main, false, Main, monitors, out int i) == FullScreenPlace.MascotMonitor && i == -1,
            "a window covering the mascot's monitor hides the mascot");
        Check(MascotWindowLayout.ClassifyFullScreen(new MascotRect(-1928, -8, 1936, 1096), false, Main, monitors, out i) == FullScreenPlace.OtherMonitor && i == 1,
            "a window covering the other monitor (with the usual 8 px overhang) is a game there");
        Check(MascotWindowLayout.ClassifyFullScreen(new MascotRect(-1920, 0, 1920, 1040), false, Main, monitors, out i) == FullScreenPlace.None,
            "a maximized window (taskbar uncovered) is not full-screen");
        Check(MascotWindowLayout.ClassifyFullScreen(null, false, Main, monitors, out i) == FullScreenPlace.None,
            "the desktop in front: nothing");
        Check(MascotWindowLayout.ClassifyFullScreen(null, true, Main, monitors, out i) == FullScreenPlace.MascotMonitor,
            "Windows says full-screen but no window shows where: hide as before");
        Check(MascotWindowLayout.ClassifyFullScreen(new MascotRect(-1920, 0, 1920, 1080), true, Main, monitors, out i) == FullScreenPlace.OtherMonitor && i == 1,
            "Windows says full-screen and the window covers the other monitor: a game there");
        Check(MascotWindowLayout.ClassifyFullScreen(new MascotRect(-1920, 0, 4480, 1440), false, Main, monitors, out i) == FullScreenPlace.MascotMonitor,
            "a window over both monitors covers the mascot's monitor: hide");
        Check(MascotWindowLayout.ClassifyFullScreen(Left, false, Main, new List<MascotRect> { Main }, out i) == FullScreenPlace.None,
            "a monitor not in the list does not count");
    }

    static void Side()
    {
        static (int, int) Dir(MascotRect game, MascotRect mascot)
        {
            MascotWindowLayout.DirectionOf(game, mascot, out int x, out int y);
            return (x, y);
        }
        Check(Dir(Left, Main) == (-1, 0), "a monitor on the left: turn left");
        Check(Dir(Main, Left) == (1, 0), "a monitor on the right: turn right");
        Check(Dir(Above, Main) == (0, 1), "a monitor stacked above: look up");
        Check(Dir(Main, Above) == (0, -1), "a monitor stacked below: look down");
        Check(Dir(new MascotRect(0, -1080, 1920, 1080), new MascotRect(0, 0, 1920, 1200)) == (0, 1), "this PC's layout (second monitor above): look up");
        Check(Dir(new MascotRect(2000, -1080, 1920, 1080), Main) == (1, 0), "above but mostly to the right: turn right");
    }
}
