#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Shared.Contract;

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
    // The newest still image of the room the 3D wrote for mascot mode (shown in the developer section).
    private const string MascotWallpaperPathKey = "mascotWallpaperPath";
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
    private const string CharactersKey = "characters";
    private const string CharactersAddedKey = "added";
    private const string CharactersOrderKey = "order";
    private const string CharactersStartupModelIdKey = "startupModelId";
    private const string ResidentKey = "resident";
    private const string ResidentCloseToTrayKey = "closeToTray";
    private const string ResidentLaunchRendererKey = "launchRendererOnStart";
    // Before 2026-12-14 only "mascotMode" (bool) existed; it is still read when "displayMode" is missing.
    private const string ResidentMascotModeKey = "mascotMode";
    private const string TasksKey = "tasks";
    private const string TasksEnabledKey = "enabled";
    private const string TasksIdleSearchEnabledKey = "idleSearchEnabled";
    private const string TasksCliKey = "cli";
    private const string TasksWorkspaceKey = "workspace";
    private const string ResidentDisplayModeKey = "displayMode";
    private const string ResidentAutoMascotKey = "autoMascot";
    private const string ResidentPowerActionKey = "powerAction";
    // 2026-12-17: what the papers on the desk open (TextEditorLauncher).
    private const string ResidentTextEditorKey = "textEditor";
    // 2026-12-18: how the pomodoro timer is shown in the wallpaper and the mascot (TimerDisplays).
    private const string ResidentTimerWallpaperKey = "timerWallpaper";
    private const string ResidentTimerMascotKey = "timerMascot";
    // F2-2: the chat window's own layout (sidebar shown or hidden).
    private const string ChatWindowKey = "chatWindow";
    private const string ChatWindowSidebarVisibleKey = "sidebarVisible";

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
        lock (FileGate)
        {
            if (!File.Exists(settingsPath))
                return false;

            JObject root;
            try
            {
                string existingJson = ReadFileTextWithRetry(settingsPath);
                var token = JToken.Parse(existingJson);
                if (token is not JObject obj)
                {
                    log?.Invoke("settings.json root is not an object; skipping migration.");
                    return false;
                }
                root = obj;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                log?.Invoke($"Could not read settings.json for migration ({ex.GetType().Name}); continuing with loaded values.");
                return false;
            }

            int existingVersion = ParseSettingsVersion(root);
            if (existingVersion >= CurrentVersion)
                return false;

            root[SettingsVersionKey] = CurrentVersion;
            try
            {
                string json = root.ToString(Formatting.Indented);
                WriteRootText(json);
                log?.Invoke($"Migrated settings.json from version {existingVersion} to {CurrentVersion}.");
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"Could not migrate settings.json ({ex.GetType().Name}); continuing with loaded values.");
                return false;
            }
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

    public string? LoadMascotWallpaperPath()
    {
        JObject? root = TryReadObject(log: null);
        if (root is not null &&
            root.TryGetValue(MascotWallpaperPathKey, StringComparison.Ordinal, out JToken? token) &&
            token.Type == JTokenType.String)
        {
            return (string?)token;
        }
        return null;
    }

    public void SaveMascotWallpaperPath(string path)
    {
        lock (FileGate)
        {
            JObject root = ReadRootForWrite();
            EnsureVersionForWrite(root);
            root[MascotWallpaperPathKey] = path;
            WriteRootText(root.ToString(Formatting.Indented));
        }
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
                catch (Exception valueEx) when (valueEx is OverflowException or InvalidCastException or FormatException)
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

        lock (FileGate)
        {
        JObject root = ReadRootForWrite();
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
        WriteRootText(json);
        }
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

        lock (FileGate)
        {
        JObject root = ReadRootForWrite();
        EnsureVersionForWrite(root);
        root[McpKey] = new JObject
        {
            [McpServersKey] = serversArray,
            [McpToolPoliciesKey] = policiesObj
        };

        string json = root.ToString(Formatting.Indented);
        WriteRootText(json);
        }
    }

    // Preserves personaId, modelPersonas and any unknown keys in settings.json when updating ImagePath.
    // Loads "resident" (tray and startup behavior). Missing or non-boolean values use the defaults.
    public ResidentSettings LoadResidentSettings(Action<string>? log = null)
    {
        var defaults = new ResidentSettings();
        if (!File.Exists(settingsPath))
            return defaults;

        JObject? root = TryReadObject(log);
        if (root is null ||
            !root.TryGetValue(ResidentKey, StringComparison.Ordinal, out JToken? token) ||
            token.Type == JTokenType.Null)
        {
            return defaults;
        }

        if (token is not JObject obj)
        {
            log?.Invoke("settings.json 'resident' is not an object; using defaults.");
            return defaults;
        }

        return new ResidentSettings
        {
            CloseToTray = ReadBool(obj, ResidentCloseToTrayKey, defaults.CloseToTray, log),
            LaunchRendererOnStart = ReadBool(obj, ResidentLaunchRendererKey, defaults.LaunchRendererOnStart, log),
            DisplayMode = ReadDisplayMode(obj, defaults.DisplayMode, log),
            AutoMascot = ReadBool(obj, ResidentAutoMascotKey, defaults.AutoMascot, log),
            PowerAction = ReadPowerAction(obj, defaults.PowerAction, log),
            TextEditor = ReadTextEditor(obj, defaults.TextEditor, log),
            TimerWallpaper = ReadTimerDisplay(obj, ResidentTimerWallpaperKey, defaults.TimerWallpaper, log),
            TimerMascot = ReadTimerDisplay(obj, ResidentTimerMascotKey, defaults.TimerMascot, log)
        };

        static string ReadTimerDisplay(JObject obj, string key, string fallback, Action<string>? log)
        {
            if (!obj.TryGetValue(key, StringComparison.Ordinal, out JToken? value) || value.Type == JTokenType.Null)
                return fallback;
            if (value.Type == JTokenType.String && TimerDisplays.IsKnown((string?)value)) return (string)value!;
            log?.Invoke($"settings.json 'resident.{key}' is not window or overlay; using '{fallback}'.");
            return fallback;
        }

        static string ReadTextEditor(JObject obj, string fallback, Action<string>? log)
        {
            if (!obj.TryGetValue(ResidentTextEditorKey, StringComparison.Ordinal, out JToken? value) || value.Type == JTokenType.Null)
                return fallback;
            if (value.Type == JTokenType.String) return TextEditorLauncher.Normalize((string?)value);
            log?.Invoke($"settings.json 'resident.{ResidentTextEditorKey}' is not a string; using '{fallback}'.");
            return fallback;
        }

        static string ReadPowerAction(JObject obj, string fallback, Action<string>? log)
        {
            if (!obj.TryGetValue(ResidentPowerActionKey, StringComparison.Ordinal, out JToken? value) || value.Type == JTokenType.Null)
                return fallback;
            if (value.Type == JTokenType.String && PowerActions.IsKnown((string?)value)) return (string)value!;
            log?.Invoke($"settings.json 'resident.{ResidentPowerActionKey}' is not a known action; using '{fallback}'.");
            return fallback;
        }

        static string ReadDisplayMode(JObject obj, string fallback, Action<string>? log)
        {
            if (obj.TryGetValue(ResidentDisplayModeKey, StringComparison.Ordinal, out JToken? value) && value.Type != JTokenType.Null)
            {
                if (value.Type == JTokenType.String && DisplayModes.IsKnown((string?)value))
                    return (string)value!;
                log?.Invoke($"settings.json resident.{ResidentDisplayModeKey} is not room, wallpaper or mascot; using {fallback}.");
                return fallback;
            }
            return ReadBool(obj, ResidentMascotModeKey, false, log) ? DisplayModes.Mascot : fallback;
        }

        static bool ReadBool(JObject obj, string key, bool fallback, Action<string>? log)
        {
            if (!obj.TryGetValue(key, StringComparison.Ordinal, out JToken? value) || value.Type == JTokenType.Null)
                return fallback;
            if (value.Type == JTokenType.Boolean)
                return (bool)value;
            log?.Invoke($"settings.json resident.{key} is not a boolean; using {fallback}.");
            return fallback;
        }
    }

    // Loads chatWindow.sidebarVisible (F2-2). Missing or not a boolean: shown.
    public bool LoadSidebarVisible(Action<string>? log = null)
    {
        if (!File.Exists(settingsPath)) return true;
        JObject? root = TryReadObject(log);
        if (root?[ChatWindowKey] is not JObject obj ||
            !obj.TryGetValue(ChatWindowSidebarVisibleKey, StringComparison.Ordinal, out JToken? value))
        {
            return true;
        }
        if (value.Type == JTokenType.Boolean) return (bool)value;
        log?.Invoke($"settings.json {ChatWindowKey}.{ChatWindowSidebarVisibleKey} is not a boolean; showing the sidebar.");
        return true;
    }

    // Saves chatWindow.sidebarVisible while preserving all other keys (and other chatWindow keys).
    public void SaveSidebarVisible(bool visible)
    {
        lock (FileGate)
        {
            JObject root = ReadRootForWrite();
            EnsureVersionForWrite(root);
            JObject chatWindow = root[ChatWindowKey] as JObject ?? new JObject();
            chatWindow[ChatWindowSidebarVisibleKey] = visible;
            root[ChatWindowKey] = chatWindow;
            WriteRootText(root.ToString(Formatting.Indented));
        }
    }

    // Saves "resident" while preserving all other keys in settings.json.
    public void SaveResidentSettings(ResidentSettings residentSettings)
    {
        if (residentSettings is null) throw new ArgumentNullException(nameof(residentSettings));
        lock (FileGate)
        {
            JObject root = ReadRootForWrite();
            EnsureVersionForWrite(root);
            root[ResidentKey] = new JObject
            {
                [ResidentCloseToTrayKey] = residentSettings.CloseToTray,
                [ResidentLaunchRendererKey] = residentSettings.LaunchRendererOnStart,
                [ResidentDisplayModeKey] = residentSettings.DisplayMode,
                [ResidentAutoMascotKey] = residentSettings.AutoMascot,
                [ResidentPowerActionKey] = residentSettings.PowerAction,
                [ResidentTextEditorKey] = TextEditorLauncher.Normalize(residentSettings.TextEditor),
                [ResidentTimerWallpaperKey] = TimerDisplays.IsKnown(residentSettings.TimerWallpaper) ? residentSettings.TimerWallpaper : TimerDisplays.Overlay,
                [ResidentTimerMascotKey] = TimerDisplays.IsKnown(residentSettings.TimerMascot) ? residentSettings.TimerMascot : TimerDisplays.Overlay
            };
            WriteRootText(root.ToString(Formatting.Indented));
        }
    }

    // Saves the switches the settings page shows (voice.inputEnabled, outputEnabled, voicevoxStyleId) and keeps every
    // other key, in "voice" (paths, threads, URL) and elsewhere. A null style id removes the key.
    public void SaveVoiceSettings(bool inputEnabled, bool outputEnabled, int? voicevoxStyleId)
    {
        lock (FileGate)
        {
            JObject root = ReadRootForWrite();
            EnsureVersionForWrite(root);
            JObject voice = root[Serene.Desktop.Voice.VoiceSettings.SectionKey] as JObject ?? new JObject();
            voice["inputEnabled"] = inputEnabled;
            voice["outputEnabled"] = outputEnabled;
            if (voicevoxStyleId is int styleId) voice["voicevoxStyleId"] = styleId;
            else voice.Remove("voicevoxStyleId");
            root[Serene.Desktop.Voice.VoiceSettings.SectionKey] = voice;
            WriteRootText(root.ToString(Formatting.Indented));
        }
    }

    // Saves the paths, threads and URL in "voice" (2026-12-15) and keeps every other key. A null value removes the
    // key, so the default is used.
    public void SaveVoiceLocations(string? asrExecutable, string? asrModel, int? asrThreads, string? voicevoxUrl)
    {
        lock (FileGate)
        {
            JObject root = ReadRootForWrite();
            EnsureVersionForWrite(root);
            JObject voice = root[Serene.Desktop.Voice.VoiceSettings.SectionKey] as JObject ?? new JObject();
            SetOrRemove(voice, "asrExecutable", asrExecutable is null ? null : new JValue(asrExecutable));
            SetOrRemove(voice, "asrModel", asrModel is null ? null : new JValue(asrModel));
            SetOrRemove(voice, "asrThreads", asrThreads is int threads ? new JValue(threads) : null);
            SetOrRemove(voice, "voicevoxUrl", voicevoxUrl is null ? null : new JValue(voicevoxUrl));
            root[Serene.Desktop.Voice.VoiceSettings.SectionKey] = voice;
            WriteRootText(root.ToString(Formatting.Indented));
        }

        static void SetOrRemove(JObject obj, string key, JToken? value)
        {
            if (value is null) obj.Remove(key);
            else obj[key] = value;
        }
    }

    // Loads "tasks" (read-only CLI task delegation, T1 §5). Defaults to disabled, antigravity CLI, dedicated workspace.
    public TaskSettings LoadTaskSettings(Action<string>? log = null)
    {
        var defaults = TaskSettings.Default;
        if (!File.Exists(settingsPath))
            return defaults;

        JObject? root = TryReadObject(log);
        if (root is null ||
            !root.TryGetValue(TasksKey, StringComparison.Ordinal, out JToken? token) ||
            token.Type == JTokenType.Null)
        {
            return defaults;
        }

        if (token is not JObject obj)
        {
            log?.Invoke("settings.json 'tasks' is not an object; using defaults.");
            return defaults;
        }

        bool enabled = defaults.Enabled;
        if (obj.TryGetValue(TasksEnabledKey, StringComparison.Ordinal, out JToken? enabledToken) &&
            enabledToken.Type != JTokenType.Null)
        {
            if (enabledToken.Type == JTokenType.Boolean)
                enabled = (bool)enabledToken;
            else
                log?.Invoke($"settings.json tasks.{TasksEnabledKey} is not a boolean; using {defaults.Enabled}.");
        }

        bool idleSearchEnabled = defaults.IdleSearchEnabled;
        if (obj.TryGetValue(TasksIdleSearchEnabledKey, StringComparison.Ordinal, out JToken? idleToken) &&
            idleToken.Type != JTokenType.Null)
        {
            if (idleToken.Type == JTokenType.Boolean)
                idleSearchEnabled = (bool)idleToken;
            else
                log?.Invoke($"settings.json tasks.{TasksIdleSearchEnabledKey} is not a boolean; using {defaults.IdleSearchEnabled}.");
        }

        string cli = defaults.Cli;
        if (obj.TryGetValue(TasksCliKey, StringComparison.Ordinal, out JToken? cliToken) &&
            cliToken.Type != JTokenType.Null)
        {
            if (cliToken.Type == JTokenType.String)
            {
                string candidate = ((string?)cliToken ?? string.Empty).Trim().ToLowerInvariant();
                if (TaskCliIds.IsKnown(candidate))
                    cli = TaskCliIds.Normalize(candidate);
                else
                    log?.Invoke($"settings.json tasks.{TasksCliKey} '{candidate}' is unknown; falling back to '{defaults.Cli}'.");
            }
            else
            {
                log?.Invoke($"settings.json tasks.{TasksCliKey} is not a string; falling back to '{defaults.Cli}'.");
            }
        }

        string? workspace = ReadOptionalTrimmedString(obj, TasksWorkspaceKey, "tasks.workspace", log);
        return new TaskSettings
        {
            Enabled = enabled,
            IdleSearchEnabled = idleSearchEnabled,
            Cli = cli,
            Workspace = workspace
        };
    }

    // Saves "tasks" while preserving all other keys in settings.json (T1 §5, K2).
    public void SaveTaskSettings(TaskSettings taskSettings)
    {
        if (taskSettings is null) throw new ArgumentNullException(nameof(taskSettings));
        string cli = TaskCliIds.Normalize(taskSettings.Cli);
        string? workspace = AiConnectionSettings.NormalizeOptionalText(taskSettings.Workspace);

        lock (FileGate)
        {
            JObject root = ReadRootForWrite();
            EnsureVersionForWrite(root);
            root[TasksKey] = new JObject
            {
                [TasksEnabledKey] = taskSettings.Enabled,
                [TasksIdleSearchEnabledKey] = taskSettings.IdleSearchEnabled,
                [TasksCliKey] = cli,
                [TasksWorkspaceKey] = workspace is null ? JValue.CreateNull() : new JValue(workspace)
            };
            WriteRootText(root.ToString(Formatting.Indented));
        }
    }

    public void SaveImagePath(string imagePath)
    {
        lock (FileGate)
        {
        JObject root = ReadRootForWrite();
        EnsureVersionForWrite(root);
        root[ImagePathKey] = imagePath;
        string json = root.ToString(Formatting.Indented);
        WriteRootText(json);
        }
    }

    // Saves modelPersonas ("modelId -> personaId") while preserving all other keys in settings.json (U3 §1).
    public void SaveModelPersonas(IReadOnlyDictionary<string, string> modelPersonas)
    {
        if (modelPersonas is null) throw new ArgumentNullException(nameof(modelPersonas));

        var mapObj = new JObject();
        foreach (KeyValuePair<string, string> entry in modelPersonas)
        {
            string key = (entry.Key ?? string.Empty).Trim();
            string value = (entry.Value ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(key) || !PersonaStore.IsValidPersonaId(value))
                continue;
            mapObj[key] = value;
        }

        lock (FileGate)
        {
        JObject root = ReadRootForWrite();
        EnsureVersionForWrite(root);
        root[ModelPersonasKey] = mapObj;
        string json = root.ToString(Formatting.Indented);
        WriteRootText(json);
        }
    }

    // Loads user-added 3D character models, ordering and startupModelId from settings.json ("characters" object, U3 §1).
    public CharacterRosterSettings LoadCharacterSettings(Action<string>? log = null)
    {
        var result = new CharacterRosterSettings();
        if (!File.Exists(settingsPath))
            return result;

        JObject? root = TryReadObject(log);
        if (root is null)
            return result;

        if (!root.TryGetValue(CharactersKey, StringComparison.Ordinal, out JToken? token) ||
            token.Type == JTokenType.Null)
        {
            return result;
        }

        if (token is not JObject charsObj)
        {
            log?.Invoke("settings.json 'characters' is not an object; ignoring.");
            return result;
        }

        if (charsObj.TryGetValue(CharactersAddedKey, StringComparison.Ordinal, out JToken? addedToken) &&
            addedToken is JArray addedArray)
        {
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (JToken item in addedArray)
            {
                if (item is not JObject entryObj)
                {
                    log?.Invoke("settings.json characters.added contains non-object entry; skipping.");
                    continue;
                }

                string modelId = ReadTrimmedString(entryObj, "modelId");
                if (!Serene.Characters.CharacterModelId.IsValid(modelId))
                {
                    log?.Invoke($"settings.json characters.added has invalid modelId '{modelId}'; skipping.");
                    continue;
                }
                if (!seenIds.Add(modelId))
                {
                    log?.Invoke($"settings.json characters.added has duplicate modelId '{modelId}'; skipping.");
                    continue;
                }

                string file = ReadTrimmedString(entryObj, "file");
                if (string.IsNullOrEmpty(file) || !IsSafeCharacterFileName(file))
                {
                    log?.Invoke($"settings.json characters.added['{modelId}'] has invalid file name; skipping.");
                    continue;
                }

                string displayName = ReadTrimmedString(entryObj, "displayName");
                if (string.IsNullOrEmpty(displayName))
                    displayName = modelId;

                result.Added.Add(new AddedCharacterEntry
                {
                    ModelId = modelId,
                    DisplayName = displayName,
                    File = file
                });
            }
        }

        if (charsObj.TryGetValue(CharactersOrderKey, StringComparison.Ordinal, out JToken? orderToken) &&
            orderToken is JArray orderArray)
        {
            var seenOrder = new HashSet<string>(StringComparer.Ordinal);
            foreach (JToken item in orderArray)
            {
                if (item.Type != JTokenType.String) continue;
                string id = ((string?)item ?? string.Empty).Trim();
                if (Serene.Characters.CharacterModelId.IsValid(id) && seenOrder.Add(id))
                    result.Order.Add(id);
            }
        }

        string? startup = ReadOptionalTrimmedString(charsObj, CharactersStartupModelIdKey, "characters.startupModelId", log);
        if (!string.IsNullOrEmpty(startup))
        {
            if (Serene.Characters.CharacterModelId.IsValid(startup))
            {
                result.StartupModelId = startup;
            }
            else
            {
                log?.Invoke($"settings.json characters.startupModelId '{startup}' is invalid; ignoring.");
            }
        }

        return result;
    }

    // Saves characters.added[], characters.order[] and characters.startupModelId while preserving all other keys (U3 §1).
    public void SaveCharacterSettings(CharacterRosterSettings characterSettings)
    {
        if (characterSettings is null) throw new ArgumentNullException(nameof(characterSettings));

        var addedArray = new JArray();
        var seenAdded = new HashSet<string>(StringComparer.Ordinal);
        if (characterSettings.Added is not null)
        {
            foreach (AddedCharacterEntry entry in characterSettings.Added)
            {
                if (entry is null) continue;
                string modelId = (entry.ModelId ?? string.Empty).Trim();
                string file = (entry.File ?? string.Empty).Trim();
                string displayName = (entry.DisplayName ?? string.Empty).Trim();
                if (!Serene.Characters.CharacterModelId.IsValid(modelId) ||
                    !IsSafeCharacterFileName(file) ||
                    !seenAdded.Add(modelId))
                {
                    continue;
                }
                if (string.IsNullOrEmpty(displayName))
                    displayName = modelId;

                addedArray.Add(new JObject
                {
                    ["modelId"] = modelId,
                    ["displayName"] = displayName,
                    ["file"] = file
                });
            }
        }

        var orderArray = new JArray();
        var seenOrder = new HashSet<string>(StringComparer.Ordinal);
        if (characterSettings.Order is not null)
        {
            foreach (string rawId in characterSettings.Order)
            {
                string id = (rawId ?? string.Empty).Trim();
                if (Serene.Characters.CharacterModelId.IsValid(id) && seenOrder.Add(id))
                    orderArray.Add(id);
            }
        }

        string? startupModelId = string.IsNullOrWhiteSpace(characterSettings.StartupModelId)
            ? null
            : characterSettings.StartupModelId.Trim();
        if (startupModelId is not null && !Serene.Characters.CharacterModelId.IsValid(startupModelId))
            startupModelId = null;

        lock (FileGate)
        {
        JObject root = ReadRootForWrite();
        EnsureVersionForWrite(root);
        root[CharactersKey] = new JObject
        {
            [CharactersAddedKey] = addedArray,
            [CharactersOrderKey] = orderArray,
            [CharactersStartupModelIdKey] = startupModelId is null ? JValue.CreateNull() : new JValue(startupModelId)
        };

        string json = root.ToString(Formatting.Indented);
        WriteRootText(json);
        }
    }

    internal static bool IsSafeCharacterFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (fileName.Contains("..", StringComparison.Ordinal)) return false;
        if (fileName.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) return false;
        if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal);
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
        catch (Exception valueEx) when (valueEx is OverflowException or InvalidCastException or FormatException)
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
        lock (FileGate)
        {
            if (!File.Exists(settingsPath)) return null;
            try
            {
                string json = ReadTextWithRetry();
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

    // One gate for every read and write of settings.json in this process. Several services (AI, MCP, models,
    // personas) save from different threads; without it File.Replace and a concurrent read collide (IOException).
    private static readonly object FileGate = new();
    private const int IoAttempts = 5;
    private static readonly TimeSpan IoRetryDelay = TimeSpan.FromMilliseconds(40);

    // Reads the current root for a read-modify-write. A missing file starts empty and a broken JSON file starts
    // empty (the .bak keeps the previous copy), but a file that exists and cannot be read throws, so a save never
    // replaces real settings with an almost empty object.
    private JObject ReadRootForWrite()
    {
        if (!File.Exists(settingsPath)) return new JObject();
        string json = ReadTextWithRetry();
        try
        {
            return JToken.Parse(json) as JObject ?? new JObject();
        }
        catch (JsonException)
        {
            return new JObject();
        }
    }

    internal static string ReadFileTextWithRetry(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (IOException) when (attempt < IoAttempts && File.Exists(path))
            {
                Thread.Sleep(IoRetryDelay);
            }
        }
    }

    private string ReadTextWithRetry() => ReadFileTextWithRetry(settingsPath);

    private void WriteRootText(string json)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Serene.Shared.AtomicFile.WriteText(settingsPath, json, backup: true);
                return;
            }
            catch (IOException) when (attempt < IoAttempts)
            {
                Thread.Sleep(IoRetryDelay);
            }
        }
    }
}
