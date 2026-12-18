#nullable enable
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Shared;

namespace Serene.Desktop;

// Persona look settings page (2026-12-15, the user's request): edits the same files PersonaLookParser reads
// (theme.json, icon.ico, face.png, background.png) in the user's persona folder. The bundled persona folder is
// never written; removing a picture only removes the user's copy, so a bundled one shows again.
// WPF-free so the regression tests can check it; Settings/PersonaLookDialog is the page.

// What the page edits. A null or empty list means "the default" (the key is left out of theme.json).
internal sealed record PersonaLookDraft(
    IReadOnlyList<string>? Gold,
    IReadOnlyList<string>? Background,
    IReadOnlyList<string>? Sidebar,
    string? Band,
    string? Outer,
    string? PowerIcon,
    string? SettingsIcon,
    string? ChatIcon,
    double BackgroundOpacity)
{
    public static PersonaLookDraft Empty { get; } =
        new(null, null, null, null, null, null, null, null, PersonaLookSpec.DefaultBackgroundOpacity);
}

internal enum PersonaPictureChangeKind { Keep, Replace, Remove }

// Replace carries the file's new bytes (already converted: .ico for the icon, .png for the others).
internal sealed record PersonaPictureChange(PersonaPictureChangeKind Kind, byte[]? Bytes = null)
{
    public static PersonaPictureChange Keep { get; } = new(PersonaPictureChangeKind.Keep);
    public static PersonaPictureChange Remove { get; } = new(PersonaPictureChangeKind.Remove);
    public static PersonaPictureChange Replace(byte[] bytes) => new(PersonaPictureChangeKind.Replace, bytes);
}

internal sealed record PersonaLookSaveRequest(
    PersonaLookDraft Draft,
    PersonaPictureChange Icon,
    PersonaPictureChange Face,
    PersonaPictureChange BackgroundImage);

internal sealed record PersonaLookSaveResult(bool Succeeded, IReadOnlyList<string> Errors)
{
    public static PersonaLookSaveResult Ok { get; } = new(true, Array.Empty<string>());
    public static PersonaLookSaveResult Fail(params string[] errors) => new(false, errors);
}

// Where each picture comes from now: the user's folder, the bundled persona, or nowhere.
internal enum PersonaPictureSource { None, User, Bundled }

internal sealed record PersonaPictureState(PersonaPictureSource Source, string? Path);

internal sealed record PersonaLookEditState(
    string PersonaId,
    PersonaLookDraft Draft,
    PersonaPictureState Icon,
    PersonaPictureState Face,
    PersonaPictureState BackgroundImage);

// Ready-made colour themes and icon shapes for the page. Colours follow theme.json (see PersonaLookParser).
internal sealed record PersonaColorPreset(
    string Id,
    IReadOnlyList<string> Gold,
    IReadOnlyList<string> Background,
    IReadOnlyList<string> Sidebar,
    string Band,
    string Outer);

internal sealed record PersonaIconShape(string Id, string PathData);

internal static class PersonaLookPresets
{
    // The default theme is "no colour keys"; these are the other choices. All dark: a light theme waits for the
    // room's light colour decision.
    public static IReadOnlyList<PersonaColorPreset> Colors { get; } = new[]
    {
        new PersonaColorPreset("yozakura",
            new[] { "#FFF1F5", "#E8B4C8", "#C98AA6" }, new[] { "#22161D", "#140C12" }, new[] { "#2E1F28", "#1F141B" },
            "#26181F", "#0C070A"),
        new PersonaColorPreset("deepsea",
            new[] { "#F1FAFF", "#A8CBE0", "#7FA6C2" }, new[] { "#131B24", "#0B1118" }, new[] { "#1C2733", "#131B24" },
            "#16202A", "#070B0F"),
        new PersonaColorPreset("forest",
            new[] { "#F7FBEF", "#C3D3A6", "#9AB27E" }, new[] { "#171D16", "#0E130D" }, new[] { "#222A20", "#171D16" },
            "#1A2118", "#080B07"),
        new PersonaColorPreset("silver",
            new[] { "#FFFFFF", "#D6D9DE", "#9EA4AD" }, new[] { "#1A1B1F", "#101114" }, new[] { "#25272C", "#1A1B1F" },
            "#1E1F24", "#08090B"),
    };

