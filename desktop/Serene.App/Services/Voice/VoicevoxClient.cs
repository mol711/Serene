#nullable enable
using System.Net.Http;
using System.Text;

namespace Serene.Desktop.Voice;

// "Text and voice in, WAV out" (V2). The read-aloud queue only knows this interface, so the engine can change.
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
    private readonly HttpClient http;
    private readonly Uri baseUri;
    private readonly int styleId;

    public VoicevoxClient(string baseUrl, int styleId, HttpMessageHandler? handler = null)
    {
        if (!VoiceSettings.IsLoopbackHttpUrl(baseUrl)) throw new ArgumentException("VOICEVOX URL must be loopback HTTP.", nameof(baseUrl));
        baseUri = new Uri(baseUrl.TrimEnd('/') + "/");
        this.styleId = styleId;
        http = handler is null ? new HttpClient() : new HttpClient(handler);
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

    public async Task<VoiceWav> SynthesizeAsync(string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Text is empty.", nameof(text));
        using HttpResponseMessage queryResponse = await http.PostAsync(BuildQueryUri(baseUri, text, styleId), null, cancellationToken).ConfigureAwait(false);
        if (!queryResponse.IsSuccessStatusCode)
            throw new HttpRequestException($"VOICEVOX audio_query returned {(int)queryResponse.StatusCode}.", null, queryResponse.StatusCode);
        string query = await queryResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        using var body = new StringContent(query, Encoding.UTF8, "application/json");
        using HttpResponseMessage wavResponse = await http.PostAsync(BuildSynthesisUri(baseUri, styleId), body, cancellationToken).ConfigureAwait(false);
        if (!wavResponse.IsSuccessStatusCode)
            throw new HttpRequestException($"VOICEVOX synthesis returned {(int)wavResponse.StatusCode}.", null, wavResponse.StatusCode);
        byte[] wav = await wavResponse.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return VoiceWav.Parse(wav);
    }

    public void Dispose() => http.Dispose();
}
