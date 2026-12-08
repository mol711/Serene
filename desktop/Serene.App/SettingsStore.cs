#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Serene.Desktop;

// Resolves which personaId to use for a given Unity 3D modelId (message-contract §5.4):
// modelPersonas[modelId] -> DefaultModelPersonas[modelId] -> personaId -> "mogana".
internal sealed class PersonaResolver
{
    public static IReadOnlyDictionary<string, string> DefaultModelPersonas { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["mogana"] = PersonaStore.DefaultPersonaId,
            ["sendagaya-shino"] = "shino"
        };

    private readonly Dictionary<string, string> modelPersonas;

    public PersonaResolver(
        string? fallbackPersonaId = null,
        IReadOnlyDictionary<string, string>? modelPersonas = null,
        Action<string>? log = null)
    {
        string trimmedFallback = (fallbackPersonaId ?? string.Empty).Trim();
        FallbackPersonaId = PersonaStore.IsValidPersonaId(trimmedFallback)
            ? trimmedFallback
            : PersonaStore.DefaultPersonaId;

        this.modelPersonas = new Dictionary<string, string>(StringComparer.Ordinal);
        if (modelPersonas is null) return;

        foreach (KeyValuePair<string, string> entry in modelPersonas)
        {
            string key = (entry.Key ?? string.Empty).Trim();
            string value = (entry.Value ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(key))
            {
                log?.Invoke("settings.json modelPersonas has an empty modelId key; ignoring.");
                continue;
            }
            if (!PersonaStore.IsValidPersonaId(value))
            {
                log?.Invoke($"settings.json modelPersonas['{key}'] has invalid personaId; ignoring.");
                continue;
            }
            this.modelPersonas[key] = value;
        }
    }

    public string FallbackPersonaId { get; }
    public IReadOnlyDictionary<string, string> ModelPersonas => modelPersonas;

    public string ResolveForModel(string? modelId)
    {
        if (!string.IsNullOrWhiteSpace(modelId))
        {
            string key = modelId.Trim();
            if (modelPersonas.TryGetValue(key, out string? mapped) &&
                PersonaStore.IsValidPersonaId(mapped))
            {
                return mapped;
            }
            if (DefaultModelPersonas.TryGetValue(key, out string? builtIn) &&
                PersonaStore.IsValidPersonaId(builtIn))
            {
                return builtIn;
            }
        }
        return FallbackPersonaId;
    }
}

internal sealed class SettingsStore
{
    public const int LegacyVersion = 1;
    public const int CurrentVersion = 2;

    private const string SettingsVersionKey = "settingsVersion";
    private const string ImagePathKey = "ImagePath";
    private const string PersonaIdKey = "personaId";
    private const string ModelPersonasKey = "modelPersonas";

    private readonly string settingsPath;
    public SettingsStore(string directory) { settingsPath = Path.Combine(directory, "settings.json"); }

    public int LoadSettingsVersion(Action<string>? log = null)
    {
        if (!File.Exists(settingsPath))
            return LegacyVersion;

        JObject? root = TryReadObject(log);
        if (root is null)
            return LegacyVersion;

        return ParseSettingsVersion(root);
    }

    // Upgrades legacy settings.json (missing settingsVersion or version < CurrentVersion) in place to CurrentVersion,
    // preserving ImagePath, personaId, modelPersonas and all unknown keys.
    public bool MigrateToCurrentVersion(Action<string>? log = null)
    {
        if (!File.Exists(settingsPath))
            return false;

        JObject? root = TryReadObject(log);
        if (root is null)
            return false;

        int existingVersion = ParseSettingsVersion(root);
        if (existingVersion >= CurrentVersion)
            return false;

        root[SettingsVersionKey] = CurrentVersion;
        try
        {
            string json = root.ToString(Formatting.Indented);
            Serene.Shared.AtomicFile.WriteText(settingsPath, json, backup: true);
            log?.Invoke($"Migrated settings.json from version {existingVersion} to {CurrentVersion}.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Could not migrate settings.json ({ex.GetType().Name}); continuing with loaded values.");
            return false;
        }
    }

    public string? LoadImagePath()
    {
        JObject? root = TryReadObject(log: null);
        if (root is not null &&
            root.TryGetValue(ImagePathKey, StringComparison.Ordinal, out JToken? token) &&
            token.Type == JTokenType.String)
        {
            return (string?)token;
        }
        return null;
    }

    // Resolves personaId from settings.json (message-contract §5.4).
    // Defaults to PersonaStore.DefaultPersonaId ("mogana") when absent; logs and falls back when invalid.
    public string LoadPersonaId(Action<string>? log = null)
    {
        if (!File.Exists(settingsPath))
            return PersonaStore.DefaultPersonaId;

        JObject? root = TryReadObject(log);
        if (root is null)
            return PersonaStore.DefaultPersonaId;

        return ParsePersonaId(root, log);
    }