    // 24×24 shapes drawn as lines. Any of them may be used for the power, settings or chat icon.
    public static IReadOnlyList<PersonaIconShape> Shapes { get; } = new[]
    {
        new PersonaIconShape("moon", "M15.5,3.5 A8.5,8.5 0 1 0 20.5,15 A7,7 0 0 1 15.5,3.5 Z"),
        new PersonaIconShape("star", "M12,3 L14.6,9.2 L21,9.6 L16,13.8 L17.6,20.4 L12,16.8 L6.4,20.4 L8,13.8 L3,9.6 L9.4,9.2 Z"),
        new PersonaIconShape("heart", "M12,20 C5,15 3,11.5 3,8.5 A4.5,4.5 0 0 1 12,6.5 A4.5,4.5 0 0 1 21,8.5 C21,11.5 19,15 12,20 Z"),
        new PersonaIconShape("sparkle", "M12,3 L13.8,10.2 L21,12 L13.8,13.8 L12,21 L10.2,13.8 L3,12 L10.2,10.2 Z"),
        new PersonaIconShape("sliders", "M4,7 L20,7 M4,12 L20,12 M4,17 L20,17 M9,5 L9,9 M15,10 L15,14 M7,15 L7,19"),
        new PersonaIconShape("roundBubble", "M12,4 C16.97,4 21,7.13 21,11 C21,14.87 16.97,18 12,18 C10.9,18 9.9,17.85 8.95,17.57 L4.5,20 L5.6,16.2 C4,14.95 3,13.07 3,11 C3,7.13 7.03,4 12,4 Z"),
        new PersonaIconShape("letter", "M3.5,6 L20.5,6 L20.5,18 L3.5,18 Z M3.5,6 L12,12.5 L20.5,6"),
    };

    // The preset whose colours equal the draft's, "default" when the draft has no colours, else null (custom).
    public static string? MatchColors(PersonaLookDraft draft)
    {
        if (IsEmpty(draft.Gold) && IsEmpty(draft.Background) && IsEmpty(draft.Sidebar) &&
            string.IsNullOrEmpty(draft.Band) && string.IsNullOrEmpty(draft.Outer))
            return "default";
        foreach (PersonaColorPreset p in Colors)
        {
            if (Same(draft.Gold, p.Gold) && Same(draft.Background, p.Background) && Same(draft.Sidebar, p.Sidebar) &&
                Eq(draft.Band, p.Band) && Eq(draft.Outer, p.Outer))
                return p.Id;
        }
        return null;
    }

    // "default" for null, the shape's ID when the path is one of ours, else null (custom path data).
    public static string? MatchShape(string? pathData)
    {
        if (string.IsNullOrWhiteSpace(pathData)) return "default";
        return Shapes.FirstOrDefault(s => string.Equals(s.PathData, pathData.Trim(), StringComparison.Ordinal))?.Id;
    }

