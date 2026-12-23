#nullable enable
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Serene.Desktop;

// Persona look (2026-12-15, the user's request): each persona can change the chat window's colours, its background
// image, the face beside its replies and the shapes of the power / settings / chat icons, the same way icon.ico
// changes the app icon. Everything comes from the persona folder (the user's first, then the bundled one):
//   theme.json       colours, icon shapes, background opacity (all optional; see PersonaLookParser)
//   face.png         the face beside replies (else the persona's icon.ico)
//   background.png   a faint image behind the conversations
// This file is WPF-free so the regression tests can check it; MainWindow.PersonaLook turns it into brushes.
internal sealed record PersonaLookSpec(
    IReadOnlyList<string>? Gold,
    IReadOnlyList<string>? Background,
    IReadOnlyList<string>? Sidebar,
    string? Band,
    string? Outer,
    string? PowerIcon,
    string? SettingsIcon,
    string? ChatIcon,
    string? FacePath,
    string? BackgroundImagePath,
    double BackgroundOpacity)
{
    public static PersonaLookSpec Default { get; } = new(null, null, null, null, null, null, null, null, null, null, DefaultBackgroundOpacity);
    public const double DefaultBackgroundOpacity = 0.18;
}

internal static class PersonaLookParser
{
    public const string ThemeFileName = "theme.json";
    public const string FaceFileName = "face.png";
    public const string BackgroundFileName = "background.png";

    private static readonly Regex ColorPattern = new("^#(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$", RegexOptions.CultureInvariant);
    // Path mini-language only (commands, numbers, separators); no other markup can reach the XAML parser.
    private static readonly Regex PathPattern = new("^[MmLlHhVvCcSsQqTtAaZzF0-9.,+\\-eE \\t]{1,4000}$", RegexOptions.CultureInvariant);

    // Finds a persona file: the user's persona folder first, then the bundled one. Only plain file names.
    public static string? FindFile(string fileName, string personaId, string userPersonasDirectory, string? bundledPersonasDirectory)
    {
        if (!IsPlainFileName(fileName) || !PersonaStore.IsValidPersonaId(personaId)) return null;
        string user = Path.Combine(userPersonasDirectory, personaId, fileName);
        if (File.Exists(user)) return user;
        if (string.IsNullOrEmpty(bundledPersonasDirectory)) return null;
        string bundled = Path.Combine(bundledPersonasDirectory, personaId, fileName);
        return File.Exists(bundled) ? bundled : null;
    }

    public static PersonaLookSpec Load(string personaId, string userPersonasDirectory, string? bundledPersonasDirectory, Action<string>? log = null)
    {
        JObject? theme = null;
        string? themePath = FindFile(ThemeFileName, personaId, userPersonasDirectory, bundledPersonasDirectory);
        if (themePath is not null)
        {
            try { theme = JToken.Parse(File.ReadAllText(themePath)) as JObject; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                log?.Invoke($"{ThemeFileName} of '{personaId}' could not be read ({ex.GetType().Name}); using the default look.");
            }
        }
        return Parse(theme, fileName => FindFile(fileName, personaId, userPersonasDirectory, bundledPersonasDirectory), log);
    }

    // theme.json (every key optional; a bad value is skipped and logged, the rest still applies):
    //   { "gold": ["#FBF7F3", "#CDB6A4", "#B8977E"],  lines, icons and titles (2-4 colours, top-left → bottom-right)
    //     "background": ["#1F181D", "#130E14"],          the conversations (1-4 colours)
    //     "sidebar": ["#2C252C", "#201920"],             the sidebar (1-4 colours)
    //     "band": "#241C23", "outer": "#0B080B",         top band, the frame's outer ring
    //     "icons": { "power": "M...", "settings": "M...", "chat": "M..." },  24×24 path data, drawn as lines
    //     "face": "face.png", "backgroundImage": "background.png", "backgroundOpacity": 0.18 }
    public static PersonaLookSpec Parse(JObject? theme, Func<string, string?> findFile, Action<string>? log = null)
    {
        theme ??= new JObject();
        string? face = findFile(ReadFileName(theme, "face", log) ?? FaceFileName)
            ?? findFile(CharacterIconResolver.PersonaIconFileName);
        string? background = findFile(ReadFileName(theme, "backgroundImage", log) ?? BackgroundFileName);
        double opacity = PersonaLookSpec.DefaultBackgroundOpacity;
        if (theme["backgroundOpacity"] is JValue { Type: JTokenType.Float or JTokenType.Integer } value)
            opacity = Math.Clamp((double)value, 0, 1);

        JObject? icons = theme["icons"] as JObject;
        return new PersonaLookSpec(
            ReadColors(theme, "gold", 2, log),
            ReadColors(theme, "background", 1, log),
            ReadColors(theme, "sidebar", 1, log),
            ReadColor(theme, "band", log),
            ReadColor(theme, "outer", log),
            ReadPath(icons, "power", log),
            ReadPath(icons, "settings", log),
            ReadPath(icons, "chat", log),
            face,
            background,
            opacity);
    }

    public static bool IsColor(string? value) => value is not null && ColorPattern.IsMatch(value);
    public static bool IsIconPath(string? value)
    {
        if (value is null || !PathPattern.IsMatch(value)) return false;
        string trimmed = value.TrimStart();
        return trimmed.Length > 0 && char.IsLetter(trimmed[0]);
    }

    private static bool IsPlainFileName(string fileName) =>
        !string.IsNullOrWhiteSpace(fileName) &&
        fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        fileName != "." && fileName != "..";

    private static string? ReadFileName(JObject theme, string key, Action<string>? log)
    {
        if (theme[key] is not JValue { Type: JTokenType.String } value) return null;
        string name = ((string)value!).Trim();
        if (IsPlainFileName(name)) return name;
        log?.Invoke($"{ThemeFileName}: '{key}' must be a file name in the persona folder; ignored.");
        return null;
    }

    private static string? ReadColor(JObject theme, string key, Action<string>? log)
    {
        if (theme[key] is null) return null;
        string? value = theme[key]!.Type == JTokenType.String ? (string?)theme[key] : null;
        if (IsColor(value)) return value;
        log?.Invoke($"{ThemeFileName}: '{key}' is not a colour like #RRGGBB; ignored.");
        return null;
    }

    private static IReadOnlyList<string>? ReadColors(JObject theme, string key, int min, Action<string>? log)
    {
        JToken? token = theme[key];
        if (token is null) return null;
        List<string?> values = token is JArray array
            ? array.Select(t => t.Type == JTokenType.String ? (string?)t : null).ToList()
            : new List<string?> { token.Type == JTokenType.String ? (string?)token : null };
        if (values.Count >= min && values.Count <= 4 && values.All(IsColor)) return values.Select(v => v!).ToList();
        log?.Invoke($"{ThemeFileName}: '{key}' needs {min}-4 colours like #RRGGBB; ignored.");
        return null;
    }

    private static string? ReadPath(JObject? icons, string key, Action<string>? log)
    {
        if (icons?[key] is null) return null;
        string? value = icons[key]!.Type == JTokenType.String ? ((string?)icons[key])?.Trim() : null;
        if (IsIconPath(value)) return value;
        log?.Invoke($"{ThemeFileName}: icons.{key} is not path data (M, L, C, A, Z and numbers); ignored.");
        return null;
    }
}
