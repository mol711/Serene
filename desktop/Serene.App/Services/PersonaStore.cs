#nullable enable
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Shared;
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal sealed record PersonaOptionInfo(string PersonaId, string DisplayName);

// Manages %LOCALAPPDATA%\Serene\personas\<personaId>\ (message-contract 5.4).
// Copies bundled persona.json when missing and provides read-only views of persona metadata and conversations.json for UI display.
internal sealed class PersonaStore
{
    public const string DefaultPersonaId = "mogana";

    private sealed class ConversationFileReadModel
    {
        public List<ConversationEntry>? Entries { get; set; }
    }

    private const string FallbackPersonaJson = """
        {
          "version": 1,
          "personaId": "mogana",
          "name": "もがな",
          "description": "（仮）部屋で穏やかに過ごしながら、作業や雑談に付き合ってくれるパートナー。",
          "traits": {
            "friendliness": 0.8,
            "calmness": 0.7,
            "curiosity": 0.6
          },
          "searchTopics": [
            "刺繍",
            "お香",
            "香時計",
            "短歌",
            "和楽器",
            "和食"
          ]
        }
        """;

    private readonly string settingsDirectory;
    private readonly string? bundledPersonasDirectory;

    public PersonaStore(string settingsDirectory, string? bundledPersonasDirectory = null)
    {
        this.settingsDirectory = Path.GetFullPath(settingsDirectory);
        this.bundledPersonasDirectory = bundledPersonasDirectory
            ?? Path.Combine(AppContext.BaseDirectory, "Assets", "Personas");
    }

    public string PersonasDirectory => Path.GetFullPath(Path.Combine(settingsDirectory, "personas"));

    public IReadOnlyList<PersonaOptionInfo> ListAvailablePersonas(IEnumerable<string>? extraPersonaIds = null)
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddIfValid(string? candidate)
        {
            string trimmed = (candidate ?? string.Empty).Trim();
            if (IsValidPersonaId(trimmed) && seen.Add(trimmed))
                ids.Add(trimmed);
        }

        AddIfValid(DefaultPersonaId);
        AddIfValid("shino");

        if (!string.IsNullOrEmpty(bundledPersonasDirectory) && Directory.Exists(bundledPersonasDirectory))
        {
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(bundledPersonasDirectory).OrderBy(d => d, StringComparer.Ordinal))
                    AddIfValid(Path.GetFileName(dir));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        string userRoot = PersonasDirectory;
        if (Directory.Exists(userRoot))
        {
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(userRoot).OrderBy(d => d, StringComparer.Ordinal))
                    AddIfValid(Path.GetFileName(dir));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        if (extraPersonaIds is not null)
        {
            foreach (string extra in extraPersonaIds)
                AddIfValid(extra);
        }