    private static bool IsEmpty(IReadOnlyList<string>? list) => list is null || list.Count == 0;
    private static bool Same(IReadOnlyList<string>? a, IReadOnlyList<string> b) => a is not null && a.Count == b.Count && a.Zip(b).All(x => Eq(x.First, x.Second));
    private static bool Eq(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

internal static class PersonaLookEditor
{
    public const string IconFileName = CharacterIconResolver.PersonaIconFileName;

    // Error keys returned by Validate; the page turns them into words (SettingsStrings.FormatPersonaLookError).
    public const string ErrorGold = "gold";
    public const string ErrorBackground = "background";
    public const string ErrorSidebar = "sidebar";
    public const string ErrorBand = "band";
    public const string ErrorOuter = "outer";
    public const string ErrorPowerIcon = "icons.power";
    public const string ErrorSettingsIcon = "icons.settings";
    public const string ErrorChatIcon = "icons.chat";
    public const string ErrorSaveFailed = "save";

    // Reads the page's values from a theme.json object. Values are taken as written (even bad ones) so the page can
    // show them and say what is wrong, instead of silently dropping them.
    public static PersonaLookDraft ReadDraft(JObject? theme)
    {
        if (theme is null) return PersonaLookDraft.Empty;
        JObject? icons = theme["icons"] as JObject;
        double opacity = PersonaLookSpec.DefaultBackgroundOpacity;
        if (theme["backgroundOpacity"] is JValue { Type: JTokenType.Float or JTokenType.Integer } value)
            opacity = Math.Clamp((double)value, 0, 1);
        return new PersonaLookDraft(
            ReadList(theme["gold"]),
            ReadList(theme["background"]),
            ReadList(theme["sidebar"]),
            ReadText(theme["band"]),
            ReadText(theme["outer"]),
            ReadText(icons?["power"]),
            ReadText(icons?["settings"]),
            ReadText(icons?["chat"]),
            opacity);
    }

    // Same limits as PersonaLookParser: gold 2-4 colours, background and sidebar 1-4, colours like #RRGGBB(AA),
    // icon shapes as path data. Empty means "default" and is always fine.
    public static IReadOnlyList<string> Validate(PersonaLookDraft draft)
    {
        var errors = new List<string>();
        if (!ValidColors(draft.Gold, 2)) errors.Add(ErrorGold);
        if (!ValidColors(draft.Background, 1)) errors.Add(ErrorBackground);
        if (!ValidColors(draft.Sidebar, 1)) errors.Add(ErrorSidebar);
        if (!ValidColor(draft.Band)) errors.Add(ErrorBand);
        if (!ValidColor(draft.Outer)) errors.Add(ErrorOuter);
        if (!ValidPath(draft.PowerIcon)) errors.Add(ErrorPowerIcon);
        if (!ValidPath(draft.SettingsIcon)) errors.Add(ErrorSettingsIcon);
        if (!ValidPath(draft.ChatIcon)) errors.Add(ErrorChatIcon);
        return errors;
    }

    // Writes the draft into a copy of theme.json. Keys the page does not edit are kept; keys set back to the default
    // are removed. faceChanged / backgroundChanged drop "face" / "backgroundImage", so the new face.png and
    // background.png (or none) are what the parser finds.
    public static JObject ApplyDraft(JObject? original, PersonaLookDraft draft, bool faceChanged, bool backgroundChanged)
    {
        var theme = original is null ? new JObject() : (JObject)original.DeepClone();
        SetList(theme, "gold", draft.Gold);
        SetList(theme, "background", draft.Background);
        SetList(theme, "sidebar", draft.Sidebar);
        SetText(theme, "band", draft.Band);
        SetText(theme, "outer", draft.Outer);

        var icons = theme["icons"] as JObject ?? new JObject();
        SetText(icons, "power", draft.PowerIcon);
        SetText(icons, "settings", draft.SettingsIcon);
        SetText(icons, "chat", draft.ChatIcon);
        if (icons.HasValues) theme["icons"] = icons; else theme.Remove("icons");

        if (Math.Abs(draft.BackgroundOpacity - PersonaLookSpec.DefaultBackgroundOpacity) < 0.005)
            theme.Remove("backgroundOpacity");
        else
            theme["backgroundOpacity"] = Math.Round(Math.Clamp(draft.BackgroundOpacity, 0, 1), 2);

        if (faceChanged) theme.Remove("face");
        if (backgroundChanged) theme.Remove("backgroundImage");
        return theme;
    }

    private static List<string>? ReadList(JToken? token) => token switch
    {
        null => null,
        JArray array => array.Select(t => t.Type == JTokenType.String ? ((string?)t ?? string.Empty).Trim() : t.ToString()).ToList(),
        _ => new List<string> { token.Type == JTokenType.String ? ((string?)token ?? string.Empty).Trim() : token.ToString() },
    };

    private static string? ReadText(JToken? token) =>
        token is null ? null : token.Type == JTokenType.String ? ((string?)token)?.Trim() : token.ToString();

    private static bool ValidColors(IReadOnlyList<string>? colors, int min) =>
        colors is null || colors.Count == 0 || (colors.Count >= min && colors.Count <= 4 && colors.All(PersonaLookParser.IsColor));

    private static bool ValidColor(string? color) => string.IsNullOrEmpty(color) || PersonaLookParser.IsColor(color);
    private static bool ValidPath(string? path) => string.IsNullOrWhiteSpace(path) || PersonaLookParser.IsIconPath(path.Trim());

    private static void SetList(JObject obj, string key, IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0) obj.Remove(key);
        else obj[key] = new JArray(values.Select(v => (object)v.Trim()).ToArray());
    }

    private static void SetText(JObject obj, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) obj.Remove(key);
        else obj[key] = value.Trim();
    }
}

// Reads and writes a persona's look files.
internal sealed class PersonaLookStore
{
    private readonly string userPersonasDirectory;
    private readonly string? bundledPersonasDirectory;

    public PersonaLookStore(string userPersonasDirectory, string? bundledPersonasDirectory)
    {
        this.userPersonasDirectory = Path.GetFullPath(userPersonasDirectory);
        this.bundledPersonasDirectory = bundledPersonasDirectory;
    }

