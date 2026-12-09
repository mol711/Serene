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
    private const string AiKey = "ai";
    private const string AiProviderKey = "provider";
    private const string AiEndpointKey = "endpoint";
    private const string AiModelKey = "model";
    private const string AiTimeoutSecondsKey = "timeoutSeconds";
    private const string McpKey = "mcp";
    private const string McpServersKey = "servers";
    private const string McpToolPoliciesKey = "toolPolicies";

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

    // Loads AI connection settings from settings.json ("ai" object).
    // Returns null when settings.json or the "ai" section is absent (legacy env-var Gemini compatibility).
    public AiConnectionSettings? LoadAiSettings(Action<string>? log = null)
    {
        if (!File.Exists(settingsPath))
            return null;

        JObject? root = TryReadObject(log);
        if (root is null)
            return null;

        if (!root.TryGetValue(AiKey, StringComparison.Ordinal, out JToken? token) ||
            token.Type == JTokenType.Null)
        {
            return null;
        }

        if (token is not JObject aiObj)
        {
            log?.Invoke("settings.json 'ai' is not an object; using legacy Gemini defaults.");
            return null;
        }

        string provider = AiProviderIds.Gemini;
        if (aiObj.TryGetValue(AiProviderKey, StringComparison.Ordinal, out JToken? providerToken) &&
            providerToken.Type != JTokenType.Null)
        {
            if (providerToken.Type == JTokenType.String)
            {
                string candidate = ((string?)providerToken ?? string.Empty).Trim().ToLowerInvariant();
                if (AiProviderIds.IsKnown(candidate))
                {
                    provider = candidate;
                }
                else
                {
                    log?.Invoke($"settings.json ai.provider '{candidate}' is unknown; falling back to '{AiProviderIds.Gemini}'.");
                }
            }
            else
            {
                log?.Invoke("settings.json ai.provider is not a string; falling back to 'gemini'.");
            }
        }

        string? endpoint = ReadOptionalTrimmedString(aiObj, AiEndpointKey, "ai.endpoint", log);
        string? model = ReadOptionalTrimmedString(aiObj, AiModelKey, "ai.model", log);

        int timeoutSeconds = AiConnectionSettings.DefaultTimeoutSeconds;
        if (aiObj.TryGetValue(AiTimeoutSecondsKey, StringComparison.Ordinal, out JToken? timeoutToken) &&
            timeoutToken.Type != JTokenType.Null)
        {
            if (timeoutToken.Type == JTokenType.Integer)
            {
                try
                {
                    int parsed = timeoutToken.Value<int>();
                    if (parsed >= AiConnectionSettings.MinTimeoutSeconds && parsed <= AiConnectionSettings.MaxTimeoutSeconds)
                    {
                        timeoutSeconds = parsed;
                    }
                    else
                    {
                        log?.Invoke($"settings.json ai.timeoutSeconds is out of range ({parsed}); using {AiConnectionSettings.DefaultTimeoutSeconds}.");
                    }
                }
                catch (OverflowException)
                {
                    log?.Invoke($"settings.json ai.timeoutSeconds overflowed; using {AiConnectionSettings.DefaultTimeoutSeconds}.");
                }
            }
            else
            {
                log?.Invoke($"settings.json ai.timeoutSeconds is not an integer; using {AiConnectionSettings.DefaultTimeoutSeconds}.");
            }
        }

        return new AiConnectionSettings
        {
            Provider = provider,
            Endpoint = endpoint,
            Model = model,
            TimeoutSeconds = timeoutSeconds
        };
    }

    // Saves non-secret AI connection settings under "ai" in settings.json while preserving all other keys.
    public void SaveAiSettings(AiConnectionSettings aiSettings)
    {
        if (aiSettings is null) throw new ArgumentNullException(nameof(aiSettings));

        string provider = AiProviderIds.Normalize(aiSettings.Provider);
        string? endpoint = AiConnectionSettings.NormalizeOptionalText(aiSettings.Endpoint);
        string? model = AiConnectionSettings.NormalizeOptionalText(aiSettings.Model);
        int timeoutSeconds = AiConnectionSettings.ClampTimeoutSeconds(aiSettings.TimeoutSeconds);

        JObject root = TryReadObject(log: null) ?? new JObject();
        EnsureVersionForWrite(root);

        var aiObj = new JObject
        {
            [AiProviderKey] = provider,
            [AiEndpointKey] = endpoint is null ? JValue.CreateNull() : new JValue(endpoint),
            [AiModelKey] = model is null ? JValue.CreateNull() : new JValue(model),
            [AiTimeoutSecondsKey] = timeoutSeconds
        };

        root[AiKey] = aiObj;
        string json = root.ToString(Formatting.Indented);
        Serene.Shared.AtomicFile.WriteText(settingsPath, json, backup: true);
    }

    // Loads MCP server definitions and tool policies from settings.json ("mcp" object).
    // Secret environment variable values are never stored here (only envNames[]).
    public McpSettings LoadMcpSettings(Action<string>? log = null)
    {
        var result = new McpSettings();
        if (!File.Exists(settingsPath))
            return result;

        JObject? root = TryReadObject(log);
        if (root is null)
            return result;

        if (!root.TryGetValue(McpKey, StringComparison.Ordinal, out JToken? token) ||
            token.Type == JTokenType.Null)
        {
            return result;
        }

        if (token is not JObject mcpObj)
        {
            log?.Invoke("settings.json 'mcp' is not an object; ignoring.");
            return result;
        }

        if (mcpObj.TryGetValue(McpServersKey, StringComparison.Ordinal, out JToken? serversToken) &&
            serversToken is JArray serversArray)
        {
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (JToken item in serversArray)
            {
                if (item is not JObject srvObj)
                {
                    log?.Invoke("settings.json mcp.servers contains non-object entry; skipping.");
                    continue;
                }

                string id = ReadTrimmedString(srvObj, "id");
                if (!McpCommandValidator.IsValidServerId(id))
                    id = McpCommandValidator.GenerateServerId();
                if (!seenIds.Add(id))
                {
                    log?.Invoke($"settings.json mcp.servers has duplicate id '{id}'; skipping.");
                    continue;
                }

                string name = ReadTrimmedString(srvObj, "name");
                if (!McpCommandValidator.ValidateServerName(name).IsValid || !seenNames.Add(name))
                {
                    log?.Invoke($"settings.json mcp.servers has invalid or duplicate name '{name}'; skipping.");
                    continue;
                }

                string command = ReadTrimmedString(srvObj, "command");
                var args = new List<string>();
                if (srvObj.TryGetValue("args", StringComparison.Ordinal, out JToken? argsToken) &&
                    argsToken is JArray argsArr)
                {
                    foreach (JToken argTok in argsArr)
                    {
                        if (argTok.Type == JTokenType.String)
                            args.Add((string?)argTok ?? string.Empty);
                    }
                }

                var envNames = new List<string>();
                if (srvObj.TryGetValue("envNames", StringComparison.Ordinal, out JToken? envToken) &&
                    envToken is JArray envArr)
                {
                    var seenEnv = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (JToken envTok in envArr)
                    {
                        if (envTok.Type != JTokenType.String) continue;
                        string envName = ((string?)envTok ?? string.Empty).Trim();
                        if (!string.IsNullOrEmpty(envName) &&
                            McpCommandValidator.ValidateEnvNames(new[] { envName }).IsValid &&
                            seenEnv.Add(envName))
                        {
                            envNames.Add(envName);
                        }
                    }
                }

                bool enabled = true;
                if (srvObj.TryGetValue("enabled", StringComparison.Ordinal, out JToken? enabledToken) &&
                    enabledToken.Type == JTokenType.Boolean)
                {
                    enabled = enabledToken.Value<bool>();
                }

                result.Servers.Add(new McpServerConfig
                {
                    Id = id,
                    Name = name,
                    Command = command,
                    Args = args,
                    EnvNames = envNames,
                    Enabled = enabled
                });
            }
        }

        if (mcpObj.TryGetValue(McpToolPoliciesKey, StringComparison.Ordinal, out JToken? policiesToken) &&
            policiesToken is JObject policiesObj)
        {
            foreach (JProperty prop in policiesObj.Properties())
            {
                string key = (prop.Name ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(key) || prop.Value is null || prop.Value.Type != JTokenType.String)
                    continue;

                string rawPolicy = ((string?)prop.Value ?? string.Empty).Trim().ToLowerInvariant();
                if (McpPolicyValues.TryParseSaved(rawPolicy, out McpToolPolicy parsed))
                {
                    string? canonical = McpPolicyValues.ToSavedString(parsed);
                    if (canonical is not null)
                        result.ToolPolicies[key] = canonical;
                }
                else
                {
                    log?.Invoke($"settings.json mcp.toolPolicies['{key}'] has invalid policy; ignoring.");
                }
            }
        }

        return result;
    }

    // Saves non-secret MCP settings under "mcp" in settings.json while preserving all other keys.
    // Validates every server config (including forbidden command/arg characters) before writing (U4 §1).
    public void SaveMcpSettings(McpSettings mcpSettings)
    {
        if (mcpSettings is null) throw new ArgumentNullException(nameof(mcpSettings));

        var validatedServers = new List<McpServerConfig>();
        foreach (McpServerConfig server in mcpSettings.Servers)
        {
            if (server is null)
                throw new ArgumentException("MCP server entry cannot be null.", nameof(mcpSettings));

            McpValidationResult validation = McpCommandValidator.ValidateServerConfig(server, validatedServers);
            if (!validation.IsValid)
            {
                throw new ArgumentException(
                    $"Invalid MCP server configuration ({validation.ErrorKind}).",
                    nameof(mcpSettings));
            }

            string id = McpCommandValidator.IsValidServerId(server.Id)
                ? server.Id.Trim()
                : McpCommandValidator.GenerateServerId();

            validatedServers.Add(new McpServerConfig
            {
                Id = id,
                Name = server.Name.Trim(),
                Command = server.Command.Trim(),
                Args = server.Args?.ToList() ?? new List<string>(),
                EnvNames = server.EnvNames?.Select(n => n.Trim()).Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? new List<string>(),
                Enabled = server.Enabled
            });
        }

        var serversArray = new JArray();
        foreach (McpServerConfig srv in validatedServers)
        {
            serversArray.Add(new JObject
            {
                ["id"] = srv.Id,
                ["name"] = srv.Name,
                ["command"] = srv.Command,
                ["args"] = new JArray(srv.Args),
                ["envNames"] = new JArray(srv.EnvNames),
                ["enabled"] = srv.Enabled
            });
        }

        var policiesObj = new JObject();
        if (mcpSettings.ToolPolicies is not null)
        {
            foreach (KeyValuePair<string, string> kv in mcpSettings.ToolPolicies)
            {
                string key = (kv.Key ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(key)) continue;
                if (McpPolicyValues.TryParseSaved(kv.Value, out McpToolPolicy parsed))
                {
                    string? canonical = McpPolicyValues.ToSavedString(parsed);
                    if (canonical is not null)
                        policiesObj[key] = canonical;
                }
            }
        }

        JObject root = TryReadObject(log: null) ?? new JObject();
        EnsureVersionForWrite(root);
        root[McpKey] = new JObject
        {
            [McpServersKey] = serversArray,
            [McpToolPoliciesKey] = policiesObj
        };

        string json = root.ToString(Formatting.Indented);
        Serene.Shared.AtomicFile.WriteText(settingsPath, json, backup: true);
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

    private static string ReadTrimmedString(JObject obj, string key)
    {
        if (obj.TryGetValue(key, StringComparison.Ordinal, out JToken? token) &&
            token.Type == JTokenType.String)
        {
            return ((string?)token ?? string.Empty).Trim();
        }
        return string.Empty;
    }

    private static string? ReadOptionalTrimmedString(JObject obj, string key, string label, Action<string>? log)
    {
        if (!obj.TryGetValue(key, StringComparison.Ordinal, out JToken? token) ||
            token.Type == JTokenType.Null)
        {
            return null;
        }

        if (token.Type != JTokenType.String)
        {
            log?.Invoke($"settings.json {label} is not a string; ignoring.");
            return null;
        }

        return AiConnectionSettings.NormalizeOptionalText((string?)token);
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
