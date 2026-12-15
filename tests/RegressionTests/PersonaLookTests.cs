using Newtonsoft.Json.Linq;
using Serene.Desktop;

// Persona look (2026-12-15): theme.json, face and background found in the persona folder; bad values are skipped.
static class PersonaLookTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("persona look: theme.json colours, icons and images load from the user folder before the bundled one", Sync(LoadsFromFolders)),
        ("persona look: bad colours, paths and file names are skipped without breaking the rest", Sync(SkipsBadValues)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void LoadsFromFolders()
    {
        string root = Path.Combine(Path.GetTempPath(), "serene-look-tests-" + Guid.NewGuid().ToString("N"));
        string user = Path.Combine(root, "user");
        string bundled = Path.Combine(root, "bundled");
        try
        {
            Directory.CreateDirectory(Path.Combine(user, "mogana"));
            Directory.CreateDirectory(Path.Combine(bundled, "mogana"));
            File.WriteAllText(Path.Combine(bundled, "mogana", "theme.json"), "{ \"band\": \"#000000\" }");
            File.WriteAllText(Path.Combine(user, "mogana", "theme.json"), """
            { "gold": ["#FFEEDD", "#AA8866"], "background": "#101010", "band": "#221122",
              "icons": { "power": "M5,5 L19,19", "chat": "M4,4 L20,4 L20,16 Z" }, "backgroundOpacity": 3 }
            """);
            File.WriteAllBytes(Path.Combine(bundled, "mogana", "icon.ico"), new byte[] { 0 });
            File.WriteAllBytes(Path.Combine(user, "mogana", "background.png"), new byte[] { 0 });

            PersonaLookSpec look = PersonaLookParser.Load("mogana", user, bundled);
            Check(look.Gold!.SequenceEqual(new[] { "#FFEEDD", "#AA8866" }), "gold");
            Check(look.Background!.Single() == "#101010", "a single colour is allowed for the background");
            Check(look.Band == "#221122", "user theme wins over bundled");
            Check(look.PowerIcon == "M5,5 L19,19" && look.ChatIcon is not null && look.SettingsIcon is null, "icons");
            Check(look.FacePath == Path.Combine(bundled, "mogana", "icon.ico"), "face falls back to icon.ico");
            Check(look.BackgroundImagePath == Path.Combine(user, "mogana", "background.png"), "background image");
            Check(look.BackgroundOpacity == 1, "opacity clamped");

            PersonaLookSpec none = PersonaLookParser.Load("shino", user, bundled);
            Check(none.Gold is null && none.FacePath is null && none.BackgroundOpacity == PersonaLookSpec.DefaultBackgroundOpacity, "no folder: default look");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    static void SkipsBadValues()
    {
        var logs = new List<string>();
        JObject theme = JObject.Parse("""
        { "gold": ["#FFF"], "sidebar": ["#112233", "red"], "band": "#12345G", "outer": "#0B080B",
          "icons": { "power": "<Path/>", "settings": "M1,1 L2,2" },
          "face": "..\\..\\secret.png", "backgroundImage": "bg.jpg" }
        """);
        var asked = new List<string>();
        PersonaLookSpec look = PersonaLookParser.Parse(theme, name => { asked.Add(name); return null; }, logs.Add);
        Check(look.Gold is null && look.Sidebar is null && look.Band is null, "bad colours skipped");
        Check(look.Outer == "#0B080B", "good colour kept");
        Check(look.PowerIcon is null && look.SettingsIcon == "M1,1 L2,2", "markup is not path data");
        Check(!asked.Any(n => n.Contains("..") || n.Contains('\\')), "never looks outside the persona folder: " + string.Join(",", asked));
        Check(asked.Contains("bg.jpg"), "custom background file name");
        Check(logs.Count == 5, "gold, sidebar, band, power and face each logged once: " + logs.Count);
    }
}