    // Reads modelPersonas ("modelId -> personaId") from settings.json (message-contract §5.4).
    // Invalid entries are ignored and logged.
    public IReadOnlyDictionary<string, string> LoadModelPersonas(Action<string>? log = null)
    {
        if (!File.Exists(settingsPath))
            return new Dictionary<string, string>(StringComparer.Ordinal);

        JObject? root = TryReadObject(log);
        if (root is null)
            return new Dictionary<string, string>(StringComparer.Ordinal);

        return ParseModelPersonas(root, log);
    }

    // Loads personaId and modelPersonas together in a single read of settings.json (message-contract §5.4).
    public PersonaResolver LoadPersonaResolver(Action<string>? log = null)
    {
        if (!File.Exists(settingsPath))
            return new PersonaResolver(PersonaStore.DefaultPersonaId);

        JObject? root = TryReadObject(log);
        if (root is null)
            return new PersonaResolver(PersonaStore.DefaultPersonaId);

        string fallback = ParsePersonaId(root, log);
        Dictionary<string, string> map = ParseModelPersonas(root, log);
        return new PersonaResolver(fallback, map);
    }

    // Preserves personaId, modelPersonas and any unknown keys in settings.json when updating ImagePath.
    public void SaveImagePath(string imagePath)
    {
        JObject root = TryReadObject(log: null) ?? new JObject();
        EnsureVersionForWrite(root);
        root[ImagePathKey] = imagePath;
        string json = root.ToString(Formatting.Indented);
        Serene.Shared.AtomicFile.WriteText(settingsPath, json, backup: true);
    }

    private static int ParseSettingsVersion(JObject root)
    {
        if (!root.TryGetValue(SettingsVersionKey, StringComparison.Ordinal, out JToken? token) ||
            token.Type != JTokenType.Integer)
        {
            return LegacyVersion;
        }

        try
        {
            int parsed = token.Value<int>();
            return parsed >= LegacyVersion ? parsed : LegacyVersion;
        }
        catch (OverflowException)
        {
            return LegacyVersion;
        }
    }

    private static void EnsureVersionForWrite(JObject root)
    {
        int existing = ParseSettingsVersion(root);
        if (!root.ContainsKey(SettingsVersionKey) || existing < CurrentVersion)
        {
            root[SettingsVersionKey] = CurrentVersion;
        }
    }

    private static string ParsePersonaId(JObject root, Action<string>? log)
    {
        if (!root.TryGetValue(PersonaIdKey, StringComparison.Ordinal, out JToken? token) ||
            token.Type == JTokenType.Null)
        {
            return PersonaStore.DefaultPersonaId;
        }

        if (token.Type != JTokenType.String)
        {
            log?.Invoke($"settings.json has non-string personaId; falling back to '{PersonaStore.DefaultPersonaId}'.");
            return PersonaStore.DefaultPersonaId;
        }

        string candidate = ((string?)token ?? string.Empty).Trim();
        if (!PersonaStore.IsValidPersonaId(candidate))
        {
            log?.Invoke($"settings.json has invalid personaId; falling back to '{PersonaStore.DefaultPersonaId}'.");
            return PersonaStore.DefaultPersonaId;
        }

        return candidate;
    }

    private static Dictionary<string, string> ParseModelPersonas(JObject root, Action<string>? log)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!root.TryGetValue(ModelPersonasKey, StringComparison.Ordinal, out JToken? token) ||
            token.Type == JTokenType.Null)
        {
            return result;
        }

        if (token is not JObject mapObject)
        {
            log?.Invoke("settings.json modelPersonas is not an object; ignoring.");
            return result;
        }

        foreach (JProperty property in mapObject.Properties())
        {
            string key = (property.Name ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(key))
            {
                log?.Invoke("settings.json modelPersonas has an empty modelId key; ignoring.");
                continue;
            }

            if (property.Value is null || property.Value.Type != JTokenType.String)
            {
                log?.Invoke($"settings.json modelPersonas['{key}'] is not a string; ignoring.");
                continue;
            }

            string candidate = ((string?)property.Value ?? string.Empty).Trim();
            if (!PersonaStore.IsValidPersonaId(candidate))
            {
                log?.Invoke($"settings.json modelPersonas['{key}'] has invalid personaId; ignoring.");
                continue;
            }

            result[key] = candidate;
        }

        return result;
    }

    private JObject? TryReadObject(Action<string>? log)
    {
        if (!File.Exists(settingsPath)) return null;
        try
        {
            string json = File.ReadAllText(settingsPath, Encoding.UTF8);
            var token = JToken.Parse(json);
            if (token is JObject obj) return obj;
            log?.Invoke("settings.json root is not an object; using defaults.");
            return null;
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log?.Invoke($"Could not read settings.json ({ex.GetType().Name}); using defaults.");
            return null;
        }
    }
}
