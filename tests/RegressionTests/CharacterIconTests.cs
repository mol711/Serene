using Serene.Desktop;
using Serene.Shared.Contract;

// App icon (tray and windows):
// - an added VRM's own icon while it is on screen, else the selected persona's icon (user folder, then bundled), else none;
// - the model on screen: the shown one while 3D is connected, else the startup model, else "mogana";
// - added VRMs can set and clear their icon; removing the VRM removes it; bundled models cannot have one;
// - the bundled Mogana persona icon is a real multi-size .ico.
static class CharacterIconTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("app icon model: the shown model, else the startup model, else mogana", Sync(ChooseModel)),
        ("app icon: added VRM's own icon, else the persona's icon (user, then bundled), else the default", Sync(ResolveOrder)),
        ("added VRM icon can be set, replaced and cleared; removing the VRM removes it; bundled models refuse", Async(ModelIconLifecycle)),
        ("ico writer lists every size; the bundled Mogana persona icon has 16, 32 and 256 px", Sync(IcoFiles)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static Func<Task> Async(Func<Task> action) => action;
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static byte[] TinyIco() => IcoFileWriter.Write(new[] { (16, new byte[] { 1, 2, 3 }) });

    static void ChooseModel()
    {
        Check(CharacterIconResolver.ChooseModelId(true, "sendagaya-shino", "mogana") == "sendagaya-shino", "connected: the shown model wins");
        Check(CharacterIconResolver.ChooseModelId(false, "sendagaya-shino", "my-vrm") == "my-vrm", "disconnected: the startup model");
        Check(CharacterIconResolver.ChooseModelId(false, null, null) == "mogana", "nothing known: mogana");
        Check(CharacterIconResolver.ChooseModelId(true, " ", " sendagaya-shino ") == "sendagaya-shino", "connected without a model: the startup model, trimmed");
    }

    static void ResolveOrder() => Temporary(dir =>
    {
        string characters = Path.Combine(dir, "characters");
        string userPersonas = Path.Combine(dir, "personas");
        string bundled = Path.Combine(dir, "bundled");
        Directory.CreateDirectory(characters);
        Directory.CreateDirectory(Path.Combine(bundled, "mogana"));
        Directory.CreateDirectory(Path.Combine(userPersonas, "mogana"));
        string bundledIcon = Path.Combine(bundled, "mogana", "icon.ico");
        string userIcon = Path.Combine(userPersonas, "mogana", "icon.ico");
        string modelIcon = Path.Combine(characters, "my-vrm.ico");

        string Resolve(string model, string persona) => CharacterIconResolver.ResolveIconPath(model, persona, characters, userPersonas, bundled);

        Check(Resolve("my-vrm", "mogana") is null, "no icons at all: default");
        File.WriteAllBytes(bundledIcon, TinyIco());
        Check(Resolve("sendagaya-shino", "mogana") == bundledIcon, "persona icon follows the persona, not the model");
        Check(Resolve("mogana", "shino") is null, "persona without an icon: default even for the mogana model");
        File.WriteAllBytes(userIcon, TinyIco());
        Check(Resolve("mogana", "mogana") == userIcon, "the user's persona icon wins over the bundled one");
        File.WriteAllBytes(modelIcon, TinyIco());
        Check(Resolve("my-vrm", "mogana") == modelIcon, "an added VRM's own icon wins");
        Check(Resolve("other-vrm", "mogana") == userIcon, "another model: back to the persona icon");
        Check(Resolve("../my-vrm", "../mogana") is null, "invalid IDs cannot leave their folders");
    });

    static async Task ModelIconLifecycle()
    {
        string dir = Path.Combine(Path.GetTempPath(), "serene-icon-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var settingsStore = new SettingsStore(dir);
            var personaStore = new PersonaStore(dir);
            using var manager = new CharacterRosterManager(dir, settingsStore, personaStore, new OfflineTransport());
            string source = Path.Combine(dir, "my.vrm");
            File.WriteAllBytes(source, FakeGlb());
            ModelOperationResult added = await manager.AddModelAsync(source, "my-vrm");
            Check(added.Succeeded, "added offline");
            string id = added.ModelId;
            string iconPath = Path.Combine(manager.CharactersDirectory, id + ".ico");

            Check(!manager.HasModelIcon(id) && !RowFor(manager, id).HasIcon, "no icon at first");
            int changes = 0;
            manager.RosterChanged += () => changes++;
            Check(manager.SetModelIcon(id, TinyIco()).Succeeded && File.Exists(iconPath), "icon saved as characters/<id>.ico");
            Check(RowFor(manager, id).HasIcon && changes == 1, "row shows the icon; listeners told");
            byte[] replacement = IcoFileWriter.Write(new[] { (32, new byte[] { 9 }) });
            Check(manager.SetModelIcon(id, replacement).Succeeded && File.ReadAllBytes(iconPath).SequenceEqual(replacement), "replaced");
            Check(manager.SetModelIcon(id, new byte[] { 1, 2, 3 }).ErrorKind == ModelOperationErrorKind.InvalidIcon, "not an .ico: refused");
            Check(File.ReadAllBytes(iconPath).SequenceEqual(replacement), "a refused icon leaves the old one");
            Check(manager.SetModelIcon("mogana", TinyIco()).ErrorKind == ModelOperationErrorKind.NotFound, "bundled model: refused");
            Check(!File.Exists(Path.Combine(manager.CharactersDirectory, "mogana.ico")), "no icon written for the bundled model");
            Check(manager.ClearModelIcon(id).Succeeded && !File.Exists(iconPath) && !RowFor(manager, id).HasIcon, "cleared");

            Check(manager.SetModelIcon(id, TinyIco()).Succeeded, "set again");
            Check((await manager.RemoveModelAsync(id)).Succeeded && !File.Exists(iconPath), "removing the VRM removes its icon");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    static ModelRosterRowView RowFor(CharacterRosterManager manager, string id) =>
        manager.GetViewState().Models.Single(m => m.ModelId == id);

    static void IcoFiles()
    {
        byte[] ico = IcoFileWriter.Write(new[] { (16, new byte[] { 1 }), (256, new byte[] { 2, 3 }) });
        Check(IcoFileWriter.ReadSizes(ico).SequenceEqual(new[] { 16, 256 }), "sizes round trip (256 stored as 0)");
        Check(ico.Length == 6 + 16 * 2 + 3, "header, directory and data");
        Check(IcoFileWriter.ReadSizes(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0 }).Count == 0, "a PNG is not an .ico");

        string path = Path.Combine(FindRepoRoot(), "desktop", "Serene.App", "Assets", "Personas", "mogana", "icon.ico");
        IReadOnlyList<int> sizes = IcoFileWriter.ReadSizes(File.ReadAllBytes(path));
        Check(sizes.Contains(16) && sizes.Contains(32) && sizes.Contains(256), "sizes: " + string.Join(",", sizes));
    }

    static byte[] FakeGlb()
    {
        byte[] bytes = new byte[64];
        bytes[0] = (byte)'g'; bytes[1] = (byte)'l'; bytes[2] = (byte)'T'; bytes[3] = (byte)'F';
        BitConverter.GetBytes(2u).CopyTo(bytes, 4);
        BitConverter.GetBytes((uint)bytes.Length).CopyTo(bytes, 8);
        return bytes;
    }

    static void Temporary(Action<string> action)
    {
        string dir = Path.Combine(Path.GetTempPath(), "serene-icon-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try { action(dir); }
        finally { Directory.Delete(dir, recursive: true); }
    }

    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "desktop", "Serene.App"))) dir = dir.Parent;
        if (dir is null) throw new Exception("repository root not found");
        return dir.FullName;
    }

    // 3D is not running: the roster is only saved.
    sealed class OfflineTransport : IRosterSyncTransport
    {
        public bool IsConnected => false;
        public StatePayload State => null;
#pragma warning disable CS0067
        public event Action<bool> ConnectionChanged;
        public event Action<StatePayload> StateSnapshotReceived;
        public event Action<StatePayload> StateChangedReceived;
#pragma warning restore CS0067
        public Task<RosterSyncResponse> SendRosterSetAsync(RosterSetPayload payload, CancellationToken cancellationToken = default, TimeSpan? timeout = null) =>
            throw new InvalidOperationException("offline");
        public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs args, string decisionId = null, string correlationId = null, CancellationToken cancellationToken = default, string commandId = null) =>
            throw new InvalidOperationException("offline");
    }
}
