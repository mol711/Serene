#nullable enable
using System.Net.Http;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Serene.Desktop.Voice;

// "Text and voice in, WAV out" (V2). The read-aloud queue only knows this interface, so the engine can change.
// One speaking style of a VOICEVOX character: the style id is what /audio_query and /synthesis take.
internal sealed record VoicevoxVoice(int StyleId, string Speaker, string Style)
{
    // What the settings page lists: "四国めたん（ノーマル）".
    public string Label => string.IsNullOrWhiteSpace(Style) ? Speaker : $"{Speaker}（{Style}）";
}

internal interface ISpeechSynthesizer
{
    Task<VoiceWav> SynthesizeAsync(string text, CancellationToken cancellationToken);
}

// VOICEVOX ENGINE over HTTP (V0 7): the engine the user installed and started; Serene does not bundle VOICEVOX.
//   POST /audio_query?text=..&speaker=<style id>  -> query JSON
//   POST /synthesis?speaker=<style id> (body: query) -> WAV (24 kHz mono)
internal sealed class VoicevoxClient : ISpeechSynthesizer, IDisposable
{
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);
    public const int MaxJsonBytes = 16 * 1024 * 1024;
    public const int MaxWavBytes = 50 * 1024 * 1024;
    private readonly HttpClient http;
    private readonly Uri baseUri;
    private readonly int styleId;

    public VoicevoxClient(string baseUrl, int styleId, HttpMessageHandler? handler = null)
    {
        if (!VoiceSettings.IsLoopbackHttpUrl(baseUrl)) throw new ArgumentException("VOICEVOX URL must be loopback HTTP.", nameof(baseUrl));
        baseUri = new Uri(baseUrl.TrimEnd('/') + "/");
        this.styleId = styleId;
        http = handler is null
            ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: true)
            : new HttpClient(handler, disposeHandler: false);
        http.Timeout = RequestTimeout;
    }

    public static Uri BuildQueryUri(Uri baseUri, string text, int styleId) =>
        new(baseUri, $"audio_query?text={Uri.EscapeDataString(text)}&speaker={styleId}");

    public static Uri BuildSynthesisUri(Uri baseUri, int styleId) => new(baseUri, $"synthesis?speaker={styleId}");

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var shortCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            shortCts.CancelAfter(TimeSpan.FromSeconds(3));
            using HttpResponseMessage response = await http.GetAsync(new Uri(baseUri, "version"), shortCts.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    // GET /speakers: the characters the running engine has, each with its styles. Singing styles are dropped (they
    // cannot read text aloud); talk styles are "talk" or, in ENGINE 0.26, "streaming_talk".
    public async Task<IReadOnlyList<VoicevoxVoice>> GetVoicesAsync(CancellationToken cancellationToken)
    {
        using var shortCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        shortCts.CancelAfter(TimeSpan.FromSeconds(5));
        using HttpResponseMessage response = await http.GetAsync(new Uri(baseUri, "speakers"), HttpCompletionOption.ResponseHeadersRead, shortCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"VOICEVOX speakers returned {(int)response.StatusCode}.", null, response.StatusCode);
        string speakersJson = await GeminiModelProvider.ReadBoundedStringAsync(response.Content, MaxJsonBytes, shortCts.Token).ConfigureAwait(false);
        return ParseSpeakers(speakersJson);
    }

    public static IReadOnlyList<VoicevoxVoice> ParseSpeakers(string json)
    {
        var voices = new List<VoicevoxVoice>();
        JToken root;
        try { root = JToken.Parse(json); }
        catch (Newtonsoft.Json.JsonException) { return voices; }
        if (root is not JArray speakers) return voices;
        foreach (JToken speaker in speakers)
        {
            if (speaker is not JObject speakerObj || speakerObj["styles"] is not JArray styles) continue;
            string speakerName = (string?)speakerObj["name"] ?? string.Empty;
            foreach (JToken style in styles)
            {
                if (style is not JObject styleObj || styleObj["id"] is not JToken idToken || idToken.Type != JTokenType.Integer) continue;
                string type = styleObj["type"]?.Type == JTokenType.String ? (string)styleObj["type"]! : "talk";
                if (IsSingingType(type)) continue;
                long id;
                try { id = idToken.Value<long>(); }
                catch (Exception valueEx) when (valueEx is OverflowException or InvalidCastException or FormatException) { continue; }
                if (id is < 0 or > int.MaxValue) continue;
                voices.Add(new VoicevoxVoice((int)id, speakerName, (string?)styleObj["name"] ?? string.Empty));
            }
        }
        return voices;
    }

    private static bool IsSingingType(string type) =>
        type is "sing" or "singing_teacher" or "frame_decode";

    public async Task<VoiceWav> SynthesizeAsync(string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Text is empty.", nameof(text));
        using var queryRequest = new HttpRequestMessage(HttpMethod.Post, BuildQueryUri(baseUri, text, styleId));
        using HttpResponseMessage queryResponse = await http.SendAsync(queryRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!queryResponse.IsSuccessStatusCode)
            throw new HttpRequestException($"VOICEVOX audio_query returned {(int)queryResponse.StatusCode}.", null, queryResponse.StatusCode);
        string query = await GeminiModelProvider.ReadBoundedStringAsync(queryResponse.Content, MaxJsonBytes, cancellationToken).ConfigureAwait(false);

        using var body = new StringContent(query, Encoding.UTF8, "application/json");
        using var synthRequest = new HttpRequestMessage(HttpMethod.Post, BuildSynthesisUri(baseUri, styleId)) { Content = body };
        using HttpResponseMessage wavResponse = await http.SendAsync(synthRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!wavResponse.IsSuccessStatusCode)
            throw new HttpRequestException($"VOICEVOX synthesis returned {(int)wavResponse.StatusCode}.", null, wavResponse.StatusCode);
        byte[] wav = await GeminiModelProvider.ReadBoundedBytesAsync(wavResponse.Content, MaxWavBytes, cancellationToken).ConfigureAwait(false);
        return VoiceWav.Parse(wav);
    }

    public void Dispose() => http.Dispose();
}
