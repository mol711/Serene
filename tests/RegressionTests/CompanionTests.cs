#nullable enable
using Newtonsoft.Json.Linq;
using Serene.Desktop;
using Serene.Display;
using Serene.Shared.Contract;

// Desktop companions (2026-12-17):
// - room.touched in contract 1.11 (clock, desk papers) and the click rules of the wallpaper.
// - The greeting by the hour, the text editor setting (Obsidian by default) and how it is started.
// - The pomodoro cycle and the pausable clock of the timer window.
static class CompanionTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("room.touched: event in contract 1.11, clock and desk_papers round trip", Sync(RoomTouchedContract)),
        ("wallpaper click: short and still counts; the nearest target wins unless something is clearly in front", Sync(TouchRules)),
        ("greeting: 6-12 morning, 12-18 day, 18-6 evening; strings load from Settings.ja.json", Sync(Greeting)),
        ("text editor: Obsidian by default, round trips, quoted path with arguments splits", Sync(TextEditorSetting)),
        ("pomodoro: work, short break, long break every 4th; minutes clamped", Sync(Pomodoro)),
        ("running clock: pause keeps time, countdown never below zero, formats", Sync(Clock)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void RoomTouchedContract()
    {
        Check(ContractVersion.Current == "1.11", "contract 1.11");
        Check(MessageCatalog.TryGet(MessageTypes.RoomTouched, out MessageCatalog.Entry entry) &&
            entry.Kind == MessageKind.Event && entry.PayloadType == typeof(RoomTouchedPayload), "catalog entry");
        Check(MessageTypes.RoomTouched == "room.touched");
        Check(TouchTargets.IsKnown("clock") && TouchTargets.IsKnown("desk_papers") && !TouchTargets.IsKnown("bed"), "targets");
        string json = Newtonsoft.Json.JsonConvert.SerializeObject(
            new RoomTouchedPayload { Target = TouchTargets.DeskPapers, ObservedAt = 5 }, ContractJson.Settings);
        Check(json == "{\"target\":\"desk_papers\",\"observedAt\":5}", json);
        RoomTouchedPayload back = Newtonsoft.Json.JsonConvert.DeserializeObject<RoomTouchedPayload>(json, ContractJson.Settings)!;
        Check(back.Target == TouchTargets.DeskPapers && back.ObservedAt == 5, "read back");
    }

    static void TouchRules()
    {
        Check(WallpaperTouchRules.IsClick(0.2f, 3, 4), "short and still");
        Check(!WallpaperTouchRules.IsClick(0.8f, 0, 0), "held too long");
        Check(!WallpaperTouchRules.IsClick(0.2f, 10, 0), "moved: a drag");
        Check(!WallpaperTouchRules.IsClick(-1f, 0, 0), "time going back");

        var clock = new WallpaperTouchRules.Candidate(TouchTargets.Clock, 3.0f);
        var papers = new WallpaperTouchRules.Candidate(TouchTargets.DeskPapers, 2.0f);
        Check(WallpaperTouchRules.Pick(new[] { clock, papers }, null, null) == TouchTargets.DeskPapers, "nearest");
        Check(WallpaperTouchRules.Pick(new[] { clock }, 1.0f, null) == null, "the character (or a chair) in front hides the clock");
        Check(WallpaperTouchRules.Pick(new[] { clock }, 2.95f, null) == TouchTargets.Clock, "hit at the clock's own depth");
        Check(WallpaperTouchRules.Pick(new[] { papers }, 1.5f, TouchTargets.DeskPapers) == TouchTargets.DeskPapers,
            "the desk's own collider in front of the papers does not hide them");
        Check(WallpaperTouchRules.Pick(Array.Empty<WallpaperTouchRules.Candidate>(), 1f, null) == null, "nothing to touch");
    }

    static void Greeting()
    {
        Check(CompanionGreeting.For(new DateTime(2026, 12, 17, 6, 0, 0)) == GreetingTime.Morning, "06:00");
        Check(CompanionGreeting.For(new DateTime(2026, 12, 17, 11, 59, 59)) == GreetingTime.Morning, "11:59");
        Check(CompanionGreeting.For(new DateTime(2026, 12, 17, 12, 0, 0)) == GreetingTime.Day, "12:00");
        Check(CompanionGreeting.For(new DateTime(2026, 12, 17, 17, 59, 0)) == GreetingTime.Day, "17:59");
        Check(CompanionGreeting.For(new DateTime(2026, 12, 17, 18, 0, 0)) == GreetingTime.Evening, "18:00");
        Check(CompanionGreeting.For(new DateTime(2026, 12, 17, 0, 30, 0)) == GreetingTime.Evening, "00:30");
        Check(CompanionGreeting.For(new DateTime(2026, 12, 17, 5, 59, 0)) == GreetingTime.Evening, "05:59");

        string path = Path.Combine(AppContext.BaseDirectory, "Strings", "Settings.ja.json");
        SettingsStrings s = SettingsStrings.LoadDefault();
        Check(CompanionGreeting.Text(GreetingTime.Morning, s) == "おはよう", s.CompanionGreetingMorning);
        Check(CompanionGreeting.Text(GreetingTime.Day, s) == "こんにちは", s.CompanionGreetingDay);
        Check(CompanionGreeting.Text(GreetingTime.Evening, s) == "こんばんは", s.CompanionGreetingEvening);
        Check(s.CompanionFarewell == "じゃあね", s.CompanionFarewell);
        Check(s.TimerTabPomodoro == "ポモドーロ" && s.TimerTabStopwatch == "ストップウォッチ", "timer tabs");
        JObject json = JObject.Parse(File.ReadAllText(path));
        Check(json["residentTextEditorTitle"] is not null && json["companionFarewell"] is not null, "keys in the JSON");
    }

    static void TextEditorSetting()
    {
        string directory = Path.Combine(Path.GetTempPath(), "serene-companion-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new SettingsStore(directory);
            Check(store.LoadResidentSettings().TextEditor == "obsidian://open", "Obsidian by default");
            store.SaveResidentSettings(new ResidentSettings { TextEditor = "notepad" });
            Check(store.LoadResidentSettings().TextEditor == "notepad", "round trip");
            store.SaveResidentSettings(new ResidentSettings { TextEditor = "   " });
            Check(store.LoadResidentSettings().TextEditor == TextEditorLauncher.Default, "empty goes back to the default");

            string path = Path.Combine(directory, "settings.json");
            JObject saved = JObject.Parse(File.ReadAllText(path));
            saved["resident"]!["textEditor"] = 42;
            File.WriteAllText(path, saved.ToString());
            var log = new List<string>();
            Check(store.LoadResidentSettings(log.Add).TextEditor == TextEditorLauncher.Default && log.Count == 1, "not a string: default, logged");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        Check(TextEditorLauncher.Split(null) == ("obsidian://open", ""), "default");
        Check(TextEditorLauncher.Split(@"C:\Program Files\Editor\editor.exe") == (@"C:\Program Files\Editor\editor.exe", ""), "unquoted path with spaces");
        Check(TextEditorLauncher.Split("\"C:\\Program Files\\Editor\\editor.exe\" --new-window") ==
            (@"C:\Program Files\Editor\editor.exe", "--new-window"), "quoted path and arguments");
        Check(TextEditorLauncher.Split("\"C:\\a b\\c.exe") == (@"C:\a b\c.exe", ""), "unclosed quote");
    }

    static void Pomodoro()
    {
        var cycle = new PomodoroCycle();
        Check(cycle.Phase == PomodoroPhase.Work && cycle.PhaseLength == TimeSpan.FromMinutes(25), "starts with 25 min work");
        var phases = new List<PomodoroPhase>();
        for (int i = 0; i < 8; i++) phases.Add(cycle.Advance());
        Check(string.Join(",", phases) == "ShortBreak,Work,ShortBreak,Work,ShortBreak,Work,LongBreak,Work", string.Join(",", phases));
        Check(cycle.CompletedWorks == 4, "4 works done");
        cycle.Advance();
        Check(cycle.PhaseLength == TimeSpan.FromMinutes(5), "short break 5 min");
        cycle.Reset();
        Check(cycle.Phase == PomodoroPhase.Work && cycle.CompletedWorks == 0, "reset");
        cycle.WorkMinutes = 0;
        Check(cycle.PhaseLength == TimeSpan.FromMinutes(1), "at least 1 min");
        Check(PomodoroCycle.Clamp(999) == 180, "at most 180 min");
    }

    static void Clock()
    {
        var clock = new RunningClock();
        var t0 = new DateTime(2026, 12, 17, 10, 0, 0);
        clock.Start(t0);
        clock.Pause(t0.AddSeconds(30));
        Check(clock.Elapsed(t0.AddMinutes(10)) == TimeSpan.FromSeconds(30), "paused time does not count");
        clock.Start(t0.AddMinutes(10));
        Check(clock.Elapsed(t0.AddMinutes(10).AddSeconds(15)) == TimeSpan.FromSeconds(45), "resumed");
        Check(clock.Remaining(TimeSpan.FromSeconds(40), t0.AddMinutes(20)) == TimeSpan.Zero, "never below zero");
        clock.Reset();
        Check(!clock.IsRunning && clock.Elapsed(t0) == TimeSpan.Zero, "reset");
        Check(RunningClock.Format(TimeSpan.FromSeconds(59.2), roundUp: true) == "01:00", "countdown rounds up");
        Check(RunningClock.Format(TimeSpan.FromSeconds(59.8), roundUp: false) == "00:59", "stopwatch rounds down");
        Check(RunningClock.Format(TimeSpan.FromMinutes(75), roundUp: false) == "1:15:00", "hours");
    }
}
