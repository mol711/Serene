#nullable enable
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Shared;

namespace Serene.Desktop;

// Persona settings page (2026-12-15, the user's request): the persona's name, description, traits and search topics,
// written to persona.json in the user's persona folder (message-contract 5.4). The bundled persona.json is never
// written. Keys the page does not edit (version, personaId, anything else) are kept. Agent Core reads persona.json at
// session.start, so MainWindow asks AgentCoordinator to start the persona again after a save.
// WPF-free so the regression tests can check it.

// Traits the page offers (0-1). Others already in persona.json are kept as they are.
internal static class PersonaTraitKeys
{
    public static IReadOnlyList<string> All { get; } = new[] { "friendliness", "calmness", "curiosity", "energy", "politeness" };
}

internal sealed record PersonaProfileDraft(
    string Name,
    string Description,
    IReadOnlyDictionary<string, double> Traits,
    IReadOnlyList<string> SearchTopics);

internal sealed record PersonaProfileEditState(
    PersonaProfileDraft Draft,
    bool FromUserFolder,
    PersonaProfileDraft? Bundled);

internal static class PersonaProfileEditor
{
    public const string FileName = "persona.json";
    public const int MaxNameLength = 40;
    public const int MaxDescriptionLength = 8000;

    public const string ErrorName = "profile.name";
    public const string ErrorDescription = "profile.description";
    public const string ErrorTopics = "profile.searchTopics";
    public const string ErrorSaveFailed = "profile.save";

    public static PersonaProfileDraft ReadDraft(JObject? persona)
    {
        persona ??= new JObject();
        var traits = new Dictionary<string, double>(StringComparer.Ordinal);
        if (persona["traits"] is JObject traitObject)
        {
            foreach (JProperty property in traitObject.Properties())
            {
                if (property.Value.Type is JTokenType.Float or JTokenType.Integer)
                    traits[property.Name] = Math.Clamp((double)property.Value, 0, 1);
            }
        }
        var topics = persona["searchTopics"] is JArray array
            ? array.Where(t => t.Type == JTokenType.String).Select(t => ((string?)t ?? string.Empty).Trim()).Where(t => t.Length > 0).ToList()
            : new List<string>();
        return new PersonaProfileDraft(
            persona["name"]?.Type == JTokenType.String ? ((string?)persona["name"] ?? string.Empty).Trim() : string.Empty,
            persona["description"]?.Type == JTokenType.String ? (string?)persona["description"] ?? string.Empty : string.Empty,
            traits,
            topics);
    }

