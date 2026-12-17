using System.Diagnostics;
using Serene.Desktop;

// R2 resident tray and startup:
// - StartupOptions parses --startup (start hidden in the notification area).
// - AutostartRegistration writes "<exe>" --startup to the Run key, removes it, and repairs a moved path.
// - ResidentSettings defaults, round trip, invalid values and preservation of other settings.json keys.
// - RendererProcessService.StopAndWaitAsync stops a process that ignores the close request (exit flow).
// - New Settings strings load from Settings.ja.json.
static class ResidentTrayTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("r2 --startup starts hidden; other arguments do not", Sync(StartupArguments)),
        ("r2 autostart registers the quoted exe with --startup, removes it and repairs a moved path", Sync(Autostart)),
        ("r2 resident settings default to close-to-tray on and 3D-on-start on, round trip and keep other keys", Sync(ResidentSettingsStore)),
        ("settings: the mascot wallpaper path round trips and keeps ImagePath", Sync(MascotWallpaperPath)),
        ("settings: the shortcut page lists E for the window display only and every row has a condition", Sync(ShortcutPage)),
        ("r2 exit flow stops a renderer that ignores the close request and marks the exit as requested", StopAndWaitKillsUnresponsiveProcess),
        ("r2 tray and startup strings load from Settings.ja.json", Sync(ResidentStrings)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void Temporary(Action<string> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-r2-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    sealed class MemoryRunKey : IRunKeyStore
    {
        public readonly Dictionary<string, string> Values = new(StringComparer.OrdinalIgnoreCase);
        public string GetValue(string name) => Values.TryGetValue(name, out string value) ? value : null;
        public void SetValue(string name, string value) => Values[name] = value;
        public void DeleteValue(string name) => Values.Remove(name);
    }

    static void StartupArguments()
    {
        Check(StartupOptions.Parse(new[] { "--startup" }).StartHidden);
        Check(StartupOptions.Parse(new[] { "--STARTUP" }).StartHidden, "case-insensitive");
        Check(StartupOptions.Parse(new[] { "x", " --startup " }).StartHidden, "any position, trimmed");
        Check(!StartupOptions.Parse(Array.Empty<string>()).StartHidden);
        Check(!StartupOptions.Parse(null).StartHidden);
        Check(!StartupOptions.Parse(new[] { "--startup-later", "startup" }).StartHidden, "exact match only");
    }

    static void Autostart()
    {
        string exe = @"C:\Program Files\Serene App\Serene.App.exe";
        Check(AutostartRegistration.BuildCommand(exe) == "\"C:\\Program Files\\Serene App\\Serene.App.exe\" --startup", "path is quoted");
        Check(AutostartRegistration.ParseExecutablePath("\"C:\\a b\\x.exe\" --startup") == @"C:\a b\x.exe");
        Check(AutostartRegistration.ParseExecutablePath(@"C:\x.exe --startup") == @"C:\x.exe");
        Check(AutostartRegistration.ParseExecutablePath(@"C:\x.exe") == @"C:\x.exe");
        Check(AutostartRegistration.ParseExecutablePath("  ") is null);

        var store = new MemoryRunKey();
        var registration = new AutostartRegistration(store, exe);
        Check(!registration.IsEnabled, "off by default");
        Check(!registration.RepairIfMoved(), "nothing to repair when not registered");
        Check(!store.Values.ContainsKey(AutostartRegistration.ValueName), "repair does not register on its own");

        registration.Enable();
        Check(registration.IsEnabled && store.Values["Serene"] == registration.Command, "enabled with the command");
        Check(!registration.RepairIfMoved(), "same path needs no repair");
        store.Values["Serene"] = registration.Command.ToUpperInvariant();
        Check(!registration.RepairIfMoved(), "path comparison ignores case");

        store.Values["Serene"] = "\"D:\\old\\Serene.App.exe\" --startup";
        Check(registration.RepairIfMoved(), "moved folder is repaired");
        Check(store.Values["Serene"] == registration.Command, "repaired to this exe");

        store.Values["Other"] = "keep";
        registration.Disable();
        Check(!registration.IsEnabled && !store.Values.ContainsKey("Serene"), "disabled");
        Check(store.Values["Other"] == "keep", "other Run entries are untouched");
        registration.Disable(); // idempotent

        bool threw = false;
        try { _ = new AutostartRegistration(store, " "); } catch (ArgumentException) { threw = true; }
        Check(threw, "empty exe path is rejected");
    }

    static void ResidentSettingsStore() => Temporary(directory =>
    {
        var store = new SettingsStore(directory);
        ResidentSettings defaults = store.LoadResidentSettings();
        Check(defaults.CloseToTray && defaults.LaunchRendererOnStart, "defaults without settings.json");

        store.SaveImagePath(@"C:\image.png");
        store.SaveResidentSettings(new ResidentSettings { CloseToTray = false, LaunchRendererOnStart = true });
        ResidentSettings loaded = store.LoadResidentSettings();
        Check(!loaded.CloseToTray && loaded.LaunchRendererOnStart, "round trip");
        Check(store.LoadImagePath() == @"C:\image.png", "other keys are preserved");
        Check(store.LoadSettingsVersion() == SettingsStore.CurrentVersion, "version written");

        string path = Path.Combine(directory, "settings.json");
        var logs = new List<string>();
        File.WriteAllText(path, "{\"settingsVersion\":2,\"resident\":{\"closeToTray\":\"no\",\"launchRendererOnStart\":true}}");
        ResidentSettings partial = store.LoadResidentSettings(logs.Add);
        Check(partial.CloseToTray && partial.LaunchRendererOnStart, "invalid value falls back per key");
        Check(logs.Any(l => l.Contains("closeToTray")), "invalid value is logged");

        File.WriteAllText(path, "{\"settingsVersion\":2,\"resident\":[1]}");
        ResidentSettings notObject = store.LoadResidentSettings();
        Check(notObject.CloseToTray && notObject.LaunchRendererOnStart, "non-object uses defaults");
    });

    static void MascotWallpaperPath() => Temporary(directory =>
    {
        var store = new SettingsStore(directory);
        Check(store.LoadMascotWallpaperPath() is null, "none at first");
        store.SaveImagePath(@"C:\old.png");
        store.SaveMascotWallpaperPath(@"C:\still\display-still-1.png");
        Check(store.LoadMascotWallpaperPath() == @"C:\still\display-still-1.png", "round trip");
        Check(store.LoadImagePath() == @"C:\old.png", "ImagePath is kept");
        store.SaveResidentSettings(new ResidentSettings());
        Check(store.LoadMascotWallpaperPath() == @"C:\still\display-still-1.png", "kept by other saves");
    });

    static void ShortcutPage()
    {
        var groups = Serene.Desktop.Settings.ShortcutCatalog.Groups;
        Check(groups.Count >= 4, "groups");
        foreach (var group in groups)
        {
            Check(!string.IsNullOrWhiteSpace(group.Title) && !string.IsNullOrWhiteSpace(group.Note) && group.Entries.Count > 0, "group " + group.Title);
            foreach (var entry in group.Entries)
                Check(!string.IsNullOrWhiteSpace(entry.Keys) && !string.IsNullOrWhiteSpace(entry.Action) && !string.IsNullOrWhiteSpace(entry.Condition), "row " + entry.Keys);
        }
        var windowGroup = groups.Single(g => g.Entries.Any(e => e.Keys == "E"));
        Check(windowGroup.Note.Contains("ウィンドウ") && windowGroup.Note.Contains("壁紙"), "E: window display only");

        SettingsStrings loaded = SettingsStrings.LoadDefault();
        SettingsStrings d = SettingsStrings.Default;
        Check(loaded.NavShortcuts == d.NavShortcuts && loaded.ShortcutsIntro == d.ShortcutsIntro &&
            loaded.ShortcutsConditionHeader == d.ShortcutsConditionHeader, "shortcut strings in JSON");
        Check(loaded.DevImageGroupTitle == d.DevImageGroupTitle && loaded.DevImageHint == d.DevImageHint &&
            loaded.DevImageNone == d.DevImageNone, "mascot wallpaper strings in JSON");
    }

    static async Task StopAndWaitKillsUnresponsiveProcess()
    {
        // ping has no window, so the close request cannot reach it; the exit flow must stop it.
        string ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");
        Check(File.Exists(ping), "ping.exe is available");

        var service = new RendererProcessService();
        var started = new TaskCompletionSource();
        Task<RendererExit> run = service.RunAsync(ping, () => started.TrySetResult(), "-n 60 127.0.0.1");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Check(service.IsRunning, "running");

        var clock = Stopwatch.StartNew();
        bool graceful = await service.StopAndWaitAsync(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(5));
        RendererExit exit = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Check(!graceful, "it did not close by itself");
        Check(exit.StopRequested, "the exit counts as requested, so it is not restarted");
        Check(!RendererRestartRules.ShouldRestart(exit, appClosing: false), "no crash restart");
        Check(!service.IsRunning, "released");
        Check(clock.Elapsed < TimeSpan.FromSeconds(8), "bounded wait");

        Check(await service.StopAndWaitAsync(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10)), "nothing running is a clean stop");
    }

    static void ResidentStrings()
    {
        SettingsStrings loaded = SettingsStrings.LoadDefault();
        SettingsStrings d = SettingsStrings.Default;
        foreach ((string name, string a, string b) in new[]
        {
            ("navResident", loaded.NavResident, d.NavResident),
            ("residentStartWithWindows", loaded.ResidentStartWithWindows, d.ResidentStartWithWindows),
            ("residentCloseToTray", loaded.ResidentCloseToTray, d.ResidentCloseToTray),
            ("residentLaunchRenderer", loaded.ResidentLaunchRenderer, d.ResidentLaunchRenderer),
            ("errorRendererAutoStartNotFound", loaded.ErrorRendererAutoStartNotFound, d.ErrorRendererAutoStartNotFound),
            ("trayExit", loaded.TrayExit, d.TrayExit),
            ("trayHiddenNotice", loaded.TrayHiddenNotice, d.TrayHiddenNotice),
            ("exitWaitingRenderer", loaded.ExitWaitingRenderer, d.ExitWaitingRenderer),
        })
        {
            Check(!string.IsNullOrWhiteSpace(a) && a == b, name + " in JSON");
        }
        Check(d.TrayTooltip.Length <= 63, "tray tooltip fits NotifyIcon.Text");
        Check(d.TrayHiddenNotice.Length <= 255, "balloon text fits");
    }
}
