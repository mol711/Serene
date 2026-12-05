#nullable enable
using System.IO;
using Newtonsoft.Json;
using Serene.Agent.Core;
using Serene.Shared;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Manages %LOCALAPPDATA%\Serene\personas\<personaId>\ (message-contract 5.4).
// Copies bundled persona.json when missing and provides a read-only view of conversations.json for UI display.
internal sealed class PersonaStore
{
    public const string DefaultPersonaId = "shino";

    private sealed class ConversationFileReadModel
    {
        public List<ConversationEntry>? Entries { get; set; }
    }

    private const string FallbackPersonaJson = """
        {
          "version": 1,
          "personaId": "shino",
          "name": "シノ",
          "description": "部屋でのんびり過ごしながら、作業や雑談に穏やかに付き合ってくれるパートナー。",
          "traits": {
            "friendliness": 0.8,
            "calmness": 0.7,
            "curiosity": 0.6
          }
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

    public string EnsurePersonaDirectory(string personaId = DefaultPersonaId)
    {
        ValidatePersonaId(personaId);
        string personasRoot = Path.GetFullPath(Path.Combine(settingsDirectory, "personas"));
        string targetDir = Path.GetFullPath(Path.Combine(personasRoot, personaId));
        string prefix = personasRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!targetDir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Invalid personaId '{personaId}'.", nameof(personaId));

        Directory.CreateDirectory(targetDir);
        string personaFile = Path.Combine(targetDir, "persona.json");
        if (!File.Exists(personaFile))
        {
            string sourceJson = LoadBundledPersonaJson(personaId);
            AtomicFile.WriteText(personaFile, sourceJson);
        }
        return targetDir;
    }

    // Read-only copy of conversation history for UI display; Agent Core remains the sole writer (message-contract 5.4).
    public IReadOnlyList<ConversationEntry> LoadConversationDisplayCopy(string personaId = DefaultPersonaId)
    {
        ValidatePersonaId(personaId);
        string path = Path.Combine(settingsDirectory, "personas", personaId, "conversations.json");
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

    private string LoadBundledPersonaJson(string personaId)
    {
        if (!string.IsNullOrEmpty(bundledPersonasDirectory))
        {
            string exact = Path.Combine(bundledPersonasDirectory, personaId, "persona.json");
            if (File.Exists(exact)) return File.ReadAllText(exact);

            string fallback = Path.Combine(bundledPersonasDirectory, DefaultPersonaId, "persona.json");
            if (File.Exists(fallback)) return File.ReadAllText(fallback);
        }
        return FallbackPersonaJson;
    }

    private static void ValidatePersonaId(string personaId)
    {
        if (string.IsNullOrWhiteSpace(personaId) ||
            personaId.Contains("..", StringComparison.Ordinal) ||
            personaId.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
        {
            throw new ArgumentException($"Invalid personaId '{personaId}'.", nameof(personaId));
        }
    }
}
