using Newtonsoft.Json.Linq;
using Serene.Desktop;

// Persona look (2026-12-15): theme.json, face and background found in the persona folder; bad values are skipped.
static class PersonaLookTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("persona look: theme.json colours, icons and images load from the user folder before the bundled one", Sync(LoadsFromFolders)),
        ("persona look: bad colours, paths and file names are skipped without breaking the rest", Sync(SkipsBadValues)),
        ("persona look page: the draft round-trips theme.json, keeps other keys and drops defaults", Sync(DraftRoundTrip)),
        ("persona look page: validation, ready-made colours and shapes", Sync(ValidationAndPresets)),
        ("persona look page: saving writes only the user's folder; removing a picture shows the bundled one again", Sync(StoreSavesUserFolder)),
        ("persona settings page: persona.json name, description, traits and topics; other keys kept; bundled untouched", Sync(ProfileSaves)),
        ("persona settings page: name, description and topic limits", Sync(ProfileValidation)),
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

    static void DraftRoundTrip()
    {
        JObject original = JObject.Parse("""
        { "gold": ["#FFEEDD", "#AA8866"], "band": "#221122", "face": "me.png", "custom": 1,
          "icons": { "power": "M5,5 L19,19", "extra": "M1,1" }, "backgroundOpacity": 0.4 }
        """);
        PersonaLookDraft draft = PersonaLookEditor.ReadDraft(original);
        Check(draft.Gold!.SequenceEqual(new[] { "#FFEEDD", "#AA8866" }) && draft.Band == "#221122", "colours read");
        Check(draft.PowerIcon == "M5,5 L19,19" && draft.ChatIcon is null && Math.Abs(draft.BackgroundOpacity - 0.4) < 1e-9, "icons and opacity read");

        PersonaLookDraft edited = draft with { Band = null, Outer = "#000000", PowerIcon = null, ChatIcon = "M2,2 L3,3", BackgroundOpacity = PersonaLookSpec.DefaultBackgroundOpacity };
        JObject saved = PersonaLookEditor.ApplyDraft(original, edited, faceChanged: true, backgroundChanged: false);
        Check(saved["band"] is null && (string?)saved["outer"] == "#000000", "band removed, outer added");
        Check(saved["backgroundOpacity"] is null, "default opacity is left out");
        Check(saved["face"] is null, "a new face drops the custom face file name");
        Check((int)saved["custom"]! == 1 && (string?)saved["icons"]!["extra"] == "M1,1", "keys the page does not edit are kept");
        Check(saved["icons"]!["power"] is null && (string?)saved["icons"]!["chat"] == "M2,2 L3,3", "icons");
        Check((string?)original["band"] == "#221122", "the original object is not changed");

        JObject empty = PersonaLookEditor.ApplyDraft(null, PersonaLookDraft.Empty, false, false);
        Check(!empty.HasValues, "the default look writes no keys");
    }

    static void ValidationAndPresets()
    {
        Check(PersonaLookEditor.Validate(PersonaLookDraft.Empty).Count == 0, "empty is fine");
        var bad = PersonaLookDraft.Empty with { Gold = new[] { "#FFFFFF" }, Sidebar = new[] { "red" }, Band = "#12", PowerIcon = "<Path/>" };
        var errors = PersonaLookEditor.Validate(bad);
        Check(errors.SequenceEqual(new[] { PersonaLookEditor.ErrorGold, PersonaLookEditor.ErrorSidebar, PersonaLookEditor.ErrorBand, PersonaLookEditor.ErrorPowerIcon }),
            "errors: " + string.Join(",", errors));

        foreach (PersonaColorPreset p in PersonaLookPresets.Colors)
        {
            var draft = PersonaLookDraft.Empty with { Gold = p.Gold, Background = p.Background, Sidebar = p.Sidebar, Band = p.Band, Outer = p.Outer };
            Check(PersonaLookEditor.Validate(draft).Count == 0, "preset colours are valid: " + p.Id);
            Check(PersonaLookPresets.MatchColors(draft with { Band = p.Band.ToLowerInvariant() }) == p.Id, "preset matched: " + p.Id);
        }
        foreach (PersonaIconShape shape in PersonaLookPresets.Shapes)
        {
            Check(PersonaLookParser.IsIconPath(shape.PathData), "shape is path data: " + shape.Id);
            Check(PersonaLookPresets.MatchShape(shape.PathData) == shape.Id, "shape matched: " + shape.Id);
        }
        Check(PersonaLookPresets.MatchColors(PersonaLookDraft.Empty) == "default", "no colours = default");
        Check(PersonaLookPresets.MatchColors(PersonaLookDraft.Empty with { Band = "#123456" }) is null, "other colours = custom");
        Check(PersonaLookPresets.MatchShape(null) == "default" && PersonaLookPresets.MatchShape("M1,1 L2,2") is null, "shape default and custom");
        Check(SettingsStrings.Default.FormatPersonaLookError(PersonaLookEditor.ErrorChatIcon).Contains(SettingsStrings.Default.PersonaLookChatIconLabel), "icon error names the icon");
    }

    static void StoreSavesUserFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), "serene-look-store-" + Guid.NewGuid().ToString("N"));
        string user = Path.Combine(root, "user");
        string bundled = Path.Combine(root, "bundled");
        try
        {
            Directory.CreateDirectory(Path.Combine(bundled, "mogana"));
            File.WriteAllText(Path.Combine(bundled, "mogana", "theme.json"), "{ \"outer\": \"#010101\" }");
            File.WriteAllBytes(Path.Combine(bundled, "mogana", "icon.ico"), new byte[] { 1 });
            var store = new PersonaLookStore(user, bundled);

            PersonaLookEditState first = store.Load("mogana");
            Check(first.Draft.Outer == "#010101", "starts from the bundled theme");
            Check(first.Icon.Source == PersonaPictureSource.Bundled, "bundled icon");
            Check(first.Face.Source == PersonaPictureSource.None, "the icon fallback is not shown as a face picture");

            var bad = store.Save("mogana", new PersonaLookSaveRequest(first.Draft with { Band = "nope" }, PersonaPictureChange.Keep, PersonaPictureChange.Keep, PersonaPictureChange.Keep));
            Check(!bad.Succeeded && bad.Errors.Single() == PersonaLookEditor.ErrorBand && !Directory.Exists(user), "a bad value writes nothing");

            var ok = store.Save("mogana", new PersonaLookSaveRequest(
                first.Draft with { Band = "#222222" },
                PersonaPictureChange.Replace(new byte[] { 2 }),
                PersonaPictureChange.Replace(new byte[] { 3 }),
                PersonaPictureChange.Keep));
            Check(ok.Succeeded, "saved");
            JObject theme = JObject.Parse(File.ReadAllText(Path.Combine(user, "mogana", "theme.json")));
            Check((string?)theme["outer"] == "#010101" && (string?)theme["band"] == "#222222", "user theme.json has both");
            Check(File.ReadAllBytes(Path.Combine(user, "mogana", "icon.ico"))[0] == 2 && File.ReadAllBytes(Path.Combine(user, "mogana", "face.png"))[0] == 3, "pictures written");
            Check(File.ReadAllText(Path.Combine(bundled, "mogana", "theme.json")).Contains("#010101") && File.ReadAllBytes(Path.Combine(bundled, "mogana", "icon.ico"))[0] == 1, "bundled untouched");

            PersonaLookEditState second = store.Load("mogana");
            Check(second.Icon.Source == PersonaPictureSource.User && second.Face.Source == PersonaPictureSource.User, "user pictures found");

            store.Save("mogana", new PersonaLookSaveRequest(second.Draft, PersonaPictureChange.Remove, PersonaPictureChange.Remove, PersonaPictureChange.Remove));
            PersonaLookEditState third = store.Load("mogana");
            Check(third.Icon.Source == PersonaPictureSource.Bundled && third.Face.Source == PersonaPictureSource.None, "removing shows the bundled icon again");
            Check(File.Exists(Path.Combine(bundled, "mogana", "icon.ico")), "bundled icon not deleted");

            // shino has no bundled theme: saving the default after a colour leaves no theme.json behind.
            store.Save("shino", new PersonaLookSaveRequest(PersonaLookDraft.Empty with { Band = "#333333" }, PersonaPictureChange.Keep, PersonaPictureChange.Keep, PersonaPictureChange.Keep));
            Check(File.Exists(Path.Combine(user, "shino", "theme.json")), "shino theme written");
            store.Save("shino", new PersonaLookSaveRequest(PersonaLookDraft.Empty, PersonaPictureChange.Keep, PersonaPictureChange.Keep, PersonaPictureChange.Keep));
            Check(!File.Exists(Path.Combine(user, "shino", "theme.json")), "default with nothing bundled removes theme.json");
            // mogana has a bundled theme: the default is kept as an empty file that turns it off.
            store.Save("mogana", new PersonaLookSaveRequest(PersonaLookDraft.Empty, PersonaPictureChange.Keep, PersonaPictureChange.Keep, PersonaPictureChange.Keep));
            Check(JObject.Parse(File.ReadAllText(Path.Combine(user, "mogana", "theme.json"))).Count == 0, "empty user theme over a bundled one");

            bool threw = false;
            try { store.Load("..\\x"); } catch (ArgumentException) { threw = true; }
            Check(threw, "persona IDs outside the folder are refused");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    static void ProfileSaves()
    {
        string root = Path.Combine(Path.GetTempPath(), "serene-profile-" + Guid.NewGuid().ToString("N"));
        string user = Path.Combine(root, "user");
        string bundled = Path.Combine(root, "bundled");
        try
        {
            Directory.CreateDirectory(Path.Combine(bundled, "mogana"));
            string bundledJson = """
            { "version": 1, "personaId": "mogana", "name": "もがな", "description": "同梱の文",
              "traits": { "friendliness": 0.7, "humor": 0.3 }, "searchTopics": ["刺繍", "お香"], "extra": true }
            """;
            File.WriteAllText(Path.Combine(bundled, "mogana", "persona.json"), bundledJson);
            var store = new PersonaProfileStore(user, bundled);

            PersonaProfileEditState first = store.Load("mogana");
            Check(!first.FromUserFolder && first.Bundled is not null, "starts from the bundled persona");
            Check(first.Draft.Name == "もがな" && first.Draft.Traits["humor"] == 0.3 && first.Draft.SearchTopics.SequenceEqual(new[] { "刺繍", "お香" }), "bundled values read");

            var draft = new PersonaProfileDraft("モガナ", "新しい説明", new Dictionary<string, double> { ["calmness"] = 0.456 },
                PersonaProfileEditor.ParseTopics("短歌\r\n和楽器、 料理\n\n短歌"));
            Check(draft.SearchTopics.SequenceEqual(new[] { "短歌", "和楽器", "料理", "短歌" }), "topics split by lines and commas");
            Check(store.Save("mogana", draft).Succeeded, "saved");

            JObject saved = JObject.Parse(File.ReadAllText(Path.Combine(user, "mogana", "persona.json")));
            Check((string?)saved["name"] == "モガナ" && (string?)saved["description"] == "新しい説明", "text saved");
            Check((double)saved["traits"]!["calmness"]! == 0.46 && saved["traits"]!["friendliness"] is null, "offered traits follow the page");
            Check((double)saved["traits"]!["humor"]! == 0.3, "traits the page does not offer are kept");
            Check(saved["searchTopics"]!.Select(t => (string?)t).SequenceEqual(new[] { "短歌", "和楽器", "料理" }), "duplicate topics dropped");
            Check((bool)saved["extra"]! && (string?)saved["personaId"] == "mogana" && (int)saved["version"]! == 1, "other keys kept");
            Check(File.ReadAllText(Path.Combine(bundled, "mogana", "persona.json")).Contains("同梱の文"), "bundled untouched");

            PersonaProfileEditState second = store.Load("mogana");
            Check(second.FromUserFolder && second.Draft.Name == "モガナ" && second.Bundled!.Name == "もがな", "user file wins; bundled still offered");

            // The real PersonaDocument reads what the page wrote.
            var doc = Newtonsoft.Json.JsonConvert.DeserializeObject<Serene.Agent.Core.PersonaDocument>(File.ReadAllText(Path.Combine(user, "mogana", "persona.json")), Serene.Shared.Contract.ContractJson.Settings)!;
            Check(doc.Name == "モガナ" && doc.Traits!["calmness"] == 0.46 && Serene.Agent.Core.PersonaDocument.GetValidSearchTopics(doc).Count == 3, "PersonaDocument reads it");

            var shino = store.Load("shino");
            Check(shino.Draft.Name == "shino" && shino.Bundled is null, "no file: the ID is the name");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    static void ProfileValidation()
    {
        var ok = new PersonaProfileDraft("名前", "", new Dictionary<string, double>(), Array.Empty<string>());
        Check(PersonaProfileEditor.Validate(ok).Count == 0, "minimal profile is fine");
        Check(PersonaProfileEditor.Validate(ok with { Name = "  " }).Single() == PersonaProfileEditor.ErrorName, "empty name");
        Check(PersonaProfileEditor.Validate(ok with { Name = new string('a', 41) }).Single() == PersonaProfileEditor.ErrorName, "long name");
        Check(PersonaProfileEditor.Validate(ok with { Description = new string('a', 8001) }).Single() == PersonaProfileEditor.ErrorDescription, "long description");
        Check(PersonaProfileEditor.Validate(ok with { SearchTopics = new[] { new string('a', 31) } }).Single() == PersonaProfileEditor.ErrorTopics, "long topic");
        Check(PersonaProfileEditor.Validate(ok with { SearchTopics = Enumerable.Range(0, 21).Select(i => "t" + i).ToList() }).Single() == PersonaProfileEditor.ErrorTopics, "too many topics");
        Check(SettingsStrings.Default.FormatPersonaLookError(PersonaProfileEditor.ErrorName) == SettingsStrings.Default.PersonaProfileErrorName, "error words");
    }
}