    // Splits the topics box (one per line; commas also separate) into a list, empty lines dropped.
    public static IReadOnlyList<string> ParseTopics(string? text) =>
        (text ?? string.Empty)
            .Split(new[] { '\r', '\n', ',', '、' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .ToList();

    // Name is required (the chat shows it); topics follow PersonaDocument's limits so none is silently dropped.
    public static IReadOnlyList<string> Validate(PersonaProfileDraft draft)
    {
        var errors = new List<string>();
        string name = draft.Name.Trim();
        if (name.Length == 0 || name.Length > MaxNameLength || name.Any(char.IsControl)) errors.Add(ErrorName);
        if (draft.Description.Length > MaxDescriptionLength) errors.Add(ErrorDescription);
        if (draft.SearchTopics.Count > PersonaDocument.MaxSearchTopics ||
            draft.SearchTopics.Any(t => t.Length > PersonaDocument.MaxSearchTopicLength || t.Any(char.IsControl)))
            errors.Add(ErrorTopics);
        return errors;
    }

    public static JObject ApplyDraft(JObject? original, string personaId, PersonaProfileDraft draft)
    {
        var persona = original is null ? new JObject() : (JObject)original.DeepClone();
        if (persona["version"] is null) persona["version"] = 1;
        persona["personaId"] = personaId;
        persona["name"] = draft.Name.Trim();
        persona["description"] = draft.Description.Trim();

        // Offered traits follow the page (absent = not used); others in the file stay.
        var traits = persona["traits"] as JObject ?? new JObject();
        foreach (string key in PersonaTraitKeys.All) traits.Remove(key);
        foreach (string key in PersonaTraitKeys.All)
        {
            if (draft.Traits.TryGetValue(key, out double value))
                traits[key] = Math.Round(Math.Clamp(value, 0, 1), 2);
        }
        if (traits.HasValues) persona["traits"] = traits; else persona.Remove("traits");

        var topics = draft.SearchTopics.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (topics.Count > 0) persona["searchTopics"] = new JArray(topics.Cast<object>().ToArray());
        else persona.Remove("searchTopics");
        return persona;
    }
}

internal sealed class PersonaProfileStore
{
    private readonly string userPersonasDirectory;
    private readonly string? bundledPersonasDirectory;

    public PersonaProfileStore(string userPersonasDirectory, string? bundledPersonasDirectory)
    {
        this.userPersonasDirectory = Path.GetFullPath(userPersonasDirectory);
        this.bundledPersonasDirectory = bundledPersonasDirectory;
    }

    public PersonaProfileEditState Load(string personaId, Action<string>? log = null)
    {
        string userPath = UserPath(personaId);
        JObject? user = ReadObject(userPath, log);
        JObject? bundled = BundledPath(personaId) is { } bundledPath ? ReadObject(bundledPath, log) : null;
        PersonaProfileDraft? bundledDraft = bundled is null ? null : PersonaProfileEditor.ReadDraft(bundled);
        PersonaProfileDraft draft = user is not null ? PersonaProfileEditor.ReadDraft(user) : bundledDraft ?? PersonaProfileEditor.ReadDraft(null);
        if (draft.Name.Length == 0) draft = draft with { Name = personaId };
        return new PersonaProfileEditState(draft, user is not null, bundledDraft);
    }

    public PersonaLookSaveResult Save(string personaId, PersonaProfileDraft draft, Action<string>? log = null)
    {
        IReadOnlyList<string> errors = PersonaProfileEditor.Validate(draft);
        if (errors.Count > 0) return new PersonaLookSaveResult(false, errors);
        string userPath = UserPath(personaId);
        try
        {
            JObject? original = ReadObject(userPath, log) ?? (BundledPath(personaId) is { } bundledPath ? ReadObject(bundledPath, log) : null);
            JObject persona = PersonaProfileEditor.ApplyDraft(original, personaId, draft);
            AtomicFile.WriteText(userPath, persona.ToString(Formatting.Indented) + Environment.NewLine);
            return PersonaLookSaveResult.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"PersonaProfile could not save '{personaId}' ({ex.GetType().Name}).");
            return PersonaLookSaveResult.Fail(PersonaProfileEditor.ErrorSaveFailed);
        }
    }

    private string UserPath(string personaId)
    {
        PersonaStore.ValidatePersonaId(personaId);
        string directory = Path.GetFullPath(Path.Combine(userPersonasDirectory, personaId));
        string prefix = userPersonasDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!directory.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Invalid personaId '{personaId}'.", nameof(personaId));
        return Path.Combine(directory, PersonaProfileEditor.FileName);
    }

    private string? BundledPath(string personaId)
    {
        if (string.IsNullOrEmpty(bundledPersonasDirectory)) return null;
        string path = Path.Combine(bundledPersonasDirectory, personaId, PersonaProfileEditor.FileName);
        return File.Exists(path) ? path : null;
    }

    private static JObject? ReadObject(string path, Action<string>? log)
    {
        if (!File.Exists(path)) return null;
        try { return JToken.Parse(File.ReadAllText(path, Encoding.UTF8)) as JObject; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log?.Invoke($"PersonaProfile {Path.GetFileName(path)} could not be read ({ex.GetType().Name}).");
            return null;
        }
    }
}