        var result = new List<PersonaOptionInfo>(ids.Count);
        foreach (string id in ids)
        {
            string? name = LoadPersonaNameOrBundled(id);
            string displayName = string.IsNullOrWhiteSpace(name) ? id : name;
            result.Add(new PersonaOptionInfo(id, displayName));
        }
        return result;
    }

    private string? LoadPersonaNameOrBundled(string personaId)
    {
        string? userName = LoadPersonaName(personaId);
        if (!string.IsNullOrWhiteSpace(userName))
            return userName;

        if (!string.IsNullOrEmpty(bundledPersonasDirectory))
        {
            string bundledPath = Path.Combine(bundledPersonasDirectory, personaId, "persona.json");
            if (File.Exists(bundledPath))
            {
                try
                {
                    string json = File.ReadAllText(bundledPath, Encoding.UTF8);
                    var token = JToken.Parse(json);
                    if (token is JObject obj &&
                        obj.TryGetValue("name", StringComparison.Ordinal, out JToken? nameToken) &&
                        nameToken.Type == JTokenType.String)
                    {
                        string? name = (string?)nameToken;
                        if (!string.IsNullOrWhiteSpace(name))
                            return name.Trim();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            }
        }
        return null;
    }

    public static bool IsValidPersonaId(string? personaId)
    {
        if (string.IsNullOrWhiteSpace(personaId)) return false;
        if (string.Equals(personaId, ".", StringComparison.Ordinal)) return false;
        if (personaId.Contains("..", StringComparison.Ordinal)) return false;
        if (personaId.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) return false;
        if (personaId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return true;
    }

    public static void ValidatePersonaId(string personaId)
    {
        if (!IsValidPersonaId(personaId))
            throw new ArgumentException($"Invalid personaId '{personaId}'.", nameof(personaId));
    }

    public string EnsurePersonaDirectory(string personaId = DefaultPersonaId)
    {
        string targetDir = ResolvePersonaDirectory(personaId);
        Directory.CreateDirectory(targetDir);
        string personaFile = Path.Combine(targetDir, "persona.json");
        if (!File.Exists(personaFile))
        {
            string sourceJson = LoadBundledPersonaJson(personaId);
            AtomicFile.WriteText(personaFile, sourceJson);
        }
        return targetDir;
    }

    // Read-only lookup of persona.json (name/description/traits) for System Core consumers; returns null when unavailable.
    public PersonaDocument? LoadPersonaDocument(string personaId = DefaultPersonaId)
    {
        if (!IsValidPersonaId(personaId)) return null;

        string userPath = Path.Combine(ResolvePersonaDirectory(personaId), "persona.json");
        PersonaDocument? doc = TryDeserializePersonaFile(userPath);
        if (doc is not null) return doc;

        if (!string.IsNullOrEmpty(bundledPersonasDirectory))
        {
            string bundledPath = Path.Combine(bundledPersonasDirectory, personaId, "persona.json");
            doc = TryDeserializePersonaFile(bundledPath);
            if (doc is not null) return doc;
        }
        return null;
    }

    private static PersonaDocument? TryDeserializePersonaFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonConvert.DeserializeObject<PersonaDocument>(json, ContractJson.Settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // Read-only lookup of persona.json "name" for chat UI display; returns null when unavailable.
    public string? LoadPersonaName(string personaId = DefaultPersonaId)
    {
        string targetDir = ResolvePersonaDirectory(personaId);
        string path = Path.Combine(targetDir, "persona.json");
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            var token = JToken.Parse(json);
            if (token is JObject obj &&
                obj.TryGetValue("name", StringComparison.Ordinal, out JToken? nameToken) &&
                nameToken.Type == JTokenType.String)
            {
                string? name = (string?)nameToken;
                return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // Resolves the AI display name for chat UI: persona.json "name" first, then strings fallback.
    public string ResolveAssistantDisplayName(string personaId, ChatStrings? strings = null)
    {
        ChatStrings s = strings ?? ChatStrings.Default;
        string? personaName = LoadPersonaName(personaId);
        return string.IsNullOrWhiteSpace(personaName) ? s.SenderAssistant : personaName;
    }

    // Read-only copy of conversation history for UI display; Agent Core remains the sole writer (message-contract 5.4).
    public IReadOnlyList<ConversationEntry> LoadConversationDisplayCopy(string personaId = DefaultPersonaId)
    {
        string targetDir = ResolvePersonaDirectory(personaId);
        string path = Path.Combine(targetDir, "conversations.json");
        if (!File.Exists(path)) return Array.Empty<ConversationEntry>();
        try
        {
            string json = File.ReadAllText(path);
            var file = JsonConvert.DeserializeObject<ConversationFileReadModel>(json, ContractJson.Settings);
            return file?.Entries ?? new List<ConversationEntry>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Array.Empty<ConversationEntry>();
        }
    }

    private string ResolvePersonaDirectory(string personaId)
    {
        ValidatePersonaId(personaId);
        string personasRoot = Path.GetFullPath(Path.Combine(settingsDirectory, "personas"));
        string targetDir = Path.GetFullPath(Path.Combine(personasRoot, personaId));
        string prefix = personasRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!targetDir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Invalid personaId '{personaId}'.", nameof(personaId));
        return targetDir;
    }

    private string LoadBundledPersonaJson(string personaId)
    {
        if (!string.IsNullOrEmpty(bundledPersonasDirectory))
        {
            string exact = Path.Combine(bundledPersonasDirectory, personaId, "persona.json");
            if (File.Exists(exact)) return File.ReadAllText(exact, Encoding.UTF8);

            string fallback = Path.Combine(bundledPersonasDirectory, DefaultPersonaId, "persona.json");
            if (File.Exists(fallback)) return File.ReadAllText(fallback, Encoding.UTF8);
        }
        return FallbackPersonaJson;
    }
}
