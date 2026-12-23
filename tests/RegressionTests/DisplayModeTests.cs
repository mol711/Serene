#nullable enable
using Newtonsoft.Json.Linq;
using Serene.Desktop;
using Serene.Display;
using Serene.Mascot;
using Serene.Shared.Contract;

// Display modes (2026-12-14, Lively removed): room, wallpaper (above the desktop icons) and mascot in one renderer.
// - Launch arguments: the desktop passes the flags the renderer reads, always with Direct3D 11.
// - Hybrid rule: a window over the wallpaper turns the character into the mascot (when allowed), with a debounce.
// - resident.displayMode / autoMascot round trip, the old mascotMode key, strings.
// - display.set and room.displayMode / stillImagePath in the contract (1.4).
// - The user's wallpaper is kept in a restore file before the first change and put back once.
static class DisplayModeTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("display launch flags match the renderer, always Direct3D 11, older renderers are restarted", Sync(LaunchArguments)),
        ("hybrid: a window over the wallpaper makes the mascot only when allowed; chosen modes stay", Sync(EffectiveMode)),
        ("pastel mosaic covers both directions, reverses and bypasses room mode", Sync(Mosaic)),
        ("window cover is debounced: quick to leave the wallpaper, slower to come back", Sync(Debounce)),
        ("only a real part of a window on the wallpaper monitor counts as covering it", Sync(CoverGeometry)),
        ("resident.displayMode and autoMascot round trip; old mascotMode is read; strings load", Sync(Settings)),
        ("display.set and room.displayMode / stillImagePath round trip in contract 1.4", Sync(Contract)),
        ("the user's wallpaper is saved before the first change and restored once", Sync(WallpaperRestore)),
        ("wallpaper monitor: the saved point round trips, bad text falls back; room.wallpaperMonitor in contract 1.10", Sync(WallpaperMonitor)),
    };

    static void WallpaperMonitor()
    {
        string text = DisplayModePolicy.FormatMonitorPoint(-1920, 540);
        Check(text == "-1920 540", text);
        Check(DisplayModePolicy.TryParseMonitorPoint(text + "\n", out int x, out int y) && x == -1920 && y == 540, "round trip");
        Check(!DisplayModePolicy.TryParseMonitorPoint(null, out _, out _), "missing file");
        Check(!DisplayModePolicy.TryParseMonitorPoint("1920", out _, out _), "one number");
        Check(!DisplayModePolicy.TryParseMonitorPoint("a b", out _, out _), "not numbers");

        var room = new RoomState { DisplayMode = DisplayModes.Wallpaper, WallpaperMonitor = new ScreenRect { X = -1920, Y = 0, Width = 1920, Height = 1080 } };
        string json = Newtonsoft.Json.JsonConvert.SerializeObject(room, ContractJson.Settings);
        Check(json.Contains("\"wallpaperMonitor\":{\"x\":-1920", StringComparison.Ordinal), json);
        RoomState back = Newtonsoft.Json.JsonConvert.DeserializeObject<RoomState>(json, ContractJson.Settings)!;
        Check(back.WallpaperMonitor!.X == -1920 && back.WallpaperMonitor.Width == 1920, "read back");
        Check(Newtonsoft.Json.JsonConvert.DeserializeObject<RoomState>("{\"displayMode\":\"mascot\"}", ContractJson.Settings)!.WallpaperMonitor is null, "absent before 1.10");
    }

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void LaunchArguments()
    {
        foreach ((string mode, DisplayMode expected) in new[] {
            (DisplayModes.Room, DisplayMode.Room), (DisplayModes.Wallpaper, DisplayMode.Wallpaper), (DisplayModes.Mascot, DisplayMode.Mascot) })
        {
            string[] parts = RendererLaunchArguments.For(mode, autoMascot: false).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Check(DisplayLaunchOptions.DetectMode(parts, null) == expected, "renderer reads the mode " + mode);
            Check(!DisplayLaunchOptions.DetectAutoMascot(parts), "auto off is passed");
            Check(parts.Contains("-force-d3d11"), "every mode can become the mascot: Direct3D 11 " + mode);
            Check(RendererLaunchArguments.CanSwitchAtRuntime(string.Join(' ', parts)), "own command line can switch");
        }
        string[] auto = RendererLaunchArguments.For(DisplayModes.Wallpaper, autoMascot: true).Split(' ');
        Check(DisplayLaunchOptions.DetectAutoMascot(auto), "auto on is passed");
        Check(DisplayLaunchOptions.DetectAutoMascot(Array.Empty<string>()), "auto is on without the flag");
        Check(RendererLaunchArguments.For("broken", true).Contains(" room "), "unknown setting starts as room");
        Check(DisplayLaunchOptions.DetectMode(new[] { "-serene-mascot" }, null) == DisplayMode.Mascot, "legacy flag");
        Check(DisplayLaunchOptions.DetectMode(Array.Empty<string>(), "Wallpaper") == DisplayMode.Wallpaper, "environment, any case");
        Check(DisplayLaunchOptions.DetectMode(new[] { "-serene-display", "nonsense" }, null) == DisplayMode.Room, "bad value: room");
        Check(DisplayLaunchOptions.DetectMode(null!, null!) == DisplayMode.Room, "nothing set: room");
        Check(!RendererLaunchArguments.CanSwitchAtRuntime("\"C:\\x\\Serene.exe\" -serene-mascot -force-d3d11 -popupwindow"),
            "a renderer from an older Serene is restarted");
        Check(!RendererLaunchArguments.CanSwitchAtRuntime(null), "unknown command line is restarted");
        Check(!RendererLaunchArguments.CanSwitchAtRuntime("Serene.exe -serene-display room"), "without Direct3D 11 it cannot become the mascot");
    }

    static void EffectiveMode()
    {
        Check(DisplayModePolicy.Effective(DisplayMode.Wallpaper, true, true) == DisplayMode.Mascot, "covered wallpaper -> mascot");
        Check(DisplayModePolicy.Effective(DisplayMode.Wallpaper, true, false) == DisplayMode.Wallpaper, "clear -> wallpaper");
        Check(DisplayModePolicy.Effective(DisplayMode.Wallpaper, false, true) == DisplayMode.Wallpaper, "auto off keeps the wallpaper");
        Check(DisplayModePolicy.Effective(DisplayMode.Room, true, true) == DisplayMode.Room, "room is never changed");
        Check(DisplayModePolicy.Effective(DisplayMode.Mascot, true, false) == DisplayMode.Mascot, "a chosen mascot stays");
        Check(DisplayModePolicy.WatchesWindows(DisplayMode.Wallpaper, true), "wallpaper + auto watches windows");
        Check(!DisplayModePolicy.WatchesWindows(DisplayMode.Wallpaper, false) && !DisplayModePolicy.WatchesWindows(DisplayMode.Mascot, true),
            "nothing else watches");
    }

    static void Mosaic()
    {
        const DisplayMode wall = DisplayMode.Wallpaper, pet = DisplayMode.Mascot;
        var effect = new MosaicTransition();
        Check(!effect.Advance(wall, pet, 2, true) && effect.Amount < 0.25);
        double partialAmount = effect.Amount;
        Check(!effect.Advance(wall, wall, 0.02, true) && effect.Amount < partialAmount);
        for (int i = 0; i < 10; i++) Check(!effect.Advance(wall, wall, 0.05, true));
        Check(effect.Amount == 0);

        foreach (var (from, to) in new[] { (wall, pet), (pet, wall) })
        {
            for (int i = 0; i < 5; i++) Check(!effect.Advance(from, to, 0.05, true));
            Check(effect.Amount == 1 && effect.Advance(from, to, 0.05, true));
            Check(!effect.Advance(to, to, 0.05, false) && effect.Amount == 1);
            Check(!effect.Advance(to, to, 0.05, true) && effect.Amount == 1);
            for (int i = 0; i < 8; i++) Check(!effect.Advance(to, to, 0.05, true));
            Check(effect.Amount == 0);
        }
        Check(!effect.Advance(pet, wall, 0.05, true));
        Check(effect.Advance(pet, DisplayMode.Room, 0.05, true) && effect.Amount == 0);
    }

    static void Debounce()
    {
        var d = new CoverDebounce();
        Check(!d.Update(true, 0.0), "a window that just appeared does not count yet");
        Check(!d.Update(false, 0.3), "it closed again: nothing happened");
        Check(!d.Update(true, 1.0) && !d.Update(true, 1.5), "still within the cover time");
        Check(d.Update(true, 1.0 + CoverDebounce.CoverSeconds), "covered after the cover time");
        Check(d.Update(false, 3.0) && d.Update(false, 3.0 + CoverDebounce.ClearSeconds - 0.1), "coming back waits longer");
        Check(!d.Update(false, 3.0 + CoverDebounce.ClearSeconds), "clear after the clear time");
        d.Reset(true);
        Check(d.Covered && d.Update(true, 10.0), "a new choice starts from the windows as they are");
    }

    static void CoverGeometry()
    {
        var monitor = new MascotRect(0, 0, 1920, 1080);
        Check(DisplayModePolicy.CoversPart(new MascotRect(100, 100, 800, 600), monitor), "a window on the monitor");
        Check(!DisplayModePolicy.CoversPart(new MascotRect(1920, 0, 800, 600), monitor), "a window on the next monitor");
        Check(!DisplayModePolicy.CoversPart(new MascotRect(1850, 0, 800, 600), monitor), "a 70 px strip does not count");
        Check(DisplayModePolicy.CoversPart(new MascotRect(-400, 1000, 900, 300), monitor), "80 px of height still counts");
        Check(!DisplayModePolicy.CoversPart(new MascotRect(0, 1040, 900, 300), monitor), "40 px of height does not");
    }

    static void Settings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "serene-display-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new SettingsStore(directory);
            ResidentSettings defaults = store.LoadResidentSettings();
            Check(defaults.DisplayMode == DisplayModes.Room && defaults.AutoMascot && !defaults.MascotMode, "room, auto on by default");
            store.SaveResidentSettings(new ResidentSettings { LaunchRendererOnStart = true, DisplayMode = DisplayModes.Wallpaper, AutoMascot = false });
            ResidentSettings loaded = store.LoadResidentSettings();
            Check(loaded.DisplayMode == DisplayModes.Wallpaper && !loaded.AutoMascot && loaded.LaunchRendererOnStart && loaded.CloseToTray, "round trip");
            JObject saved = JObject.Parse(File.ReadAllText(Path.Combine(directory, "settings.json")));
            Check((string?)saved["resident"]?["displayMode"] == "wallpaper" && saved["resident"]?["mascotMode"] is null, "new keys only");

            File.WriteAllText(Path.Combine(directory, "settings.json"),
                "{\"settingsVersion\":2,\"resident\":{\"mascotMode\":true}}");
            Check(store.LoadResidentSettings().DisplayMode == DisplayModes.Mascot, "old mascotMode true -> mascot");
            File.WriteAllText(Path.Combine(directory, "settings.json"),
                "{\"settingsVersion\":2,\"resident\":{\"displayMode\":\"room\",\"mascotMode\":true}}");
            Check(store.LoadResidentSettings().DisplayMode == DisplayModes.Room, "displayMode wins over the old key");
            File.WriteAllText(Path.Combine(directory, "settings.json"),
                "{\"settingsVersion\":2,\"resident\":{\"displayMode\":\"desk\"}}");
            Check(store.LoadResidentSettings().DisplayMode == DisplayModes.Room, "unknown value -> room");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        SettingsStrings s = SettingsStrings.LoadDefault();
        foreach ((string loadedText, string fallback) in new[]
        {
            (s.ResidentDisplayModeTitle, SettingsStrings.Default.ResidentDisplayModeTitle),
            (s.ResidentDisplayRoom, SettingsStrings.Default.ResidentDisplayRoom),
            (s.ResidentDisplayWallpaper, SettingsStrings.Default.ResidentDisplayWallpaper),
            (s.ResidentDisplayMascot, SettingsStrings.Default.ResidentDisplayMascot),
            (s.ResidentDisplayModeHint, SettingsStrings.Default.ResidentDisplayModeHint),
            (s.ResidentAutoMascot, SettingsStrings.Default.ResidentAutoMascot),
            (s.TrayDisplayMenu, SettingsStrings.Default.TrayDisplayMenu),
            (s.TrayDisplayRoom, SettingsStrings.Default.TrayDisplayRoom),
            (s.TrayDisplayWallpaper, SettingsStrings.Default.TrayDisplayWallpaper),
            (s.TrayDisplayMascot, SettingsStrings.Default.TrayDisplayMascot),
        })
            Check(loadedText == fallback && loadedText.Length > 0, "string in JSON: " + fallback);
    }

    static void Contract()
    {
        Check(CommandVerbs.IsKnown(CommandVerbs.DisplaySet) && DisplayModes.IsKnown("wallpaper") && !DisplayModes.IsKnown("Wallpaper "),
            "vocabulary");
        var payload = new CharacterCommandPayload
        {
            CommandId = "c-1",
            Verb = CommandVerbs.DisplaySet,
            Args = new CharacterCommandArgs { DisplayMode = DisplayModes.Wallpaper, AutoMascot = false }
        };
        JObject json = ContractJson.ToPayload(payload);
        Check((string?)json["args"]?["displayMode"] == "wallpaper" && (bool?)json["args"]?["autoMascot"] == false, json.ToString());
        CharacterCommandPayload back = json.ToObject<CharacterCommandPayload>(ContractJson.Serializer)!;
        Check(back.Args.DisplayMode == DisplayModes.Wallpaper && back.Args.AutoMascot == false, "command round trip");

        var state = new StatePayload { Room = new RoomState { Id = "cozy", DisplayMode = DisplayModes.Mascot, StillImagePath = "C:/still 0.png", ObservedAt = 5 } };
        StatePayload decoded = ContractJson.ToPayload(state).ToObject<StatePayload>(ContractJson.Serializer)!;
        Check(decoded.Room.DisplayMode == DisplayModes.Mascot && decoded.Room.StillImagePath == "C:/still 0.png", "room state round trip");
        StatePayload older = JObject.Parse("{\"room\":{\"id\":\"cozy\",\"observedAt\":1}}").ToObject<StatePayload>(ContractJson.Serializer)!;
        Check(older.Room.DisplayMode is null && older.Room.StillImagePath is null, "a 1.3 renderer sends no display mode");
    }

    static void WallpaperRestore()
    {
        string directory = Path.Combine(Path.GetTempPath(), "serene-wallpaper-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string still0 = Path.Combine(directory, "display-still-0.png");
            string still1 = Path.Combine(directory, "display-still-1.png");
            File.WriteAllBytes(still0, new byte[] { 1 });
            File.WriteAllBytes(still1, new byte[] { 2 });
            var api = new FakeWallpaperApi { Wallpaper = "C:/Users/me/Pictures/mine.jpg", Position = 2 };
            var service = new DesktopWallpaperService(directory, new SessionLog(directory), api);

            Check(service.Restore() && api.Sets == 0, "nothing to restore before a change");
            Check(service.Apply(still0) && api.Wallpaper == still0 && api.Position == WallpaperPosition.Fill, "still image set");
            Check(service.HasRestorePoint, "restore file written");
            Check(service.Apply(still0) && api.Sets == 1, "the same image twice does nothing");
            Check(service.Apply(still1) && api.Wallpaper == still1, "the next still image");

            // A new Serene (after a crash) finds the restore file and puts the user's wallpaper back.
            var next = new DesktopWallpaperService(directory, new SessionLog(directory), api);
            Check(next.HasRestorePoint && next.Restore(), "restored");
            Check(api.Wallpaper == "C:/Users/me/Pictures/mine.jpg" && api.Position == 2, "the user's own wallpaper and position");
            Check(!next.HasRestorePoint, "restore file removed");
            int sets = api.Sets;
            Check(next.Restore() && api.Sets == sets, "restoring twice changes nothing");
            Check(!next.Apply(Path.Combine(directory, "missing.png")) && !next.HasRestorePoint, "a missing image changes nothing");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    sealed class FakeWallpaperApi : IWallpaperApi
    {
        public string Wallpaper = "";
        public int Position;
        public int Sets;
        public string PrimaryMonitorId() => "monitor-1";
        public string GetWallpaper(string monitorId) => Wallpaper;
        public void SetWallpaper(string monitorId, string path) { Wallpaper = path; Sets++; }
        public int GetPosition() => Position;
        public void SetPosition(int position) => Position = position;
    }
}
