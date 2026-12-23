using Newtonsoft.Json.Linq;
using Serene.Desktop;
using Serene.Mascot;
using Serene.Shared.Contract;

// Ticket F2-4 (2026-12-15): the desktop icons on the wallpaper and next to the mascot, the power icon setting, and
// room.mascotHover / room.mascotBox (contract version 1.8).
static class DesktopIconTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("desktop icons: wallpaper shows them, mascot only while the cursor is on the character, a drag hides them at once, room and stopped hide them", Sync(Placement)),
        ("desktop icons: the mascot hover report turns on at once, off after a delay, off while the button is held, and reports a drag at once", Sync(HoverReport)),
        ("desktop icons: room.mascotHover and room.mascotBox round trip and are left out when null", Sync(ContractFields)),
        ("desktop icons: the power action is saved, unknown values fall back to the menu, toggle goes by the chosen mode", Sync(PowerSetting)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void Placement()
    {
        var box = new ScreenRect { X = 100, Y = 200, Width = 300, Height = 500 };
        Check(DesktopIconPolicy.For(false, new RoomState { DisplayMode = DisplayModes.Wallpaper }) == DesktopIconPlacement.Hidden, "3D stopped");
        Check(DesktopIconPolicy.For(true, null) == DesktopIconPlacement.Hidden, "no state yet");
        Check(DesktopIconPolicy.For(true, new RoomState { DisplayMode = DisplayModes.Room }) == DesktopIconPlacement.Hidden, "room window");
        Check(DesktopIconPolicy.For(true, new RoomState { DisplayMode = DisplayModes.Wallpaper }) == DesktopIconPlacement.Wallpaper, "wallpaper");
        Check(DesktopIconPolicy.For(true, new RoomState { DisplayMode = DisplayModes.Mascot, MascotHover = true, MascotBox = box }) == DesktopIconPlacement.Mascot, "mascot hovered");
        Check(DesktopIconPolicy.For(true, new RoomState { DisplayMode = DisplayModes.Mascot, MascotHover = false }) == DesktopIconPlacement.HideSoon, "mascot left");
        Check(DesktopIconPolicy.For(true, new RoomState { DisplayMode = DisplayModes.Mascot }) == DesktopIconPlacement.HideSoon, "an older 3D (1.7) never shows them");
        Check(DesktopIconPolicy.For(true, new RoomState { DisplayMode = DisplayModes.Mascot, MascotHover = true, MascotBox = new ScreenRect() }) == DesktopIconPlacement.HideSoon, "an empty box");
        Check(DesktopIconPolicy.For(true, new RoomState { DisplayMode = DisplayModes.Mascot, MascotHover = false, MascotDragging = true }) == DesktopIconPlacement.HideNow, "dragging hides at once");
    }

    static void HoverReport()
    {
        var report = new MascotHoverReport();
        Check(!report.Update(false, false, false, 0) && !report.Reported, "starts off");
        Check(report.Update(true, false, false, 1) && report.Reported, "on at once");
        Check(!report.Update(false, false, false, 1.1) && report.Reported, "a gap between the arm and the body does not turn it off");
        Check(!report.Update(true, false, false, 1.2) && report.Reported, "back on the character");
        Check(!report.Update(false, false, false, 2.0) && !report.Update(false, false, false, 2.2), "still waiting");
        Check(report.Update(false, false, false, 2.0 + MascotHoverReport.OffDelaySeconds) && !report.Reported, "off after the delay");
        Check(report.Update(true, false, false, 3) && report.Update(true, true, false, 3.1) && !report.Reported, "a press hides at once");
        Check(report.Update(true, true, true, 3.2) && report.Dragging, "the drag is reported at once");
        Check(!report.Update(true, true, true, 3.3), "nothing new while dragging");
        Check(report.Update(true, false, false, 3.5) && report.Reported && !report.Dragging, "released on the character");
    }

    static void ContractFields()
    {
        var hovered = new StatePayload { Room = new RoomState { Id = "r", DisplayMode = DisplayModes.Mascot, MascotHover = true, MascotBox = new ScreenRect { X = -1920, Y = 10, Width = 400, Height = 600 }, MascotDragging = false } };
        JObject payload = ContractJson.ToPayload(hovered);
        JObject room = (JObject)payload["room"]!;
        Check((bool?)room["mascotDragging"] == false && (bool?)room["mascotHover"] == true && (int?)room["mascotBox"]?["x"] == -1920 && (int?)room["mascotBox"]?["height"] == 600, "camelCase fields");
        StatePayload back = payload.ToObject<StatePayload>(ContractJson.Serializer)!;
        Check(back.Room!.MascotHover == true && back.Room.MascotBox!.Width == 400, "round trip");

        JObject plainRoom = (JObject)ContractJson.ToPayload(new StatePayload { Room = new RoomState { Id = "r", DisplayMode = DisplayModes.Wallpaper } })["room"]!;
        Check(plainRoom["mascotHover"] is null && plainRoom["mascotBox"] is null && plainRoom["mascotDragging"] is null, "left out outside the mascot");
    }

    static void PowerSetting()
    {
        string directory = Path.Combine(Path.GetTempPath(), "serene-icon-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new SettingsStore(directory);
            Check(store.LoadResidentSettings().PowerAction == PowerActions.QuitSerene, "quit Serene by default");
            store.SaveResidentSettings(new ResidentSettings { PowerAction = PowerActions.ToggleDisplay });
            Check(store.LoadResidentSettings().PowerAction == PowerActions.ToggleDisplay, "round trip");

            string path = Path.Combine(directory, "settings.json");
            JObject saved = JObject.Parse(File.ReadAllText(path));
            saved["resident"]!["powerAction"] = "shutdownWindows";
            File.WriteAllText(path, saved.ToString());
            var log = new List<string>();
            Check(store.LoadResidentSettings(log.Add).PowerAction == PowerActions.QuitSerene && log.Count == 1, "unknown falls back and is logged");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        Check(DesktopIconPolicy.ToggledDisplayMode(DisplayModes.Wallpaper) == DisplayModes.Mascot, "wallpaper to mascot");
        Check(DesktopIconPolicy.ToggledDisplayMode(DisplayModes.Mascot) == DisplayModes.Wallpaper, "mascot to wallpaper");
        Check(DesktopIconPolicy.ToggledDisplayMode(DisplayModes.Room) == DisplayModes.Mascot, "room to mascot");

        SettingsStrings s = SettingsStrings.LoadDefault();
        foreach (string text in new[] { s.ResidentPowerTitle, s.ResidentPowerMenu, s.ResidentPowerToggle, s.DesktopIconPower, s.DesktopIconChat, s.PowerMenuQuit })
            Check(!string.IsNullOrWhiteSpace(text), "strings");
    }
}
