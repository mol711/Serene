#nullable enable
using System.IO;
using Newtonsoft.Json.Linq;

namespace Serene.Desktop.Voice;

// The "voice" section of settings.json (V0 3.1, 7). Both features are off by default, so a PC without the models
// or VOICEVOX behaves exactly as before. The settings page (音声) writes inputEnabled, outputEnabled and voicevoxStyleId
// through SettingsStore.SaveVoiceSettings; the paths, threads and URL stay hand-edited.
//   "voice": {
//     "inputEnabled": true, "outputEnabled": true,
//     "asrExecutable": "...\\crispasr.exe", "asrModel": "...\\cohere-transcribe-2-nano-q6_k.gguf", "asrThreads": 4,
//     "voicevoxUrl": "http://127.0.0.1:50021", "voicevoxStyleId": 8
//   }
internal sealed record VoiceSettings
{
    public const string SectionKey = "voice";
    public const string DefaultVoicevoxUrl = "http://127.0.0.1:50021";
    public const string DefaultAsrModelFile = "cohere-transcribe-2-nano-q6_k.gguf";

    public bool InputEnabled { get; init; }
    public bool OutputEnabled { get; init; }
    public string AsrExecutable { get; init; } = string.Empty;
    public string AsrModel { get; init; } = string.Empty;
    public int AsrThreads { get; init; } = 4;
    public string VoicevoxUrl { get; init; } = DefaultVoicevoxUrl;
    public int? VoicevoxStyleId { get; init; }

    public static VoiceSettings Defaults(string settingsDirectory)
    {
        string voiceDirectory = Path.Combine(settingsDirectory, "voice");
        return new VoiceSettings
        {
            AsrExecutable = Path.Combine(voiceDirectory, "crispasr", "crispasr.exe"),
            AsrModel = Path.Combine(voiceDirectory, "models", DefaultAsrModelFile)
        };
    }

    public static VoiceSettings Load(string settingsDirectory, Action<string>? log = null)
    {
        VoiceSettings defaults = Defaults(settingsDirectory);
        string path = Path.Combine(settingsDirectory, "settings.json");
        if (!File.Exists(path)) return defaults;
        try
        {
            return Parse(File.ReadAllText(path), defaults, log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke("voice settings could not be read: " + ex.Message);
            return defaults;
        }
    }

    public static VoiceSettings Parse(string json, VoiceSettings defaults, Action<string>? log = null)
    {
        JObject root;
        try { root = JObject.Parse(json); }
        catch (Newtonsoft.Json.JsonException) { log?.Invoke("settings.json is not valid JSON; voice is off."); return defaults; }

        if (root[SectionKey] is not JObject voice) return defaults;
        int? styleId = defaults.VoicevoxStyleId;
        if (voice["voicevoxStyleId"] is JToken styleToken && styleToken.Type == JTokenType.Integer)
        {
            long value = (long)styleToken;
            if (value is >= 0 and <= int.MaxValue) styleId = (int)value;
            else log?.Invoke("voice.voicevoxStyleId is out of range; ignoring.");
        }

        string url = ReadString(voice, "voicevoxUrl") ?? defaults.VoicevoxUrl;
        if (!IsLoopbackHttpUrl(url))
        {
            log?.Invoke("voice.voicevoxUrl must be http://127.0.0.1 or localhost; using the default.");
            url = defaults.VoicevoxUrl;
        }

        int threads = defaults.AsrThreads;
        if (voice["asrThreads"] is JToken threadToken && threadToken.Type == JTokenType.Integer)
            threads = Math.Clamp((int)(long)threadToken, 1, 16);

        return defaults with
        {
            InputEnabled = ReadBool(voice, "inputEnabled") ?? defaults.InputEnabled,
            OutputEnabled = ReadBool(voice, "outputEnabled") ?? defaults.OutputEnabled,
            AsrExecutable = ReadString(voice, "asrExecutable") ?? defaults.AsrExecutable,
            AsrModel = ReadString(voice, "asrModel") ?? defaults.AsrModel,
            AsrThreads = threads,
            VoicevoxUrl = url.TrimEnd('/'),
            VoicevoxStyleId = styleId
        };
    }

    // Audio never leaves this PC: only loopback HTTP endpoints are accepted.
    public static bool IsLoopbackHttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
        uri.Scheme == Uri.UriSchemeHttp &&
        (uri.Host == "127.0.0.1" || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)) &&
        string.IsNullOrEmpty(uri.UserInfo);

    private static bool? ReadBool(JObject obj, string key) =>
        obj[key] is JToken token && token.Type == JTokenType.Boolean ? (bool)token : null;

    private static string? ReadString(JObject obj, string key)
    {
        if (obj[key] is not JToken token || token.Type != JTokenType.String) return null;
        string value = ((string?)token ?? string.Empty).Trim();
        return value.Length == 0 ? null : value;
    }
}