    public PersonaLookEditState Load(string personaId, Action<string>? log = null)
    {
        PersonaStore.ValidatePersonaId(personaId);
        PersonaLookDraft draft = PersonaLookEditor.ReadDraft(ReadTheme(personaId, log));
        PersonaLookSpec spec = PersonaLookParser.Load(personaId, userPersonasDirectory, bundledPersonasDirectory);
        return new PersonaLookEditState(
            personaId,
            draft,
            Picture(personaId, PersonaLookEditor.IconFileName),
            // The parser falls back to icon.ico for the face; the page shows that as "no face picture".
            string.Equals(Path.GetFileName(spec.FacePath), PersonaLookEditor.IconFileName, StringComparison.OrdinalIgnoreCase)
                ? new PersonaPictureState(PersonaPictureSource.None, null)
                : PictureOf(spec.FacePath),
            PictureOf(spec.BackgroundImagePath));
    }

    public PersonaLookSaveResult Save(string personaId, PersonaLookSaveRequest request, Action<string>? log = null)
    {
        PersonaStore.ValidatePersonaId(personaId);
        IReadOnlyList<string> errors = PersonaLookEditor.Validate(request.Draft);
        if (errors.Count > 0) return new PersonaLookSaveResult(false, errors);

        string directory = UserDirectory(personaId);
        try
        {
            Directory.CreateDirectory(directory);
            ApplyPicture(Path.Combine(directory, PersonaLookEditor.IconFileName), request.Icon);
            ApplyPicture(Path.Combine(directory, PersonaLookParser.FaceFileName), request.Face);
            ApplyPicture(Path.Combine(directory, PersonaLookParser.BackgroundFileName), request.BackgroundImage);

            JObject theme = PersonaLookEditor.ApplyDraft(
                ReadTheme(personaId, log),
                request.Draft,
                faceChanged: request.Face.Kind != PersonaPictureChangeKind.Keep,
                backgroundChanged: request.BackgroundImage.Kind != PersonaPictureChangeKind.Keep);
            string themePath = Path.Combine(directory, PersonaLookParser.ThemeFileName);
            bool bundledTheme = !string.IsNullOrEmpty(bundledPersonasDirectory) &&
                File.Exists(Path.Combine(bundledPersonasDirectory, personaId, PersonaLookParser.ThemeFileName));
            if (theme.HasValues || bundledTheme)
                // An empty file still matters when a bundled theme exists: it is what turns that theme off.
                AtomicFile.WriteText(themePath, theme.ToString(Formatting.Indented) + Environment.NewLine);
            else if (File.Exists(themePath))
                // Back to the default with nothing underneath: no file at all, as before the first save.
                File.Delete(themePath);
            return PersonaLookSaveResult.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"PersonaLook could not save '{personaId}' ({ex.GetType().Name}).");
            return PersonaLookSaveResult.Fail(PersonaLookEditor.ErrorSaveFailed);
        }
    }

    // The user's theme.json, else the bundled one (so a first save starts from what is shown now).
    private JObject? ReadTheme(string personaId, Action<string>? log)
    {
        string? path = PersonaLookParser.FindFile(PersonaLookParser.ThemeFileName, personaId, userPersonasDirectory, bundledPersonasDirectory);
        if (path is null) return null;
        try { return JToken.Parse(File.ReadAllText(path)) as JObject; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log?.Invoke($"PersonaLook {PersonaLookParser.ThemeFileName} of '{personaId}' could not be read ({ex.GetType().Name}).");
            return null;
        }
    }

    private string UserDirectory(string personaId)
    {
        string directory = Path.GetFullPath(Path.Combine(userPersonasDirectory, personaId));
        string prefix = userPersonasDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!directory.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Invalid personaId '{personaId}'.", nameof(personaId));
        return directory;
    }

    private PersonaPictureState Picture(string personaId, string fileName) =>
        PictureOf(PersonaLookParser.FindFile(fileName, personaId, userPersonasDirectory, bundledPersonasDirectory));

    private PersonaPictureState PictureOf(string? path)
    {
        if (path is null) return new PersonaPictureState(PersonaPictureSource.None, null);
        string full = Path.GetFullPath(path);
        string prefix = userPersonasDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        bool user = full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        return new PersonaPictureState(user ? PersonaPictureSource.User : PersonaPictureSource.Bundled, full);
    }

    private static void ApplyPicture(string path, PersonaPictureChange change)
    {
        switch (change.Kind)
        {
            case PersonaPictureChangeKind.Replace when change.Bytes is { Length: > 0 } bytes:
                AtomicFile.WriteBytes(path, bytes);
                break;
            case PersonaPictureChangeKind.Remove:
                if (File.Exists(path)) File.Delete(path);
                break;
        }
    }
}
