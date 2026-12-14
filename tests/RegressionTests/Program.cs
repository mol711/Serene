using System.IO.Pipes;
using System.Text;
using Serene.Desktop;
using Serene.Shared;

var tests = new (string Name, Func<Task> Run)[]
{
    ("pipe override resolves consistently", Sync(TestPipeConfiguration)),
    ("GLB structural validation rejects corrupt input", Sync(TestGlb)),
    ("model IDs cannot escape the cache directory", Sync(TestModelIds)),
    ("atomic replacement preserves previous data and backup", Sync(TestAtomicWrite)),
    ("failed replacement leaves original and removes temporary file", Sync(TestFailedWrite)),
    ("settings round trip and corrupt JSON fallback", Sync(TestSettings)),
    ("history branch, capacity and failed undo retain cursor", Sync(TestHistory)),
    ("Lively arguments preserve paths and selected monitor", Sync(TestLivelyArguments))
};
tests = tests.Concat(ContractTests.All).Concat(RuntimeLinkTests.All).Concat(ActionCommandTests.All).Concat(PipeATests.All).Concat(GeminiTests.All).Concat(ChatUiTests.All).Concat(ChatInputWhileWaitingTests.All).Concat(GestureAndExpressionTests.All).Concat(RoomStateAndBusyTests.All).Concat(RoomUnderstandingTests.All).Concat(ModelAndPersonaSwitchTests.All).Concat(DistributionTests.All).Concat(SettingsWindowTests.All).Concat(AiConnectionTests.All).Concat(CliAiTests.All).Concat(McpTests.All).Concat(ModelAddRemoveTests.All).Concat(ResidentBasicsTests.All).Concat(ResidentTrayTests.All).Concat(MascotModeTests.All).Concat(RendererIdleTests.All).Concat(CharacterIconTests.All).Concat(AgentTaskTests.All).Concat(PersonaKbTests.All).Concat(WebSearchTests.All).ToArray();
int failed = 0;
foreach (var test in tests)
{
    try { await test.Run(); Console.WriteLine("PASS " + test.Name); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL " + test.Name + ": " + ex); }
}
Console.WriteLine($"{tests.Length - failed}/{tests.Length} passed");
return failed == 0 ? 0 : 1;

static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }
static void Throws<T>(Action action) where T : Exception
{
    try { action(); } catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}
static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
{
    try { await action(); } catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}

static void Temporary(Action<string> action)
{
    string parent = Path.GetFullPath(Path.GetTempPath());
    string directory = Path.Combine(parent, "roomapp-tests-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try { action(directory); }
    finally
    {
        string resolved = Path.GetFullPath(directory);
        Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
        Directory.Delete(resolved, recursive: true);
    }
}

static void TestPipeConfiguration()
{
    string key = RuntimeContract.PipeNameEnvironmentVariable;
    string previous = Environment.GetEnvironmentVariable(key);
    try
    {
        Environment.SetEnvironmentVariable(key, null);
        Check(RuntimeContract.ResolvePipeName() == RuntimeContract.DefaultPipeName);
        Check(RuntimeContract.ResolvePipeName("configured") == "configured");
        Environment.SetEnvironmentVariable(key, "shared-override");
        Check(RuntimeContract.ResolvePipeName("configured") == "shared-override");
    }
    finally { Environment.SetEnvironmentVariable(key, previous); }
}

static byte[] Glb(params (uint Type, byte[] Data)[] chunks)
{
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream);
    writer.Write(0x46546C67u); writer.Write(2u);
    writer.Write((uint)(12 + chunks.Sum(chunk => 8 + chunk.Data.Length)));
    foreach (var chunk in chunks) { writer.Write((uint)chunk.Data.Length); writer.Write(chunk.Type); writer.Write(chunk.Data); }
    return stream.ToArray();
}

static void TestGlb() => Temporary(directory =>
{
    string path = Path.Combine(directory, "model.glb");
    byte[] json = Encoding.UTF8.GetBytes("{}  ");
    byte[] valid = Glb((0x4E4F534Au, json), (0x004E4942u, new byte[4]));
    File.WriteAllBytes(path, valid);
    Check(GlbFileValidator.Read(path).SequenceEqual(valid));
    Throws<InvalidDataException>(() => GlbFileValidator.Read(path, 20));
    var invalid = new List<byte[]> { Array.Empty<byte>(), valid[..^1], Glb((0x004E4942u, new byte[4])), Glb((0x4E4F534Au, new byte[3])), Glb((0x4E4F534Au, json), (0x4E4F534Au, json)) };
    var wrongMagic = (byte[])valid.Clone(); wrongMagic[0] = 0; invalid.Add(wrongMagic);
    var wrongVersion = (byte[])valid.Clone(); wrongVersion[4] = 1; invalid.Add(wrongVersion);
    foreach (byte[] data in invalid)
    {
        File.WriteAllBytes(path, data);
        Throws<InvalidDataException>(() => GlbFileValidator.Read(path));
    }
});

