#nullable enable
using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Serene.Desktop;

internal sealed class SettingsStore
{
    private const string ImagePathKey = "ImagePath";
    private const string PersonaIdKey = "personaId";

    private readonly string settingsPath;
    public SettingsStore(string directory) { settingsPath = Path.Combine(directory, "settings.json"); }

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

    // Preserves personaId and any unknown keys in settings.json when updating ImagePath.
    public void SaveImagePath(string imagePath)
    {
        JObject root = TryReadObject(log: null) ?? new JObject();
        root[ImagePathKey] = imagePath;
        string json = root.ToString(Formatting.Indented);
        Serene.Shared.AtomicFile.WriteText(settingsPath, json, backup: true);
    }

    private JObject? TryReadObject(Action<string>? log)
    {
        if (!File.Exists(settingsPath)) return null;
        try
        {
            string json = File.ReadAllText(settingsPath, Encoding.UTF8);
            var token = JToken.Parse(json);
            if (token is JObject obj) return obj;
            log?.Invoke($"settings.json root is not an object; using defaults.");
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
