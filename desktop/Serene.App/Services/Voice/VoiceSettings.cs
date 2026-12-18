#nullable enable
using System.IO;
using Newtonsoft.Json.Linq;

namespace Serene.Desktop.Voice;

// The "voice" section of settings.json (V0 3.1, 7). Both features are off by default, so a PC without the models
// or VOICEVOX behaves exactly as before. The settings page (音声) writes inputEnabled, outputEnabled and voicevoxStyleId
// through SettingsStore.SaveVoiceSettings, and the paths, threads and URL through SaveVoiceLocations (2026-12-15).
//   "voice": {
//     "inputEnabled": true, "outputEnabled": true,
//     "asrExecutable": "...\\crispasr.exe", "asrModel": "...\\cohere-transcribe-2-nano-q6_k.gguf", "asrThreads": 4,
//     "voicevoxUrl": "http://127.0.0.1:50021", "voicevoxStyleId": 8
//   }
internal enum VoiceLocationsCheck { Ok, BadPath, BadThreads, BadUrl }

// The paths, threads and URL of "voice", editable on the 音声 page since 2026-12-15. A null or empty path means the
// default under the settings folder; saving the default removes the key.
internal sealed record VoiceLocations(string? AsrExecutable, string? AsrModel, int AsrThreads, string VoicevoxUrl);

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
            return Parse(SettingsStore.ReadFileTextWithRetry(path), defaults, log);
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
            try
            {
                long value = styleToken.Value<long>();
                if (value is >= 0 and <= int.MaxValue) styleId = (int)value;
                else log?.Invoke("voice.voicevoxStyleId is out of range; ignoring.");
            }
            catch (Exception valueEx) when (valueEx is OverflowException or InvalidCastException or FormatException)
            {
                log?.Invoke("voice.voicevoxStyleId is out of range; ignoring.");
            }
        }

        string url = ReadString(voice, "voicevoxUrl") ?? defaults.VoicevoxUrl;
        if (!IsLoopbackHttpUrl(url))
        {
            log?.Invoke("voice.voicevoxUrl must be http://127.0.0.1 or localhost; using the default.");
            url = defaults.VoicevoxUrl;
        }

        int threads = defaults.AsrThreads;
        if (voice["asrThreads"] is JToken threadToken && threadToken.Type == JTokenType.Integer)
        {
            try
            {
                threads = (int)Math.Clamp(threadToken.Value<long>(), 1L, 16L);
            }
            catch (Exception valueEx) when (valueEx is OverflowException or InvalidCastException or FormatException)
            {
                log?.Invoke("voice.asrThreads is out of range; using default.");
            }
        }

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

    // Checks what the 音声 page sends and turns it into what settings.json should hold: null where the value is the
    // default (the key is then removed), so a later change of the default still applies.
    public static VoiceLocationsCheck CheckLocations(
        VoiceLocations input, VoiceSettings defaults,
        out string? asrExecutable, out string? asrModel, out int? asrThreads, out string? voicevoxUrl)
    {
        asrExecutable = asrModel = voicevoxUrl = null;
        asrThreads = null;
        if (input is null) return VoiceLocationsCheck.BadPath;

        if (!TryPath(input.AsrExecutable, defaults.AsrExecutable, out asrExecutable)) return VoiceLocationsCheck.BadPath;
        if (!TryPath(input.AsrModel, defaults.AsrModel, out asrModel)) return VoiceLocationsCheck.BadPath;
        if (input.AsrThreads is < 1 or > 16) return VoiceLocationsCheck.BadThreads;
        asrThreads = input.AsrThreads == defaults.AsrThreads ? null : input.AsrThreads;

        string url = (input.VoicevoxUrl ?? string.Empty).Trim();
        if (url.Length == 0) url = defaults.VoicevoxUrl;
        if (!IsLoopbackHttpUrl(url)) return VoiceLocationsCheck.BadUrl;
        url = url.TrimEnd('/');
        voicevoxUrl = string.Equals(url, defaults.VoicevoxUrl, StringComparison.OrdinalIgnoreCase) ? null : url;
        return VoiceLocationsCheck.Ok;

        static bool TryPath(string? value, string defaultPath, out string? stored)
        {
            stored = null;
            string text = (value ?? string.Empty).Trim().Trim('"');
            if (text.Length == 0) return true;
            if (!Path.IsPathFullyQualified(text)) return false;
            string full;
            try { full = Path.GetFullPath(text); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
            stored = string.Equals(full, Path.GetFullPath(defaultPath), StringComparison.OrdinalIgnoreCase) ? null : full;
            return true;
        }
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
