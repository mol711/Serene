using System.Runtime.Versioning;
using Newtonsoft.Json.Linq;
using Serene.Desktop;
using Serene.Desktop.Voice;

// 2026-12-15: the 音声 page edits the ASR program, model, threads and the VOICEVOX URL; the task settings choose a
// workspace folder, refused when it would expose Serene's own files, a drive, the user profile or Windows.
[SupportedOSPlatform("windows")]
static class VoiceWorkspaceSettingsTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("voice locations: defaults become null, paths must be absolute, threads 1-16, URL loopback only", Sync(VoiceLocationsCheck)),
        ("voice locations: saving keeps the switches, removes default keys and is read back by VoiceSettings", Sync(VoiceLocationsRoundTrip)),
        ("task workspace: a chosen folder is used; Serene, drive, profile, Windows, .git and missing folders are refused", Sync(WorkspaceChecks)),
        ("voice and workspace strings are in Settings.ja.json", Sync(Strings)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };

    static void Check(bool condition, string message = "Assertion failed")
    {
        if (!condition) throw new Exception(message);
    }

    static void WithTemp(Action<string> action)
    {
        string dir = Path.Combine(Path.GetTempPath(), "serene-voice-ws-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try { action(dir); }
        finally { Directory.Delete(dir, recursive: true); }
    }

    static void VoiceLocationsCheck()
    {
        WithTemp(dir =>
        {
            VoiceSettings defaults = VoiceSettings.Defaults(dir);

            Check(VoiceSettings.CheckLocations(new VoiceLocations(null, "", 4, ""), defaults,
                out string? exe, out string? model, out int? threads, out string? url) == Serene.Desktop.Voice.VoiceLocationsCheck.Ok, "empty is ok");
            Check(exe is null && model is null && threads is null && url is null, "empty values are stored as the defaults");

            Check(VoiceSettings.CheckLocations(new VoiceLocations(defaults.AsrExecutable, defaults.AsrModel, 4, "http://127.0.0.1:50021/"), defaults,
                out exe, out model, out threads, out url) == Serene.Desktop.Voice.VoiceLocationsCheck.Ok, "defaults are ok");
            Check(exe is null && model is null && threads is null && url is null, "the default values are stored as null");

            string customExe = Path.Combine(dir, "tools", "crispasr.exe");
            Check(VoiceSettings.CheckLocations(new VoiceLocations("\"" + customExe + "\"", @"D:\models\m.gguf", 8, "http://localhost:50121/"), defaults,
                out exe, out model, out threads, out url) == Serene.Desktop.Voice.VoiceLocationsCheck.Ok, "custom values are ok");
            Check(exe == customExe && model == @"D:\models\m.gguf" && threads == 8 && url == "http://localhost:50121",
                $"custom values are kept (quotes and the last / removed): {exe} {model} {threads} {url}");

            Check(VoiceSettings.CheckLocations(new VoiceLocations(@"voice\crispasr.exe", null, 4, ""), defaults, out _, out _, out _, out _)
                == Serene.Desktop.Voice.VoiceLocationsCheck.BadPath, "a relative path is refused");
            Check(VoiceSettings.CheckLocations(new VoiceLocations(null, null, 0, ""), defaults, out _, out _, out _, out _)
                == Serene.Desktop.Voice.VoiceLocationsCheck.BadThreads, "0 threads is refused");
            Check(VoiceSettings.CheckLocations(new VoiceLocations(null, null, 17, ""), defaults, out _, out _, out _, out _)
                == Serene.Desktop.Voice.VoiceLocationsCheck.BadThreads, "17 threads is refused");
            foreach (string bad in new[] { "http://192.168.1.5:50021", "https://127.0.0.1:50021", "http://user@127.0.0.1:50021", "127.0.0.1:50021" })
                Check(VoiceSettings.CheckLocations(new VoiceLocations(null, null, 4, bad), defaults, out _, out _, out _, out _)
                    == Serene.Desktop.Voice.VoiceLocationsCheck.BadUrl, "refused URL: " + bad);
        });
    }

    static void VoiceLocationsRoundTrip()
    {
        WithTemp(dir =>
        {
            var store = new SettingsStore(dir);
            store.SaveVoiceSettings(true, true, 8);
            store.SaveVoiceLocations(@"D:\asr\crispasr.exe", @"D:\asr\m.gguf", 6, "http://localhost:50121");

            VoiceSettings loaded = VoiceSettings.Load(dir);
            Check(loaded.InputEnabled && loaded.OutputEnabled && loaded.VoicevoxStyleId == 8, "the switches and the voice are kept");
            Check(loaded.AsrExecutable == @"D:\asr\crispasr.exe" && loaded.AsrModel == @"D:\asr\m.gguf", "paths are read back");
            Check(loaded.AsrThreads == 6 && loaded.VoicevoxUrl == "http://localhost:50121", "threads and URL are read back");

            store.SaveVoiceLocations(null, null, null, null);
            JObject voice = (JObject)JObject.Parse(File.ReadAllText(Path.Combine(dir, "settings.json")))["voice"]!;
            Check(voice["asrExecutable"] is null && voice["asrModel"] is null && voice["asrThreads"] is null && voice["voicevoxUrl"] is null,
                "null removes the keys");
            Check((bool)voice["inputEnabled"]! && (int)voice["voicevoxStyleId"]! == 8, "other voice keys stay");
            VoiceSettings back = VoiceSettings.Load(dir);
            VoiceSettings defaults = VoiceSettings.Defaults(dir);
            Check(back.AsrExecutable == defaults.AsrExecutable && back.VoicevoxUrl == VoiceSettings.DefaultVoicevoxUrl && back.AsrThreads == 4,
                "removed keys read back as the defaults");
        });
    }

    static void WorkspaceChecks()
    {
        WithTemp(root =>
        {
            string settingsDir = Path.Combine(root, "Serene");
            Directory.CreateDirectory(settingsDir);
            string chosen = Path.Combine(root, "my-notes");
            Directory.CreateDirectory(chosen);

            Check(TaskSettings.CheckCustomWorkspace(chosen, settingsDir, out string? full) == WorkspaceCheck.Ok && full == chosen, "an ordinary folder is ok");
            Check(TaskSettings.CheckCustomWorkspace(chosen + "\\", settingsDir, out full) == WorkspaceCheck.Ok && full == chosen, "a trailing \\ is ok");
            Check(TaskSettings.CheckCustomWorkspace(null, settingsDir, out _) == WorkspaceCheck.IsDefault, "null is the default");
            Check(TaskSettings.CheckCustomWorkspace(TaskSettings.GetDefaultWorkspacePath(settingsDir), settingsDir, out _) == WorkspaceCheck.IsDefault,
                "the dedicated folder is the default");

            Check(TaskSettings.CheckCustomWorkspace(settingsDir, settingsDir, out _) == WorkspaceCheck.SereneFolder, "the settings folder is refused");
            Check(TaskSettings.CheckCustomWorkspace(Path.Combine(settingsDir, "personas"), settingsDir, out _) == WorkspaceCheck.SereneFolder,
                "a folder inside the settings folder is refused");
            Check(TaskSettings.CheckCustomWorkspace(root, settingsDir, out _) == WorkspaceCheck.SereneFolder, "a folder holding the settings folder is refused");
            Check(TaskSettings.CheckCustomWorkspace(Path.GetPathRoot(root)!, settingsDir, out _) == WorkspaceCheck.DriveRoot, "a drive is refused");
            // The profile holds %LOCALAPPDATA%\Serene in real use (and the temp folder here), so either refusal is right.
            WorkspaceCheck profile = TaskSettings.CheckCustomWorkspace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), settingsDir, out _);
            Check(profile is WorkspaceCheck.ProtectedFolder or WorkspaceCheck.SereneFolder, $"the user profile is refused (got {profile})");
            Check(TaskSettings.CheckCustomWorkspace(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "x"), settingsDir, out _)
                == WorkspaceCheck.ProtectedFolder, "Program Files is refused");
            Check(TaskSettings.CheckCustomWorkspace(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), settingsDir, out _)
                == WorkspaceCheck.ProtectedFolder, "Windows folders are refused");
            Check(TaskSettings.CheckCustomWorkspace(Path.Combine(root, "missing"), settingsDir, out _) == WorkspaceCheck.NotFound, "a missing folder is refused");
            Check(TaskSettings.CheckCustomWorkspace(@"relative\folder", settingsDir, out _) == WorkspaceCheck.NotAbsolute, "a relative path is refused");

            string repo = Path.Combine(root, "repo");
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
            Check(TaskSettings.CheckCustomWorkspace(repo, settingsDir, out _) == WorkspaceCheck.HasGitOrAgents, "a Git folder is refused");

            var logs = new List<string>();
            Check(new TaskSettings { Workspace = chosen }.ResolveWorkspacePath(settingsDir, logs.Add) == chosen && logs.Count == 0,
                "a chosen folder is used without a notice");
            string resolved = new TaskSettings { Workspace = repo }.ResolveWorkspacePath(settingsDir, logs.Add);
            Check(resolved == TaskSettings.GetDefaultWorkspacePath(settingsDir), "a refused folder falls back to the dedicated folder");
            Check(logs.Count == 1 && logs[0].Contains("HasGitOrAgents") && !logs[0].Contains(repo, StringComparison.OrdinalIgnoreCase),
                "the fallback is logged once, without the path");

            var store = new SettingsStore(settingsDir);
            store.SaveTaskSettings(new TaskSettings { Enabled = true, Workspace = chosen });
            Check(store.LoadTaskSettings().ResolveWorkspacePath(settingsDir) == chosen, "the chosen folder survives a restart");
        });
    }

    static void Strings()
    {
        SettingsStrings s = SettingsStrings.LoadDefault();
        Check(s.VoiceLocationsTitle == "場所と接続先" && s.VoiceBrowseButton == "選ぶ…", "voice strings");
        Check(s.TasksChooseWorkspaceButton == "フォルダを選ぶ…" && s.TasksResetWorkspaceButton == "既定に戻す", "workspace button strings");
        Check(s.TasksWorkspaceRejectedMessage(WorkspaceCheck.SereneFolder).Contains("API キー"), "refusal message");
        Check(s.TasksWorkspaceHint.Contains("すべてのファイル"), "hint warns that the AI can read the chosen folder");
        Check(s.VoicePathInvalid.Contains(@"C:\voice\crispasr.exe"), "path example: " + s.VoicePathInvalid);
    }
}