static void TestModelIds() => Temporary(directory =>
{
    string id = "glb-" + new string('a', 64);
    Check(ImportedModelId.GetPath(directory, id) == Path.Combine(directory, id + ".glb"));
    foreach (string invalid in new[] { null, "glb-../outside", "glb-" + new string('A', 64), "glb-" + new string('a', 63) + "/", "glb-" + new string('a', 63) })
        Throws<InvalidDataException>(() => ImportedModelId.GetPath(directory, invalid));
});

static void TestAtomicWrite() => Temporary(directory =>
{
    string path = Path.Combine(directory, "nested", "settings.json");
    AtomicFile.WriteText(path, "old");
    AtomicFile.WriteText(path, "日本語", backup: true);
    Check(File.ReadAllText(path) == "日本語" && File.ReadAllText(path + ".bak") == "old");
    Check(!Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories).Any());
});

static void TestFailedWrite() => Temporary(directory =>
{
    string path = Path.Combine(directory, "locked.json");
    AtomicFile.WriteText(path, "original");
    if (!OperatingSystem.IsWindows()) return; // Windows file sharing is what prevents replacement.
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        Throws<IOException>(() => AtomicFile.WriteText(path, "replacement", backup: true));
    Check(File.ReadAllText(path) == "original");
    Check(!Directory.EnumerateFiles(directory, "*.tmp").Any());
});

static void TestSettings() => Temporary(directory =>
{
    var store = new SettingsStore(directory);
    Check(store.LoadImagePath() == null);
    store.SaveImagePath("C:/pictures/テスト.png");
    Check(store.LoadImagePath() == "C:/pictures/テスト.png");
    File.WriteAllText(Path.Combine(directory, "settings.json"), "{broken");
    Check(store.LoadImagePath() == null);
});

static void TestHistory()
{
    int value = 1;
    var history = new FurnitureEditHistory(2);
    history.Record(() => value = 0, () => value = 1);
    value = 2; history.Record(() => value = 1, () => value = 2);
    Check(history.Undo() && value == 1);
    value = 3; history.Record(() => value = 1, () => value = 3);
    Check(!history.Redo());
    Check(history.Undo() && value == 1);
    Check(history.Undo() && value == 0);
    Check(!history.Undo());
    var limited = new FurnitureEditHistory(1);
    limited.Record(() => { }, () => { }); limited.Record(() => { }, () => { });
    Check(limited.Undo() && !limited.Undo());
    bool allowed = false;
    var conditional = new FurnitureEditHistory();
    conditional.RecordTry(() => allowed, () => true);
    Check(!conditional.Undo()); allowed = true;
    Check(conditional.Undo() && conditional.Redo());
}

static void TestLivelyArguments() => Temporary(directory =>
{
    string exe = Path.Combine(directory, "Lively fake.exe"); File.WriteAllText(exe, "test-only");
    string folder = Path.Combine(directory, "wallpaper 日本語"); Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, "LivelyInfo.json"), "{}");
    var options = new DesktopOptions { LivelyExecutable = exe, LivelyWallpaperFolder = folder, LivelyMonitor = 2 };
    var service = new LivelyWallpaperService(options, new SessionLog(directory));
    Check(service.BuildStartInfo(true).ArgumentList.SequenceEqual(new[] { "setwp", "--file", folder, "--monitor", "2" }));
    Check(service.BuildStartInfo(false).ArgumentList.SequenceEqual(new[] { "closewp", "--monitor", "2" }));
    Throws<InvalidOperationException>(() => new LivelyWallpaperService(options with { LivelyMonitor = 0 }, new SessionLog(directory)).BuildStartInfo(false));
    Throws<InvalidOperationException>(() => new LivelyWallpaperService(options with { LivelyWallpaperFolder = null }, new SessionLog(directory)).BuildStartInfo(true));
});
